using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RDCore.SDK.Runtime;
using RDCore.SDK.Server.Configuration;

namespace RDCore.Tests.Server.Configuration;

/// <summary>
/// <see cref="SdkExecutionPolicyOptions.ReadFrom"/> refuses a settings file whose policy cannot be used, naming the file and the setting.
/// </summary>
[TestClass]
public sealed class ExecutionPolicyFileRefusalTests
{
    private const string Key = "Configuration:Environment:ExecutionPolicy";

    private static ExecutionPolicy Read(string content, out IReadOnlyList<ExecutionPolicyIssue> issues, out string path, FileShare share = FileShare.ReadWrite)
    {
        var files = new MockFileSystem();
        path = files.Path.GetFullPath("/platform/platform-settings.json");
        files.AddFile(path, new MockFileData(content) { AllowedFileShare = share });
        return SdkExecutionPolicyOptions.ReadFromFile(path, files, out issues);
    }

    private static string Policy(string section) => $$"""{ "Configuration": { "Environment": { "ExecutionPolicy": {{section}} } } }""";

    private static string Refusal(string content, FileShare share = FileShare.ReadWrite)
    {
        var path = string.Empty;
        var refusal = Assert.ThrowsExactly<InvalidDataException>(() => Read(content, out _, out path, share));
        Assert.Contains(path, refusal.Message);
        return refusal.Message;
    }

    [TestMethod]
    [DataRow("""{ "LibraryImports": { "Mode": "Blok" } }""", ":LibraryImports:Mode", "\"Blok\"", DisplayName = "a mode with an unknown name")]
    [DataRow("""{ "LibraryImports": { "Mode": 7 } }""", ":LibraryImports:Mode", "7", DisplayName = "a number for a mode")]
    [DataRow("""{ "LibraryImports": { "Mode": "1" } }""", ":LibraryImports:Mode", "\"1\"", DisplayName = "a number in a text")]
    [DataRow("""{ "LibraryImports": { "Mode": null } }""", ":LibraryImports:Mode", "null", DisplayName = "a null mode")]
    [DataRow("""{ "Network": { "Audit": "Everything" } }""", ":Network:Audit", "\"Everything\"", DisplayName = "an unknown audit level")]
    [DataRow("""{ "LibraryImports": null }""", ":LibraryImports", "null", DisplayName = "a null category")]
    [DataRow("""{ "LibraryImports": [ "Block" ] }""", ":LibraryImports", "Block", DisplayName = "a list for a category")]
    [DataRow("""{ "LibraryImports": "Block" }""", ":LibraryImports", "Block", DisplayName = "a text for a category")]
    [DataRow("null", "ExecutionPolicy", "null", DisplayName = "a null policy")]
    [DataRow("""{ "LibraryImports": { "UntrustedFunctions": "kernel32!Beep" } }""", ":UntrustedFunctions", "kernel32!Beep", DisplayName = "a text for a list")]
    [DataRow("""{ "LibraryImports": { "TrustedLibraries": [ 5 ] } }""", ":TrustedLibraries", "5", DisplayName = "a number in a list")]
    [DataRow("""{ "Automation": { "Rules": { "Excel": "Block" } } }""", ":Automation:Rules:Excel", "Block", DisplayName = "a text for a rule")]
    [DataRow("""{ "Automation": { "Rules": { "Excel": { "Mode": "Off" } } } }""", ":Rules:Excel:Mode", "\"Off\"", DisplayName = "a rule's unknown mode")]
    [DataRow("""{ "LibraryImports": { "Mod": "Block" } }""", ":LibraryImports:Mod", "Mod", DisplayName = "a misspelt field of a category")]
    [DataRow("""{ "LibaryImports": { "Mode": "Block" } }""", ":LibaryImports", "LibaryImports", DisplayName = "a misspelt category")]
    public void APolicyThatCannotBeUsed_IsRefused_NamingTheSettingAndValue(string section, string setting, string value)
    {
        var message = Refusal(Policy(section));

        Assert.Contains(setting, message);
        Assert.Contains(value, message);
    }

