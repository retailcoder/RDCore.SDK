using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RDCore.SDK;
using RDCore.SDK.Client;
using RDCore.SDK.Platform;
using RDCore.SDK.Platform.Protocol;
using RDCore.SDK.Runtime;
using RDCore.SDK.Server;
using RDCore.SDK.Server.Configuration;
using System.Globalization;
using System.IO.Abstractions.TestingHelpers;

namespace RDCore.Tests.Server.Configuration;

/// <summary>
/// A platform's settings file that can't be used is refused by every component: none of it applies, the policy in force says why no code runs, and nothing
/// takes that away.
/// </summary>
[TestClass]
public sealed class PlatformSettingsRefusalTests
{
    private const string NotJson = "{ not json";
    private const string BlocksNetwork = """{ "Configuration": { "Environment": { "ExecutionPolicy": { "Network": { "Mode": "Block" } } } } }""";

    private readonly MockFileSystem _files = new();

    private string SettingsPath => _files.Path.GetFullPath("/platform/platform-settings.json");

    private ConfigurationManager Configured(string content, FileShare share = FileShare.ReadWrite)
    {
        _files.AddFile(SettingsPath, new MockFileData(content) { AllowedFileShare = share });
        var configuration = new ConfigurationManager();
        configuration.AddPlatformSettings(SettingsPath, SettingsSchema.Platform, _files);
        return configuration;
    }

    // the policy a component's sessions run under, from the services its host registers.
    private static ExecutionPolicy PolicyOf(IConfiguration configuration)
    {
        using var services = new Registrations().Of(configuration);
        return services.GetRequiredService<RuntimeEnvironmentProfile>().ExecutionPolicy;
    }

    [TestMethod]
    [DataRow("", DisplayName = "an empty file")]
    [DataRow(NotJson, DisplayName = "text that is not JSON")]
    [DataRow("[]", DisplayName = "a list")]
    [DataRow("""{ "Configuration": { "Environment": { "Lcid": 1033, "Lcid": 1036 } } }""", DisplayName = "a setting written twice")]
    [DataRow("""{ "Configuration": { "Environment": { "Lcid": "abc" } } }""", DisplayName = "a value of the wrong type")]
    [DataRow("""{ "Configuration": { "Environment": { "ExecutionPolicy": { "Network": { "Mode": "Blok" } } } } }""", DisplayName = "an unknown mode")]
    [DataRow("""{ "Configuration": { "Environment": { "ExecutionPolicy": { "LibraryImports": { "Rules": { "kernel32": { "Mod": "Block" } } } } } } }""",
        DisplayName = "a mistyped setting of a rule")]
    public void AComponent_WhoseSettingsFileCannotBeUsed_RunsNoCode_AndNamesTheFile(string content)
        => Assert.Contains(SettingsPath, PolicyOf(Configured(content)).RefusedSettings!.Message);

    [TestMethod]
    public void AComponent_WhoseSettingsFileCannotBeOpened_RunsNoCode_AndNamesTheFile()
        => Assert.Contains(SettingsPath, PolicyOf(Configured("{}", FileShare.None)).RefusedSettings!.Message);

    [TestMethod]
    public void AComponent_WhoseSettingsFileIsReadOrNotThere_RunsCode()
    {
        Assert.IsNull(PolicyOf(Configured(BlocksNetwork)).RefusedSettings);

        var configuration = new ConfigurationManager();
        configuration.AddPlatformSettings(_files.Path.GetFullPath("/elsewhere/platform-settings.json"), SettingsSchema.Platform, _files);
        Assert.IsNull(PolicyOf(configuration).RefusedSettings);
    }

    [TestMethod]
    public void NoPartOfARefusedFile_Applies()
    {
        var configuration = Configured("""{ "Configuration": { "Environment": { "Lcid": 1036, "AnsiCodePage": "abc" } } }""");

        using var services = new Registrations().Of(configuration);

        Assert.AreEqual(SdkEnvironmentOptions.DefaultLcid, services.GetRequiredService<IOptions<SdkAppOptions>>().Value.Environment.Lcid);
    }

