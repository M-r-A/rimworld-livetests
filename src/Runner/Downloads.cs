using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// A mod the runner can load without the tester installing it: built by the repo under test (<paramref name="Self"/>,
/// embedded by its bundle), or pinned to a download checked against its SHA-256.
/// </summary>
/// <param name="Embed">The bundle carries it; otherwise it is downloaded on first run (RIMAPI is GPL-3.0).</param>
internal sealed record PinnedMod(string PackageId, string Name, string? Version, string? Url, string? Sha256, bool Embed, bool Self);

/// <summary>
/// The dependency manifest: the repo's livetests.json, which names the repo, where its issues go, and the mods it
/// tests or needs, followed by the harness's own mods (pins.json).
/// </summary>
internal sealed class Manifest(string name, string? issues, IReadOnlyList<PinnedMod> mods)
{
    public const string HarmonyId = "brrainz.harmony", RimApiId = "redeyedev.rimapi", DebugActionsId = "romangr.rimapi.debugactions";
    public const string TestModId = "livetests.testmod";

    public static readonly Manifest Embedded = LoadEmbedded();

    public string Name { get; } = name;
    public string? Issues { get; } = issues;
    public IReadOnlyList<PinnedMod> Mods { get; } = mods;

    public PinnedMod? Find(string packageId) => Mods.FirstOrDefault(m => m.PackageId == packageId);

    public static Manifest Parse(string pins, string? repo)
    {
        var mods = JsonNode.Parse(pins)!.AsArray().Select(n => ParseMod(n!)).ToList();
        if (repo == null) return new Manifest("RimWorld", null, mods);
        var node = JsonNode.Parse(repo)!;
        var repoMods = node["mods"]?.AsArray().Select(n => ParseMod(n!)).ToList() ?? [];
        // A repo may pin its own version of a harness mod.
        mods.RemoveAll(m => repoMods.Any(r => r.PackageId == m.PackageId));
        return new Manifest((string?)node["name"] ?? "RimWorld", (string?)node["issues"], [.. repoMods, .. mods]);
    }

    private static PinnedMod ParseMod(JsonNode n)
    {
        var self = (string?)n["source"] == "self";
        var id = ((string)n["packageId"]!).ToLowerInvariant();
        var mod = new PinnedMod(id, (string?)n["name"] ?? id, (string?)n["version"],
            (string?)n["url"], (string?)n["sha256"], self || ((bool?)n["embed"] ?? false), self);
        if (!self && (mod.Url == null || mod.Sha256 == null))
            throw new InvalidDataException($"{mod.PackageId} needs a url and a sha256, or \"source\": \"self\".");
        return mod;
    }

    private static Manifest LoadEmbedded() => Parse(Resource("pins.json")!, Resource("livetests.json"));

    public static string? Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        return stream == null ? null : new StreamReader(stream).ReadToEnd();
    }
}

internal static class Downloads
{
    /// <summary>A cached download of a pinned mod, fetched and checked on first use.</summary>
    public static async Task<ModFolder> EnsureAsync(PinnedMod mod, string cacheDir, HttpClient http, CancellationToken ct)
    {
        var dir = Path.Combine(cacheDir, $"{mod.PackageId}-{mod.Version ?? mod.Sha256![..12]}");
        var cached = FindMod(dir, mod.PackageId);
        if (cached != null) return cached;

        // Progress goes to stderr: fetch prints only the folder on stdout.
        Console.Error.WriteLine($"Downloading {mod.Name} {mod.Version}...");
        Directory.CreateDirectory(cacheDir);
        byte[] bytes;
        try
        {
            bytes = await http.GetByteArrayAsync(mod.Url, ct);
        }
        catch (HttpRequestException e)
        {
            throw new SetupException($"Could not download {mod.Url}: {e.Message}. Check your internet connection.");
        }
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (hash != mod.Sha256)
            throw new SetupException($"{mod.Url} has SHA-256 {hash}, expected {mod.Sha256}. Refusing to use it.");

        // Extract beside the final folder and rename, so an interrupted extraction is never mistaken for a cache hit.
        var temp = dir + ".partial";
        if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        using (var archive = new ZipArchive(new MemoryStream(bytes)))
            archive.ExtractToDirectory(temp);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.Move(temp, dir);
        return FindMod(dir, mod.PackageId) ?? throw new SetupException($"{mod.Url} does not contain {mod.PackageId}.");
    }

    // Release zips differ: some have the mod at the root, some in one subfolder.
    public static ModFolder? FindMod(string dir, string packageId)
    {
        if (!Directory.Exists(dir)) return null;
        return new[] { dir }.Concat(Directory.EnumerateDirectories(dir))
            .Select(ModFolder.Read)
            .FirstOrDefault(m => m?.PackageId == packageId);
    }
}

/// <summary>
/// The mods a published runner embeds (bundle.zip), unpacked once per content hash, in mods/&lt;package ID&gt;.
/// Developer builds have no bundle and take --mod/--test-mod instead.
/// </summary>
internal sealed class Bundle(string dir)
{
    public string Dir { get; } = dir;

    public ModFolder? Find(string packageId) => Downloads.FindMod(Path.Combine(Dir, "mods", packageId), packageId);

