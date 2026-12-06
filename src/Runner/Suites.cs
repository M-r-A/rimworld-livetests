namespace LiveTests.Runner;

/// <summary>The suites of this build. The repo under test adds them in RegisterCasePack; the first is the default.</summary>
internal static partial class Suites
{
    public static readonly IReadOnlyList<SuiteDefinition> All = Collect();

    private static List<SuiteDefinition> Collect()
    {
        var suites = new List<SuiteDefinition>();
        RegisterCasePack(suites);
        return suites;
    }

    static partial void RegisterCasePack(List<SuiteDefinition> suites);

    public static SuiteDefinition Default => All.FirstOrDefault() ?? throw new SetupException("This build has no suites.");

    public static SuiteDefinition Get(string name) =>
        All.FirstOrDefault(s => s.Name == name)
        ?? throw new SetupException($"Unknown suite {name}. Suites: {string.Join(", ", All.Select(s => s.Name))}");
}
