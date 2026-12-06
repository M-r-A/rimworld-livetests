using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiveTests.Runner;

internal static partial class Acceptance
{
    public static string Show(IEnumerable<JsonObject> pair) => string.Join(" | ", pair.Select(p => p.ToJsonString()));

    /// <summary>
    /// ERROR/FATAL lines, plus lines with one of the suite's error markers, such as errors a mod's own logger writes
    /// inside INFO lines. An exception's first stack frame is appended after " | ", so a known issue can tell apart
    /// errors whose message is generic.
    /// </summary>
    public static IEnumerable<string> LoggedErrors(string text, IReadOnlyCollection<string> markers)
    {
        var lines = Peer.Ansi().Replace(text, "").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (!ErrorLine().IsMatch(lines[i]) && !markers.Any(m => lines[i].Contains(m))) continue;
            // RimWorld puts a [Ref ...] line between the message and the trace.
            var frame = lines.Skip(i + 1).Take(2).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("at "));
            yield return frame == null ? lines[i] : lines[i] + " | " + frame;
        }
    }

    [GeneratedRegex(@"^\d\d:\d\d:\d\d\s+(ERROR|FATAL)\b")]
    private static partial Regex ErrorLine();
}

internal sealed class CaseFailure(string message) : Exception(message);

/// <summary>A case this machine cannot run, such as one that needs a game window shown. Stops the batch without failing it.</summary>
internal sealed class CaseBlocked(string message) : Exception(message);

internal sealed record KnownIssue(string Id, Regex Pattern, string Description)
{
    /// <summary>The harness's known issues, then those of the repo under test.</summary>
    public static IReadOnlyList<KnownIssue> LoadEmbedded() =>
        new[] { "known-issues.json", "casepack-known-issues.json" }
            .Select(name => Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            .Where(stream => stream != null)
            .SelectMany(stream =>
            {
                using (stream) return Parse(new StreamReader(stream!).ReadToEnd());
            })
            .ToList();

    public static IReadOnlyList<KnownIssue> Parse(string json) =>
        JsonNode.Parse(json)!.AsArray().Select(n => new KnownIssue((string)n!["id"]!,
            new Regex((string)n["pattern"]!), (string)n["description"]!)).ToList();

    public static KnownIssue? Match(IEnumerable<KnownIssue> issues, string line) =>
        issues.FirstOrDefault(i => i.Pattern.IsMatch(line));
}
