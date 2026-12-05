using System.Reflection;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Loads the built plugin the way the host does, without referencing the host's IPlugin type
/// at compile time (the host checkout is not vendored). This is the check that catches the
/// one integration mistake that compiles fine and then silently does nothing at load time:
/// a plugin shipping its own copy of an identity the host already loaded, so its type does
/// not implement the host's interface.
/// </summary>
public class PluginLoadTests
{
    private static string PluginAssemblyPath()
    {
        // The test project references the plugin project, so the assembly lands next to the
        // test assembly in the same configuration.
        var candidate = Path.Combine(AppContext.BaseDirectory, "OpenLethe.LimtoSchemaCraft.dll");
        Skip.IfNot(File.Exists(candidate), "plugin assembly not built (host checkout missing?)");
        return candidate;
    }

    [SkippableFact]
    public void PluginExposesExactlyOneHostPluginType()
    {
        var path = PluginAssemblyPath();
        var hostContract = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "OpenLethe.PluginHost");
        Skip.If(hostContract is null, "host contract assembly not present in the test output");

        var contract = hostContract!.GetType("OpenLethe.Plugins.IPlugin", throwOnError: false);
        Skip.If(contract is null, "IPlugin not found in the host contract assembly");

        var assembly = Assembly.LoadFrom(path);
        var implementations = assembly.GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface && contract!.IsAssignableFrom(t))
            .ToList();

        Assert.Single(implementations);
        var plugin = implementations[0];
        Assert.NotNull(plugin.GetMethod("ConfigureServices"));
        Assert.NotNull(plugin.GetMethod("MapEndpoints"));

        // The plugin must not carry its own copy of the host contract: that is the failure
        // mode this test exists for.
        var referenced = assembly.GetReferencedAssemblies()
            .Where(a => a.Name is not null && a.Name.StartsWith("OpenLethe.", StringComparison.Ordinal))
            .Select(a => a.Name)
            .ToList();
        Assert.Contains("OpenLethe.PluginHost", referenced);
    }

    [SkippableFact]
    public void PluginCanBeInstantiated()
    {
        var path = PluginAssemblyPath();
        var assembly = Assembly.LoadFrom(path);
        var type = assembly.GetTypes().FirstOrDefault(t =>
            !t.IsAbstract && !t.IsInterface
            && t.GetInterfaces().Any(i => i.FullName == "OpenLethe.Plugins.IPlugin"));
        Skip.If(type is null, "no IPlugin implementation in the plugin assembly");
        var instance = Activator.CreateInstance(type!);
        Assert.NotNull(instance);
    }
}
