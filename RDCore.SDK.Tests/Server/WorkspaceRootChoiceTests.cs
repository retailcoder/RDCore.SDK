using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using RDCore.SDK.Client;
using RDCore.SDK.Server;
using RDCore.SDK.Server.Configuration;

namespace RDCore.Tests.Server;

/// <summary>
/// A server is told its workspace twice: by the folder its client opened, in the <c>initialize</c> request, and by the folder it was started on
/// (<c>--workspace</c>). The client's folder wins, and the one it was started on is the workspace only when the client opened none. Two ways of writing one
/// folder are one folder; when the two are different folders, the server's settings and its children are the client's folder's, and the user is told.
/// </summary>
[TestClass]
public sealed class WorkspaceRootChoiceTests
{
    // a space in a folder's name is escaped in its URI.
    private static readonly string Parent = Path.Combine(Path.GetTempPath(), "rdcore root split");
    private static readonly string Project = Path.Combine(Parent, "Project1");

    private static InitializeParams Request(string? rootUri = null, params string[] workspaceFolders) => new()
    {
        RootUri = rootUri is null ? null : DocumentUri.From(rootUri),
        WorkspaceFolders = workspaceFolders.Length == 0 ? null
            : new Container<WorkspaceFolder>(workspaceFolders.Select(folder => new WorkspaceFolder { Uri = DocumentUri.From(folder), Name = "folder" })),
    };

    private static string UriOf(string folder) => new Uri(folder).AbsoluteUri;

    // ---- which folder it is ----

    [TestMethod]
    [DataRow("separator", DisplayName = "started on it with a separator at its end")]
    [DataRow("uri", DisplayName = "started on its file URI, a space escaped")]
    public void OneFolderWrittenTwoWays_IsOneFolder(string startedOn)
    {
        var started = startedOn == "separator" ? Project + Path.DirectorySeparatorChar : UriOf(Project);
        Assert.AreNotEqual(Project, started, "the folder is to be written another way than the request writes it");

        var root = WorkspaceRootChoice.Of(Request(UriOf(Project)), started);

        Assert.IsFalse(root.Differs);
        Assert.IsNull(root.Message);
        Assert.IsTrue(RDCore.SDK.Workspace.WorkspacePaths.Same(Project, root.Root!), root.Root);
    }

