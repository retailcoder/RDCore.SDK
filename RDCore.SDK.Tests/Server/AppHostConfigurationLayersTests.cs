using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RDCore.SDK;
using RDCore.SDK.Client;
using RDCore.SDK.Platform;
using RDCore.SDK.Server;
using RDCore.SDK.Server.Configuration;

namespace RDCore.Tests.Server;

/// <summary>
/// The configuration <see cref="AppHost{TApp}"/> builds has its layers in one order, from the platform's settings file to the command line, and a setting only
/// the platform sets is the platform's file's, or its default, whatever another layer says of it.
/// </summary>
/// <remarks>
/// The application's own folder and the user's are temporary ones, which the whole test process has while a test runs, as it has the environment variables and
/// the platform's settings file: these run on their own.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class AppHostConfigurationLayersTests
{
    private const string BaseDirectory = "APP_CONTEXT_BASE_DIRECTORY";
    private const string Setting = "Configuration:Server:TraceLevel";
    private const string PlatformSetting = "Configuration:Audit:Capacity";

    // each layer, from the lowest, and the level it says: a level says which layer it is from.
    private static readonly (string Layer, string Level)[] Layers =
    [
        ("DOTNET_ environment", "None"),
        ("platform file", "Critical"),
        ("appsettings.json", "Error"),
        ("appsettings.Production.json", "Warning"),
        ("user file", "Information"),
        ("environment", "Debug"),
        ("command line", "Trace"),
    ];

    private readonly Dictionary<string, string?> _variables = [];
    private object? _baseDirectory;
    private string _folder = null!;

    private static string PlatformFile => PlatformEnvironment.Default.SettingsPath;

    [TestInitialize]
    public void MakeTheProcessesFoldersTemporary()
    {
        Assert.IsFalse(File.Exists(PlatformFile), $"a test leaves the platform's settings file of the test process alone: {PlatformFile}");
        _folder = Path.Combine(Path.GetTempPath(), "RDCore", "configuration-layers", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_folder, "app"));
        Directory.CreateDirectory(Path.Combine(_folder, "user"));

        _baseDirectory = AppContext.GetData(BaseDirectory);
        AppContext.SetData(BaseDirectory, Path.Combine(_folder, "app") + Path.DirectorySeparatorChar);
        SetVariable(PlatformEnvironment.UserDataEnvironmentVariable, Path.Combine(_folder, "user"));
        SetVariable("DOTNET_ENVIRONMENT", "Production");
        LayersApp.Configuration = null;
    }

    [TestCleanup]
    public void PutTheProcessBack()
    {
        AppContext.SetData(BaseDirectory, _baseDirectory);
        foreach (var (name, value) in _variables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        File.Delete(PlatformFile);
        Directory.Delete(_folder, recursive: true);
    }

    private void SetVariable(string name, string value)
    {
        _variables.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    // has a layer say its level, and a capacity of the audit log, which only the platform sets: 16 in the platform's file, and 1 in any other.
    private void Say(string layer, string level, List<string> commandLine)
    {
        switch (layer)
        {
            case "DOTNET_ environment":
                SetVariable("DOTNET_Configuration__Server__TraceLevel", level);
                SetVariable("DOTNET_Configuration__Audit__Capacity", "1");
                break;
            case "platform file": Write(PlatformFile, level, capacity: 16); break;
            case "appsettings.json" or "appsettings.Production.json": Write(Path.Combine(_folder, "app", layer), level, capacity: 1); break;
            case "user file": Write(UserSettingsStore.PathIn(PlatformEnvironment.Default), level, capacity: 1); break;
            case "environment":
                SetVariable("Configuration__Server__TraceLevel", level);
                SetVariable("Configuration__Audit__Capacity", "1");
                break;
            case "command line":
                commandLine.AddRange(["--trace-level", level, $"--{PlatformSetting}=1"]);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(layer), layer, null);
        }
    }

    private static void Write(string path, string level, int capacity)
        => File.WriteAllText(path, $$"""{ "Configuration": { "Server": { "TraceLevel": "{{level}}" }, "Audit": { "Capacity": {{capacity}} } } }""");

    private static async Task<IReadOnlyDictionary<string, string?>> ConfigurationOfTheHostAsync(IEnumerable<string> commandLine)
    {
        using var host = new LayersAppHost();
        Assert.AreEqual(0, await host.RunAsync([.. commandLine]));
        return LayersApp.Configuration ?? throw new InvalidOperationException("The application did not run.");
    }

    // the layers up to one, which is then the one that says it: each layer is above every one before it.
    [TestMethod]
    [DataRow("DOTNET_ environment")]
    [DataRow("platform file")]
    [DataRow("appsettings.json")]
    [DataRow("appsettings.Production.json")]
    [DataRow("user file")]
    [DataRow("environment")]
    [DataRow("command line")]
    public async Task ASetting_IsTheHighestLayersThatSaysIt(string highest)
    {
        List<string> commandLine = [];
        foreach (var (layer, level) in Layers.Take(Array.FindIndex(Layers, each => each.Layer == highest) + 1))
        {
            Say(layer, level, commandLine);
        }

        var configuration = await ConfigurationOfTheHostAsync(commandLine);

        Assert.AreEqual(Layers.Single(layer => layer.Layer == highest).Level, configuration[Setting]);
    }

    [TestMethod]
    [DataRow(true, "16", DisplayName = "the platform's file's")]
    [DataRow(false, "4096", DisplayName = "its default, where the platform's file does not say it")]
    public async Task ASettingOnlyThePlatformSets_IsNoOtherLayers(bool inThePlatformFile, string expected)
    {
        List<string> commandLine = [];
        foreach (var (layer, level) in Layers.Where(each => inThePlatformFile || each.Layer != "platform file"))
        {
            Say(layer, level, commandLine);
        }

        var configuration = await ConfigurationOfTheHostAsync(commandLine);

        Assert.AreEqual(expected, configuration[PlatformSetting]);
        Assert.AreEqual("Trace", configuration[Setting], "the other layers are read");
    }

    // a process with no host reads the configuration a host started with no command line has, setting for setting: a layer that one of the two moves, adds or
    // drops is told by the row that reaches it.
    [TestMethod]
    [DataRow("DOTNET_ environment")]
    [DataRow("platform file")]
    [DataRow("appsettings.json")]
    [DataRow("appsettings.Production.json")]
    [DataRow("user file")]
    [DataRow("environment")]
    public async Task TheConfigurationReadWithNoHost_IsTheHosts(string highest)
    {
        List<string> commandLine = [];
        foreach (var (layer, level) in Layers.Take(Array.FindIndex(Layers, each => each.Layer == highest) + 1))
        {
            Say(layer, level, commandLine);
        }

        var read = SettingsOf(ApplicationSettingsConfiguration.Read(SettingsSchema.Platform));

        CollectionAssert.AreEquivalent((await ConfigurationOfTheHostAsync([])).ToList(), read.ToList());
        Assert.AreEqual(Layers.Single(layer => layer.Layer == highest).Level, read[Setting]);
        Assert.AreEqual(highest == "DOTNET_ environment" ? "4096" : "16", read[PlatformSetting]);
    }

    // a host that puts its command line in its configuration as a server's does. The platform's command line has no option that names a setting by its path,
    // and refuses one; this host lets it through, as one with a command line of its own may, and it is no layer all the same.
    private sealed class LayersAppHost : AppHost<LayersApp>
    {
        public override bool TryAnswerCommandLine(string[] args, out int exitCode)
        {
            exitCode = 0;
            return false;
        }

        protected override void Configure(IConfigurationBuilder configuration, IServiceCollection services, string[] args)
            => configuration.AddInMemoryCollection(
                SdkCommandLine.Parse([.. args.Where(arg => !arg.StartsWith("--Configuration:", StringComparison.Ordinal))]).ToConfigurationOverrides());
    }

    internal sealed class LayersApp(IConfiguration configuration) : IRDCoreApp
    {
        // what the configuration of the last application that ran said of each setting.
        public static IReadOnlyDictionary<string, string?>? Configuration { get; set; }

        public CoreServerComponent PlatformComponent => CoreServerComponent.LanguageServer;

        public Task RunAsync(IServiceProvider provider, string[] args)
        {
            Configuration = SettingsOf(configuration);
            return Task.CompletedTask;
        }

        public void LogIfEnabled(LogLevel logLevel, string message) { }

        public void Dispose() { }
    }

    // a setting only the platform sets answers for its path, and is listed only where a layer says it: it is asked for.
    private static Dictionary<string, string?> SettingsOf(IConfiguration configuration)
        => new(configuration.GetSection(SettingsSchema.Root).AsEnumerable().Where(setting => setting.Value is not null), StringComparer.OrdinalIgnoreCase)
        {
            [PlatformSetting] = configuration[PlatformSetting],
        };
}
