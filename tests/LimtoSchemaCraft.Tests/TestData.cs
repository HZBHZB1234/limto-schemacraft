using LimtoSchemaCraft.Static;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Locates the game's static tables. The tables are game data and are never vendored into
/// this repository, so every test that needs them first asks for them here and skips when
/// the machine has no checkout.
/// </summary>
internal static class TestData
{
    private const string EnvVar = "LIMTO_STATIC_DATA";

    private static readonly string[] Candidates =
    [
        @"E:\desktop\work\PortableLethe\server\src\OpenLethe.Resources\StaticData",
        @"..\..\..\..\PortableLethe\server\src\OpenLethe.Resources\StaticData",
    ];

    public static string? Root
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable(EnvVar);
            if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return configured;
            foreach (var candidate in Candidates)
            {
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(Path.Combine(full, "static-data", "schema-craft"))) return full;
            }
            return null;
        }
    }

    public static StaticBundle Bundle()
    {
        var root = Root;
        return StaticBundle.Load(root);
    }

    /// <summary>Skips the calling test when no static tables are available.</summary>
    public static StaticBundle RequireBundle()
    {
        var root = Root;
        Skip.If(root is null, "schema-craft static data not found (set LIMTO_STATIC_DATA)");
        var bundle = StaticBundle.Load(root);
        Skip.IfNot(bundle.Available, "schema-craft tables incomplete: " + string.Join("; ", bundle.Diagnostics));
        return bundle;
    }
}