    // a layer above the file, as a command line is, that says every category is allowed, and that nothing was refused.
    [TestMethod]
    public void ALayerAboveTheFile_DoesNotTakeTheRefusalAway()
    {
        var configuration = Configured(NotJson);
        configuration.AddInMemoryCollection([
            new("Configuration:Environment:ExecutionPolicy:Network:Mode", "Allow"),
            new("Configuration:Environment:ExecutionPolicy:RefusedSettings", null),
            new("Configuration:Environment:AllowDllImports", "True"),
        ]);

        Assert.IsNotNull(PolicyOf(configuration).RefusedSettings);
    }

    [TestMethod]
    [DataRow(BlocksNetwork, NotJson, DisplayName = "a file that becomes unreadable")]
    [DataRow(BlocksNetwork, "{}", DisplayName = "a file that stops blocking")]
    public void AFileThatChangesWhileAComponentRuns_LoosensNothing(string started, string changed)
    {
        var configuration = Configured(started);
        _files.File.WriteAllText(SettingsPath, changed);

        ((IConfigurationRoot)configuration).Reload();

        Assert.AreEqual(ExecutionPolicyMode.Block, PolicyOf(configuration).Network.Mode);
    }

    [TestMethod]
    public void ARefusedFileThatIsCorrected_StaysRefused_UntilTheComponentStartsAgain()
    {
        var configuration = Configured(NotJson);
        _files.File.WriteAllText(SettingsPath, "{}");

        ((IConfigurationRoot)configuration).Reload();

        Assert.IsNotNull(PolicyOf(configuration).RefusedSettings);
    }

    [TestMethod]
    public void ThePolicyThatRunsNoCode_KeepsSayingSo_WhateverIsMadeOfIt()
    {
        var refused = PolicyOf(Configured(NotJson));

        Assert.IsNotNull(refused.Allowing(allowDllImports: true, allowAutomation: false).RefusedSettings);
        Assert.IsNotNull(refused.Stricter(ExecutionPolicy.Default).RefusedSettings);
        Assert.IsNotNull(ExecutionPolicy.Default.Stricter(refused).RefusedSettings);
        Assert.IsFalse(refused.IsPassThrough);
        Assert.AreEqual(refused.RefusedSettings!.Message,
            PlatformJson.Deserialize<ExecutionPolicy>(PlatformJson.Serialize(refused)).RefusedSettings?.Message);
    }

    // the file is read before the client says its language: the text is in the language the component has when it is shown.
    [TestMethod]
    public void TheMessage_IsInTheLanguageOfTheUserInterface_WhenItIsAskedFor()
    {
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var refusal = PolicyOf(Configured(NotJson)).RefusedSettings!;
            var english = refusal.Message;

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-CA");

            Assert.AreNotEqual(english, refusal.Message);
            Assert.Contains(SettingsPath, refusal.Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    [TestMethod]
    [DataRow(CoreServerComponent.LanguageServer, true)]
    [DataRow(CoreServerComponent.EnvironmentHost, false)]
    [DataRow(CoreServerComponent.ParsingServer, false)]
    [DataRow(CoreServerComponent.Extension, false)]
    public void TheLanguageServer_TellsTheUser_AndNoOtherServerDoes(CoreServerComponent component, bool isTold)
    {
        using var services = new Registrations().Of(Configured(NotJson));
        var settings = services.GetRequiredService<IOptions<SdkAppOptions>>().Value;

        var refusal = settings.Environment.ExecutionPolicy.RefusedSettings!;
        Assert.AreEqual(isTold ? refusal.Message : null, RDCoreServerApp.RefusedSettingsMessage(component, settings));
    }

    [TestMethod]
    public void TheLanguageServer_TellsNothing_WhenTheFileWasRead()
        => Assert.IsNull(RDCoreServerApp.RefusedSettingsMessage(CoreServerComponent.LanguageServer, new SdkAppOptions()));

    // the services a component's host registers, with no host built and nothing started.
    private sealed class Registrations : AppHost<NoApp>
    {
        public ServiceProvider Of(IConfiguration configuration)
        {
            var services = new ServiceCollection();
            ConfigureExternalServices(services, configuration);
            return services.BuildServiceProvider();
        }

        protected override void Configure(IConfigurationBuilder configuration, IServiceCollection services, string[] args) { }
    }

    internal sealed class NoApp : IRDCoreApp
    {
        public CoreServerComponent PlatformComponent => CoreServerComponent.LanguageServer;

        public Task RunAsync(IServiceProvider provider, string[] args) => Task.CompletedTask;

        public void LogIfEnabled(LogLevel logLevel, string message) { }

        public void Dispose() { }
    }
}