    public static Bundle? Extract(string workDir)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle.zip");
        if (resource == null) return null;
        var bytes = new byte[resource.Length];
        resource.ReadExactly(bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        var root = Path.Combine(workDir, "bundle");
        var dir = Path.Combine(root, hash);
        if (!Directory.Exists(dir))
        {
            var temp = dir + ".partial";
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            using (var archive = new ZipArchive(new MemoryStream(bytes)))
                archive.ExtractToDirectory(temp);
            Directory.Move(temp, dir);
        }
        // Other bundles are never linked again once their run's journal is replayed.
        foreach (var old in Directory.EnumerateDirectories(root).Where(d => !FsLinks.SamePath(d, dir)))
            Directory.Delete(old, recursive: true);
        return new Bundle(dir);
    }

    /// <summary>
    /// Writes the bundle a published runner embeds: the repo's own mods (from --mod), the test mod, the pinned mods
    /// marked embed, and the third-party notices.
    /// </summary>
    public static async Task WriteAsync(string zipPath, Manifest manifest, IReadOnlyList<ModFolder> mods, ModFolder testMod,
        string cacheDir, HttpClient http, CancellationToken ct)
    {
        var entries = new List<(string PackageId, ModFolder Folder)> { (Manifest.TestModId, testMod) };
        foreach (var pin in manifest.Mods.Where(m => m.Embed))
        {
            var folder = pin.Self
                ? mods.FirstOrDefault(m => m.PackageId == pin.PackageId)
                  ?? throw new SetupException($"{pin.Name} is this repo's own mod; pass its packaged folder with --mod.")
                : await Downloads.EnsureAsync(pin, cacheDir, http, ct);
            entries.Add((pin.PackageId, folder));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (packageId, folder) in entries)
        {
            var root = FsLinks.Resolve(folder.Path);
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                zip.CreateEntryFromFile(file, $"mods/{packageId}/{Path.GetRelativePath(root, file).Replace('\\', '/')}");
        }
        var notices = zip.CreateEntry("THIRD-PARTY-NOTICES.txt");
        await using (var writer = new StreamWriter(notices.Open()))
            await writer.WriteAsync(string.Join("\n", new[] { "THIRD-PARTY-NOTICES.txt", "casepack-THIRD-PARTY-NOTICES.txt" }
                .Select(Manifest.Resource).OfType<string>()));
        Console.WriteLine($"Bundled {string.Join(", ", entries.Select(e => e.PackageId))} into {zipPath}");
    }
}

/// <summary>
/// Finds each mod a run needs. A mod comes from --mod when given there, otherwise from the bundle, otherwise from its
/// pinned download; a mod nothing pins comes from the game's Mods folder, otherwise from the Steam Workshop folder.
/// </summary>
internal sealed class ModResolver(Manifest manifest, IReadOnlyList<ModFolder> explicitMods, Bundle? bundle, string cacheDir,
    HttpClient? http, GameInstall game)
{
    public async Task<ModFolder> ResolveAsync(ModRequirement required, CancellationToken ct) =>
        (await ResolveAsync([required], ct))[0];

    /// <summary>The mods, in the given order; a missing one is a setup error that lists every missing mod.</summary>
    public async Task<List<ModFolder>> ResolveAsync(IReadOnlyList<ModRequirement> requirements, CancellationToken ct)
    {
        List<ModFolder>? installed = null;
        var resolved = new List<ModFolder>();
        var missing = new List<string>();
        foreach (var required in requirements)
        {
            var mod = explicitMods.FirstOrDefault(m => m.PackageId == required.PackageId) ?? bundle?.Find(required.PackageId);
            var pin = manifest.Find(required.PackageId);
            if (mod == null && pin is { Self: false } && http != null)
                mod = await Downloads.EnsureAsync(pin, cacheDir, http, ct);
            if (mod == null && pin is { Self: true })
            {
                missing.Add($"  {required.Name} ({required.PackageId}): this build has no bundled copy; pass the folder you built with --mod");
                continue;
            }
            if (mod == null)
            {
                installed ??= Installed();
                var copies = installed.Where(m => m.PackageId == required.PackageId).ToList();
                // An installed copy for another game version would not load.
                mod = copies.FirstOrDefault(m => m.Supports(game.Version));
                if (mod == null)
                {
                    missing.Add($"  {required.Name} ({required.PackageId}): {required.Source}"
                        + (copies.Count > 0 ? $"\n    installed at {copies[0].Path}, but not for RimWorld {game.Version}" : ""));
                    continue;
                }
            }
            resolved.Add(mod);
        }
        if (missing.Count > 0)
            throw new SetupException("These mods are needed but not installed for this game version:\n"
                + string.Join("\n", missing)
                + "\nSubscribe to them on the Steam Workshop, or pass a mod folder with --mod.");
        return resolved;
    }

    private List<ModFolder> Installed() =>
        ModFolder.Scan(game.ModsDir).Where(m => !m.FolderName.StartsWith(ModStager.Prefix))
            .Concat(game.WorkshopDir == null ? [] : ModFolder.Scan(game.WorkshopDir)).ToList();
}