    [TestMethod]
    public void OneFolder_WhoseDriveIsWrittenInAnotherCase_IsOneFolder_OnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("a drive is Windows' own");
        }

        // the drive of the folder as the request gives it, in the other case.
        var requested = WorkspaceRootChoice.Of(Request(UriOf(Project)), null).Requested!;
        var drive = char.IsUpper(requested[0]) ? char.ToLowerInvariant(requested[0]) : char.ToUpperInvariant(requested[0]);
        Assert.IsTrue(char.IsLetter(drive) && requested[1] == ':', requested);

        Assert.IsFalse(WorkspaceRootChoice.Of(Request(UriOf(Project)), drive + requested[1..]).Differs);
    }

    [TestMethod]
    public void TwoFolders_AreTwo_AndTheOneTheClientOpenedIsTheRoot()
    {
        var other = Path.Combine(Parent, "Project2");

        var root = WorkspaceRootChoice.Of(Request(UriOf(Project)), other);

        Assert.IsTrue(root.Differs);
        Assert.IsTrue(RDCore.SDK.Workspace.WorkspacePaths.Same(Project, root.Root!), root.Root);
        StringAssert.Contains(root.Message, root.Requested, "the folder the client opened");
        Assert.IsTrue(RDCore.SDK.Workspace.WorkspacePaths.Same(other, root.Started!), root.Started);
        StringAssert.Contains(root.Message, root.Started, "the folder the server was started on");
    }

    [TestMethod]
    public void ARequestWithNoRootUri_GivesItsFirstWorkspaceFolder()
    {
        var root = WorkspaceRootChoice.Of(Request(null, UriOf(Parent), UriOf(Project)), Project);

        Assert.IsTrue(root.Differs, "the server was started on its second folder");
        Assert.IsTrue(RDCore.SDK.Workspace.WorkspacePaths.Same(Parent, root.Root!), root.Root);
    }

    [TestMethod]
    [DataRow(null, DisplayName = "no root and no folders")]
    [DataRow("untitled:Untitled-1", DisplayName = "a root that is not a folder")]
    public void ARequestThatOpensNoFolder_LeavesTheOneTheServerWasStartedOn(string? rootUri)
    {
        var root = WorkspaceRootChoice.Of(Request(rootUri), Project);

        Assert.IsNull(root.Requested);
        Assert.IsFalse(root.Differs);
        Assert.IsTrue(RDCore.SDK.Workspace.WorkspacePaths.Same(Project, root.Root!), root.Root);
    }

    [TestMethod]
    [DataRow("path", DisplayName = "started on its path")]
    [DataRow("uri", DisplayName = "started on its file URI")]
    public void TheFolderTheServerWasStartedOn_IsWrittenAsTheRequestWritesIt(string startedOn)
    {
        // a module the language server defines is addressed under the root, and one the environment host composes under the folder as its file URI names it:
        // one folder written two ways would be two modules of one name (on Windows, the drive in another case).
        var requested = WorkspaceRootChoice.Of(Request(UriOf(Project)), null).Requested!;

        var root = WorkspaceRootChoice.Of(Request(), startedOn == "path" ? Project : UriOf(Project));

        Assert.AreEqual(requested, root.Started);
        Assert.AreEqual(requested, root.Root);
    }

    // ---- what the server does with it ----

    [TestMethod]
    public void WhenTheTwoDiffer_TheServersChildrenAreStartedOnTheFolderTheClientOpened()
    {
        var workspace = new SdkWorkspaceOptions { WorkspaceUri = Project };

        var root = WorkspaceRootChoice.Of(Request(UriOf(Parent)), workspace.WorkspaceUri);

        Assert.IsTrue(RDCoreServerApp.TakeWorkspaceRoot(root, workspace, settings: null));
        Assert.IsNotNull(root.Message, "the user is told");
        // a quoted run is one argument: the folder has spaces in its name.
        var arguments = System.Text.RegularExpressions.Regex.Matches(
            RDCoreServerProcess.ServerArguments(1, "pipe", workspace.WorkspaceUri, LogLevel.Trace, verbose: false), "\"[^\"]*\"|\\S+")
            .Select(match => match.Value).ToArray();
        var startedOn = arguments[Array.IndexOf(arguments, "-w") + 1].Trim('"');
        Assert.IsTrue(RDCore.SDK.Workspace.WorkspacePaths.Same(Parent, startedOn), startedOn);
    }

    // the workspace is what the server's children are given, and the root is what the server addresses its modules under.
    [TestMethod]
    [DataRow(false, false, DisplayName = "no separator")]
    [DataRow(true, false, DisplayName = "a separator where the server was started")]
    [DataRow(false, true, DisplayName = "a separator in the request")]
    [DataRow(true, true, DisplayName = "a separator in both")]
    [DataRow(true, null, DisplayName = "a separator where the server was started, and no folder opened")]
    public void WhenTheTwoAreOne_NothingIsTold_AndTheWorkspaceIsWrittenAsTheRoot(bool startedWithSeparator, bool? openedWithSeparator)
    {
        var workspace = new SdkWorkspaceOptions { WorkspaceUri = UriOf(Project) + (startedWithSeparator ? "/" : "") };

        var root = WorkspaceRootChoice.Of(
            openedWithSeparator is { } separator ? Request(UriOf(Project) + (separator ? "/" : "")) : Request(), workspace.WorkspaceUri);

        Assert.IsFalse(RDCoreServerApp.TakeWorkspaceRoot(root, workspace, settings: null));
        Assert.IsNull(root.Message);
        Assert.AreEqual(WorkspaceRootChoice.Of(Request(UriOf(Project)), null).Root, root.Root);
        Assert.AreEqual(root.Root, workspace.WorkspaceUri);
    }

    [TestMethod]
    public void WhenNeitherNamesAFolder_TheWorkspaceStaysAsItIs()
    {
        var workspace = new SdkWorkspaceOptions { WorkspaceUri = "untitled:Untitled-1" };

        var root = WorkspaceRootChoice.Of(Request(), workspace.WorkspaceUri);

        Assert.IsNull(root.Root);
        Assert.IsFalse(RDCoreServerApp.TakeWorkspaceRoot(root, workspace, settings: null));
        Assert.AreEqual("untitled:Untitled-1", workspace.WorkspaceUri);
    }

    [TestMethod]
    public void TheRootOfTheFileSystem_KeepsItsSeparator()
    {
        var whole = OperatingSystem.IsWindows() ? "file:///c:/" : "file:///";

        Assert.AreEqual(OperatingSystem.IsWindows() ? @"c:\" : "/", WorkspaceRootChoice.Of(Request(whole), null).Root);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
    [DataRow("/", DisplayName = "as a path")]
    [DataRow("file:///", DisplayName = "as a URI")]
    public void AServerStartedOnTheRootOfTheFileSystem_HasItAsItsRoot(string started)
        => Assert.AreEqual("/", WorkspaceRootChoice.Of(Request(), started).Root);

    // a short name of Windows is another text for the folder, which only the disk can tell: the documents of the client have it, and so must the root.
    [TestMethod]
    public void AShortName_IsLeftAsTheClientWroteIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("a short name is Windows' own");
        }

        Assert.AreEqual(@"c:\Work\LEDGER~1", WorkspaceRootChoice.Of(Request("file:///C:/Work/LEDGER~1/"), null).Root);
    }
}