    [TestMethod]
    [DataRow("""{ "ExecutionPolicy": {} }""", "ExecutionPolicy", Key, DisplayName = "the policy at the root")]
    [DataRow("""{ "Configuration": { "ExecutionPolicy": {} } }""", "Configuration:ExecutionPolicy", Key, DisplayName = "the policy under Configuration")]
    [DataRow("""{ "Configuration:ExecutionPolicy:Network:Mode": "Block" }""", "Configuration:ExecutionPolicy", Key, DisplayName = "the same, as one name")]
    [DataRow("""{ "Configuration": { "Environment": { "LibraryImports": { "Mode": "Block" } } } }""", "Environment:LibraryImports",
        Key + ":LibraryImports", DisplayName = "a category beside the policy")]
    [DataRow("""{ "Configuration": { "Environment": { "Environment": { "Mode": "Block" } } } }""", "Configuration:Environment:Environment",
        Key + ":Environment", DisplayName = "the Environment category beside the policy")]
    [DataRow("""{ "Environment": { "Mode": "Block" } }""", "Environment:Mode", Key, DisplayName = "the Environment category at the root")]
    [DataRow("""{ "Configuration": { "AllowDllImports": false } }""", "Configuration:AllowDllImports",
        "Configuration:Environment:AllowDllImports", DisplayName = "a switch under Configuration")]
    [DataRow("""{ "AllowAutomation": false }""", "AllowAutomation", "Configuration:Environment:AllowAutomation", DisplayName = "a switch at the root")]
    [DataRow("""{ "Configuration": { "Environment": { "UntrustedFunctions": [ "kernel32!Beep" ] } } }""", "Environment:UntrustedFunctions",
        Key + ":LibraryImports:UntrustedFunctions", DisplayName = "a list of grants beside the policy")]
    [DataRow("""{ "Configuration": { "Environment.ExecutionPolicy.Network.Mode": "Block" } }""", "Configuration:Environment.ExecutionPolicy.Network.Mode",
        Key, DisplayName = "the documented dotted name")]
    [DataRow("""{ "Environment.ExecutionPolicy.Network.Mode": "Block" }""", "Environment.ExecutionPolicy.Network.Mode", Key,
        DisplayName = "the dotted name at the root")]
    [DataRow("""{ "Configuration": { "Environment.AllowDllImports": false } }""", "Configuration:Environment.AllowDllImports",
        "Configuration:Environment:AllowDllImports", DisplayName = "a switch by its dotted name")]
    [DataRow("""{ "Configuration": { "Platform": { "ExecutionPolicy": { "Network": { "Mode": "Block" } } } } }""",
        "Configuration:Platform:ExecutionPolicy", Key, DisplayName = "the policy under Platform")]
    [DataRow("""{ "Configuration": { "CLI": { "AllowAutomation": false } } }""", "Configuration:CLI:AllowAutomation",
        "Configuration:Environment:AllowAutomation", DisplayName = "a switch in a component's section")]
    [DataRow("""{ "Other": [ { "ExecutionPolicy": {} } ] }""", "Other:0:ExecutionPolicy", Key, DisplayName = "the policy in a list")]
    [DataRow("""{ "Configuration": { "Environment": { "ExecutionPolicy": { "AllowDllImports": false } } } }""", "ExecutionPolicy:AllowDllImports",
        "Configuration:Environment:AllowDllImports", DisplayName = "a switch inside the policy")]
    [DataRow("""{ "Configuration": { "Rules": {} } }""", "Configuration:Rules", Key, DisplayName = "rules with no category")]
    [DataRow("""{ "Configuration": { "Environment": { "AllowDllImports": "no" } } }""", "Environment:AllowDllImports", "true, false",
        DisplayName = "an unreadable switch")]
    [DataRow("""{ "Configuration": [] }""", "Configuration", "[]", DisplayName = "a list for Configuration")]
    [DataRow("""{ "Configuration:Environment:ExecutionPolicy:Network:Mode": "Block", """
        + """ "configuration": { "Environment": { "ExecutionPolicy": { "Network": { "Mode": "Allow" } } } } }""",
        "Network:Mode", "Network:Mode", DisplayName = "a setting written twice")]
    public void AFileThatCannotBeUsed_IsRefused_NamingTheSettingAndWhereItGoes(string content, string setting, string expected)
    {
        var message = Refusal(content);

        Assert.Contains(setting, message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expected, message, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    [DataRow("""{ "Configuration": { "Audit": {} } }""", DisplayName = "the audit log's section, which has the name of a rule's field")]
    [DataRow("""{ "Configuration": { "Environment": { "Configuration": "Release", "Regional": {} } } }""", DisplayName = "settings of the environment")]
    [DataRow("""{ "Configuration": { "CLI": { "Theme": "dark" }, "Diagnostics": { "Mode": "x" } } }""", DisplayName = "a component's own section")]
    [DataRow("""{ "Logging": { "LogLevel": { "Microsoft.Hosting": "Warning" } } }""", DisplayName = "a name with a dot")]
    [DataRow("""{ "Logging": {}, "Logging": {} }""", DisplayName = "an empty section written twice")]
    [DataRow("""{ "Configuration:Environment:AllowDllImports": true }""", DisplayName = "a switch, the whole path as one name")]
    [DataRow("""{ "Configuration": { "Environment": { "ExecutionPolicy": { "Automation": { "Rules": { "Lib.ExecutionPolicy": { "Mode": "Block" } } } } } } }""",
        DisplayName = "a rule's key, which names no setting")]
    public void ASettingThatIsNoKeyOfThePolicyOutOfPlace_IsNotRefused(string content) => Read(content, out _, out _);

    [TestMethod]
    public void ARuleWithOnlyAMisspeltField_IsIgnored_AndReportedAsAnIssue()
    {
        var policy = Read(Policy("""{ "LibraryImports": { "Rules": { "kernel32": { "Mod": "Block" } } } }"""), out var issues, out _);

        Assert.HasCount(1, issues);
        Assert.AreEqual(ExecutionPolicyIssueKind.NothingSet, issues[0].Kind);
        Assert.AreEqual(ExecutionPolicyMode.Allow, policy.RuleFor(ExecutionCategory.LibraryImports, new ExecutionTarget("kernel32", null)).Mode);
    }

    [TestMethod]
    [DataRow("", DisplayName = "an empty file")]
    [DataRow("{ \"Configuration\": { not json", DisplayName = "text that is not JSON")]
    [DataRow("[]", DisplayName = "a list at the root")]
    public void AFileThatIsNotAJsonObject_IsRefused(string content) => Refusal(content);

    [TestMethod]
    public void AFileThatIsNotJson_IsRefused_NamingTheLine()
    {
        var message = Refusal("{\n  \"Configuration\": {\n    \"a\": 1 \"b\": 2\n  }\n}");

        Assert.Contains("3", message[(message.IndexOf(".json", StringComparison.Ordinal) + 5)..]);
    }

    [TestMethod]
    public void AFileThatCannotBeOpened_IsRefused() => Refusal(Policy("{}"), FileShare.None);

    [TestMethod]
    [DataRow(typeof(UnauthorizedAccessException), DisplayName = "a file that may not be read")]
    [DataRow(typeof(IOException), DisplayName = "a file that cannot be read")]
    [DataRow(typeof(System.Security.SecurityException), DisplayName = "any other failure")]
    public void AFileThatCannotBeRead_IsRefused_EvenWhereItIsNotSaidToExist(Type thrown)
    {
        var files = Unreadable(thrown);

        var refusal = Assert.ThrowsExactly<InvalidDataException>(() => SdkExecutionPolicyOptions.ReadFromFile("platform-settings.json", files, out _));

        Assert.Contains("platform-settings.json", refusal.Message);
        Assert.IsInstanceOfType(refusal.InnerException, thrown);
    }

    [TestMethod]
    [DataRow(typeof(FileNotFoundException), DisplayName = "no file")]
    [DataRow(typeof(DirectoryNotFoundException), DisplayName = "no folder")]
    public void AFileThatIsNotFound_AllowsEverything(Type thrown)
    {
        var policy = SdkExecutionPolicyOptions.ReadFromFile("platform-settings.json", Unreadable(thrown), out var issues);

        Assert.IsEmpty(issues);
        Assert.AreEqual(ExecutionPolicy.Default, policy);
    }

    // a file system whose read throws, and which says the file is not there.
    private static IFileSystem Unreadable(Type thrown)
    {
        var files = Substitute.For<IFileSystem>();
        files.Path.IsPathRooted(Arg.Any<string>()).Returns(true);
        files.File.Exists(Arg.Any<string>()).Returns(false);
        files.File.ReadAllBytes(Arg.Any<string>()).Throws((Exception)Activator.CreateInstance(thrown)!);
        return files;
    }

    [TestMethod]
    [DataRow("{}", DisplayName = "an empty object")]
    [DataRow("""{ "Logging": { "LogLevel": null } }""", DisplayName = "other settings only")]
    [DataRow("""{ "Configuration": { "Environment": { "Lcid": "not a number" } } }""", DisplayName = "another setting that cannot be bound")]
    public void AFileWithNoPolicy_AllowsEverything(string content)
    {
        var policy = Read(content, out var issues, out _);

        Assert.IsEmpty(issues);
        Assert.AreEqual(ExecutionPolicy.Default, policy);
    }

    [TestMethod]
    public void AFileThatIsNotThere_AllowsEverything()
    {
        var files = new MockFileSystem();

        var policy = SdkExecutionPolicyOptions.ReadFromFile(files.Path.GetFullPath("/platform/platform-settings.json"), files, out var issues);

        Assert.IsEmpty(issues);
        Assert.AreEqual(ExecutionPolicy.Default, policy);
    }

    [TestMethod]
    [DataRow("""{ "Configuration:Environment:ExecutionPolicy:Network:Mode": "block" }""", DisplayName = "the whole path as one name")]
    [DataRow("""
        // comments and a trailing comma are read, as the platform reads them.
        { "configuration": { "environment": { "executionPolicy": { "network": { "mode": "Block", }, }, }, }, }
        """, DisplayName = "comments, trailing commas, any case")]
    public void APolicyWrittenAsTheConfigurationReadsIt_IsRead(string content)
    {
        var policy = Read(content, out var issues, out _);

        Assert.IsEmpty(issues);
        Assert.AreEqual(ExecutionPolicyMode.Block, policy.Network.Mode);
    }

    [TestMethod]
    public void AGrantWrittenByItsIndex_IsRead()
    {
        var policy = Read(Policy("""{ "LibraryImports:TrustedLibraries:0": "mylib" }"""), out _, out _);

        Assert.IsTrue(policy.Trusts(new ExecutionTarget("mylib", null)));
    }

    [TestMethod]
    public void ASwitchThatIsOff_BlocksItsCategory()
    {
        var policy = Read("""{ "Configuration": { "Environment": { "AllowDllImports": false } } }""", out _, out _);

        Assert.AreEqual(ExecutionPolicyMode.Block, policy.LibraryImports.Mode);
        Assert.AreEqual(ExecutionPolicyMode.Allow, policy.Automation.Mode);
    }

    [TestMethod]
    public void AMisspeltFieldOfARule_BesideAFieldItHas_IsAnIssue_AndTheFieldItHasApplies()
    {
        var policy = Read(Policy("""{ "LibraryImports": { "Rules": { "kernel32": { "Audit": "All", "Mod": "Block" } } } }"""), out var issues, out _);

        Assert.HasCount(1, issues);
        Assert.AreEqual(ExecutionPolicyIssueKind.UnknownField, issues[0].Kind);
        Assert.AreEqual("Mod", issues[0].Field);
        Assert.AreEqual("kernel32", issues[0].Key);
        Assert.AreEqual(ExecutionAuditLevel.All, policy.RuleFor(ExecutionCategory.LibraryImports, new ExecutionTarget("kernel32", null)).Audit);
    }
}
