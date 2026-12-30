using System.Globalization;
using System.IO.Abstractions;
using NSubstitute;
using RDCore.SDK.Runtime.Libraries;
using RDCore.SDK.Workspace;
using RDCore.SDK.Workspace.Forms;

namespace RDCore.Tests.Workspace;

/// <summary>
/// A path that a project's file names and that leads to another machine is refused before anything is asked of the file system with it
/// (<see cref="ProjectFilePaths"/>), whoever reads it.
/// </summary>
[TestClass]
public sealed class ProjectFilePathsTests
{
    private const string Local = @"C:\Work\Proj";
    private const string OnAShare = @"\\host.example\share\Proj";
    private const string Elsewhere = @"\\host.example\share";

    // by its text alone: the file system is asked nothing at all, whichever file system the test runs on.
    [TestMethod]
    [DataRow(Local, @"\\host.example\share\Plain.bas", true)]
    [DataRow(Local, "//host.example/share/Plain.bas", true)]
    [DataRow(Local, @"/\host.example\share\Plain.bas", true)]
    [DataRow(Local, @"\\192.0.2.10\share\HasTil~1.bas", true)]
    [DataRow(Local, @"\\host.example", true)]
    [DataRow(Local, @"/\/host.example/share", true)]
    [DataRow(Local, @"\\.\pipe\Name", true)]
    [DataRow(Local, @"\\?\C:\Work\Proj\Main.bas", true)]
    [DataRow(Local, @"\\?\UNC\host.example\share\Main.bas", true)]
    [DataRow(Local, @"\??\UNC\host.example\share\Main.bas", true)]
    [DataRow("/home/me/Proj", "//host.example/share/Plain.bas", true)]
    [DataRow(OnAShare, @"\\other.example\share\Main.bas", true)]
    [DataRow(OnAShare, @"\\host.example\other\Main.bas", true)]
    [DataRow(OnAShare, @"\\?\UNC\host.example\share\Main.bas", true)]
    [DataRow(OnAShare, @"\\HOST.example\Share\Common\Util.bas", false, DisplayName = "the share the project was opened from")]
    [DataRow(Local, @"Z:\Common\Util.bas", false, DisplayName = "a mapped drive")]
    [DataRow(Local, @"C:\Work\Shared\Util.bas", false, DisplayName = "a drive")]
    public void APath_IsRefusedByItsText(string folder, string path, bool refused)
    {
        var files = new GuardedFileSystem();

        Assert.AreEqual(refused, ProjectFilePaths.LeavesTheMachine(files, folder, path));
        Assert.IsEmpty(files.Asked, string.Join("; ", files.Asked));
    }

    [TestMethod]
    [DataRow(Local, "lnk/Through.bas", @"C:\Work\Proj\lnk", Elsewhere, true)]
    [DataRow(Local, @"lnk\Sub\Through~1.bas", @"C:\Work\Proj\lnk", Elsewhere, true)]
    [DataRow(Local, @"Sub\..\lnk\Through.bas", @"C:\Work\Proj\lnk", Elsewhere, true)]
    [DataRow(Local, @"..\Proj\lnk\Through.bas", @"C:\Work\Proj\lnk", Elsewhere, true)]
    [DataRow(Local, @"C:\Work\Proj\lnk\Through.bas", @"C:\Work\Proj\lnk", Elsewhere, true)]
    [DataRow(Local, @"lnk::$INDEX_ALLOCATION\Through.bas", @"C:\Work\Proj\lnk", Elsewhere, true)]
    [DataRow(Local, "Main.bas", @"C:\Work\Proj\Main.bas", Elsewhere + @"\Main.bas", true, DisplayName = "the file is the link")]
    [DataRow(Local, @"..\lnk\Through.bas", @"C:\Work\lnk", Elsewhere, true, DisplayName = "a link beside the project's folder")]
    [DataRow(Local, @"lnk\Through.bas", @"C:\Work\Proj\lnk", @"GLOBALROOT\Device\Mup\host.example\share", true)]
    [DataRow(Local, @"lnk\Through.bas", @"C:\Work\Proj\lnk", @"unc\host.example\share", true)]
    [DataRow(Local, @"lnk\Through.bas", @"C:\Work\Proj\lnk", "lnk", true, DisplayName = "a link to itself")]
    [DataRow("/home/me/Proj", "lnk/Through.bas", "/home/me/Proj/lnk", "//host.example/share", true)]
    [DataRow(Local, @"lnk\Through.bas", @"C:\Work\Proj\lnk", @"D:\Shared", false, DisplayName = "a link to another drive")]
    [DataRow(Local, @"lnk\Through.bas", @"C:\Work\Proj\lnk", @"Global\Shared", false, DisplayName = "a link to a folder beside it")]
    [DataRow(OnAShare, @"lnk\Through.bas", OnAShare + @"\lnk", Elsewhere + @"\Common", false, DisplayName = "a link on the share the project was opened from")]
    [DataRow(Local, @"..\..\..\\\host.example\share\Main.bas", @"C:\Work\Proj\lnk", Elsewhere, false, DisplayName = "a path that climbs stops at the root of its drive")]
    [DataRow(Local, "file://host.example/share/Main.bas", @"C:\Work\Proj\lnk", Elsewhere, false, DisplayName = "no path is a URI: it is a name under the project's folder")]
    [DataRow(Local, @"C:\Work\lnk\Through.bas", @"C:\Work\lnk", Elsewhere, false, DisplayName = "an absolute path outside the project's folder is as it was")]
    public void APathThroughALink_IsRefusedByTheTargetOfTheLink(string folder, string path, string link, string target, bool refused)
    {
        var files = new GuardedFileSystem((link, target));

        Assert.AreEqual(refused, ProjectFilePaths.LeavesTheMachine(files, folder, path));
        if (folder != OnAShare)
        {
            files.AssertNothingLeft();
        }
    }

    // Windows reads a name that ends with spaces or periods as written where a separator follows it, and drops them at the end of a path.
    [TestMethod]
    [DataRow(Local, "sq /x.png", @"C:\Work\Proj\sq \", true, DisplayName = "a space, with more after it")]
    [DataRow(Local, "two../x.png", @"C:\Work\Proj\two..\", true, DisplayName = "periods, with more after it")]
    [DataRow(Local, "sq ", @"C:\Work\Proj\sq \", false, DisplayName = "a space that ends the path is dropped")]
    [DataRow("/home/me/Proj", "sq /x.png", "/home/me/Proj/sq ", true, DisplayName = "no separator is added where one at the end follows a link")]
    public void ALinksName_IsReadAsTheFileSystemReadsIt(string folder, string path, string readsTheLink, bool refused)
    {
        var files = Substitute.For<IFileSystem>();
        files.FileInfo.New(Arg.Any<string>()).Returns(call =>
        {
            var isLink = call.Arg<string>() == readsTheLink;
            var info = Substitute.For<IFileInfo>();
            info.Attributes.Returns(isLink ? FileAttributes.ReparsePoint : FileAttributes.Normal);
            info.LinkTarget.Returns(isLink ? Elsewhere : null);
            return info;
        });

        Assert.AreEqual(refused, ProjectFilePaths.LeavesTheMachine(files, folder, path));
    }

    // C:lnk\Through.bas is relative to the current folder of the drive, which is the project's when rdc is started there.
    [TestMethod]
    [DataRow(Local, @"C:lnk\Through.bas", true)]
    [DataRow(Local, @"c:Sub\..\lnk\Through.bas", true)]
    [DataRow(Local, @"C:..\beside\Through.bas", true, DisplayName = "it climbs to a link beside the project's folder")]
    [DataRow(@"C:\Work", @"C:beside\Through.bas", true, DisplayName = "the current folder is the one above the project's")]
    [DataRow(Local, @"C:..\Shared\Util.bas", false, DisplayName = "it climbs to a folder of this machine")]
    [DataRow(@"D:\Work", @"C:lnk\Through.bas", false, DisplayName = "the current folder is on another drive")]
    [DataRow(Local, "C:Main.bas", false)]
    public void APathRelativeToADrive_IsRefusedByWhereTheCurrentFolderLeadsIt(string current, string path, bool refused)
    {
        var files = new GuardedFileSystem((@"C:\Work\Proj\lnk", Elsewhere), (@"C:\Work\beside", Elsewhere)) { CurrentDirectory = current };

        Assert.AreEqual(refused, ProjectFilePaths.LeavesTheMachine(files, Local, path));
        files.AssertNothingLeft();
    }

    [TestMethod]
    public void APathRelativeToADrive_OfAProjectOnAShare_IsRefusedByWhereTheCurrentFolderLeadsIt()
    {
        var files = new GuardedFileSystem((@"C:\Work\beside", @"\\other.example\share")) { CurrentDirectory = @"C:\Work" };

        Assert.IsTrue(ProjectFilePaths.LeavesTheMachine(files, OnAShare, @"C:beside\Through.bas"));
        Assert.IsFalse(ProjectFilePaths.LeavesTheMachine(files, OnAShare, @"C:Shared\Util.bas"));
    }

    // a file a form names, on a file system that has regard to case, whichever platform the test runs on.
    [TestMethod]
    [DataRow("assets/app.ico", "/home/me/Proj/assets/app.ico", DisplayName = "the exact name, though another differs in case")]
    [DataRow("assets/APP.ICO", "/home/me/Proj/assets/APP.ICO", DisplayName = "the other exact name")]
    [DataRow(@"assets\icons\save.png", "/home/me/Proj/assets/icons/save.png", DisplayName = "written with the other separator")]
    [DataRow("./assets//icons/save.png", "/home/me/Proj/assets/icons/save.png")]
    [DataRow("Assets/Icons/Save.PNG", "/home/me/Proj/assets/icons/save.png", DisplayName = "the only one that differs in case, folders included")]
    [DataRow("DOCS/readme.md", "/home/me/Proj/docs/ReadMe.md", DisplayName = "one of two folders that differ in case has the file")]
    [DataRow("my.assets/a..b.png", "/home/me/Proj/my.assets/a..b.png", DisplayName = "periods in names")]
    public void AFileAProjectNames_IsTheExactOne_ThenTheOnlyOneInAnotherCase(string path, string file)
    {
        Assert.AreEqual(file, ProjectFilePaths.FileOf(new CaseSensitiveFiles().FileSystem, "/home/me/Proj", path, out var problem));
        Assert.IsNull(problem);
    }

    [TestMethod]
    [DataRow("assets/App.ico", ProjectFilePathProblem.SeveralInAnotherCase)]
    [DataRow("assets/none.ico", ProjectFilePathProblem.NotFound)]
    [DataRow("assets/icons", ProjectFilePathProblem.NotFound, DisplayName = "a folder")]
    [DataRow("assets/app.ico/x.png", ProjectFilePathProblem.NotFound, DisplayName = "a file in the place of a folder")]
    [DataRow("lnk/app.ico", ProjectFilePathProblem.AnotherMachine)]
    [DataRow("LNK/app.ico", ProjectFilePathProblem.AnotherMachine, DisplayName = "a link that differs in case")]
    [DataRow("Assets/Linked.ico", ProjectFilePathProblem.AnotherMachine, DisplayName = "a file that is a link, and differs in case")]
    public void AFileAProjectNames_ThatIsNotToBeOpened_SaysWhy(string path, ProjectFilePathProblem expected)
    {
        var files = new CaseSensitiveFiles();

        Assert.IsNull(ProjectFilePaths.FileOf(files.FileSystem, "/home/me/Proj", path, out var problem));
        Assert.AreEqual(expected, problem);
        Assert.IsEmpty(files.Left, string.Join("; ", files.Left));
    }

    [TestMethod]
    [DataRow("//host.example/app.ico")]
    [DataRow(@"\\host.example\share\app.ico")]
    [DataRow(@"\\?\C:\app.ico")]
    [DataRow("/app.ico")]
    [DataRow(@"\app.ico")]
    [DataRow(@"C:\app.ico")]
    [DataRow("C:app.ico")]
    [DataRow("https://host.example/app.ico")]
    [DataRow("app.ico:stream")]
    [DataRow("../app.ico")]
    [DataRow(@"assets\..\app.ico", DisplayName = "a .. that stays in the folder")]
    [DataRow("assets/.. /app.ico", DisplayName = "a .. with a space")]
    [DataRow("a\0b.ico", DisplayName = "a NUL")]
    [DataRow("assets/nul.ico")]
    [DataRow("COM1/app.ico")]
    [DataRow("")]
    [DataRow(".")]
    public void AFileAProjectNames_OutsideItsFolder_IsRefusedByItsText(string path)
    {
        var files = Substitute.For<IFileSystem>();

        Assert.IsNull(ProjectFilePaths.FileOf(files, "/home/me/Proj", path, out var problem));
        Assert.AreEqual(ProjectFilePathProblem.NotUnderFolder, problem);
        Assert.IsEmpty(files.ReceivedCalls());
    }

    // a folder with a drive keeps its own separator, and one that ends with a separator has no second one.
    [TestMethod]
    [DataRow(Local)]
    [DataRow(Local + @"\")]
    public void AFileAProjectNames_IsUnderTheFolderAsItIsWritten(string folder)
    {
        var files = Substitute.For<IFileSystem>();
        files.File.Exists(@"C:\Work\Proj\assets\app.ico").Returns(true);

        Assert.AreEqual(@"C:\Work\Proj\assets\app.ico", ProjectFilePaths.FileOf(files, folder, "assets/app.ico", out _));
    }

    [TestMethod]
    public void AFileAProjectNames_InAFolderThatCannotBeRead_IsNotFound()
    {
        var files = Substitute.For<IFileSystem>();
        files.Directory.EnumerateFileSystemEntries(Arg.Any<string>()).Returns(_ => throw new UnauthorizedAccessException());

        Assert.IsNull(ProjectFilePaths.FileOf(files, "/home/me/Proj", "assets/app.ico", out var problem));
        Assert.AreEqual(ProjectFilePathProblem.NotFound, problem);
    }

    [TestMethod]
    [DataRow("en")]
    [DataRow("fr")]
    public void EachProblemOfAPath_HasItsOwnMessage_WhichNamesThePathAndTheFolder(string culture)
    {
        var messages = Enum.GetValues<ProjectFilePathProblem>()
            .Select(problem => ProjectFilePaths.MessageOf(problem, "/home/me/Proj", "assets/app.ico", CultureInfo.GetCultureInfo(culture))).ToArray();

        CollectionAssert.AllItemsAreUnique(messages);
        foreach (var message in messages)
        {
            StringAssert.Contains(message, culture == "fr" ? "« assets/app.ico »" : "'assets/app.ico'");
            StringAssert.Contains(message, culture == "fr" ? "« /home/me/Proj »" : "'/home/me/Proj'");
        }
    }

    // files in memory whose names have regard to case, which a MockFileSystem has on some platforms only; lnk and assets/linked.ico lead to another machine,
    // and what is asked of them, or under them, but whether they are links would leave this one.
    private sealed class CaseSensitiveFiles
    {
        private const string Folder = "/home/me/Proj/";
        private static readonly string[] Files = ["assets/app.ico", "assets/APP.ICO", "assets/icons/save.png", "docs/ReadMe.md", "Docs/other.md", "my.assets/a..b.png"];
        private static readonly string[] Links = ["lnk", "assets/linked.ico"];

        public CaseSensitiveFiles()
        {
            FileSystem.Path.GetFileName(Arg.Any<string>()).Returns(call => call.Arg<string>()[(call.Arg<string>().LastIndexOf('/') + 1)..]);
            FileSystem.File.Exists(Arg.Any<string>()).Returns(call => Files.Contains(Asked(call.Arg<string>())));
            FileSystem.Directory.Exists(Arg.Any<string>()).Returns(call => Asked(call.Arg<string>()) is var name && Files.Any(file => file.StartsWith(name + "/", StringComparison.Ordinal)));
            FileSystem.Directory.EnumerateFileSystemEntries(Arg.Any<string>()).Returns(call =>
            {
                var under = Asked(call.Arg<string>());
                return [.. Files.Concat(Links).Where(file => file.StartsWith(under, StringComparison.Ordinal)).Select(file => Folder + under + file[under.Length..].Split('/')[0]).Distinct()];
            });
            FileSystem.FileInfo.New(Arg.Any<string>()).Returns(call =>
            {
                var isLink = Links.Contains(call.Arg<string>()[Folder.Length..]);
                var info = Substitute.For<IFileInfo>();
                info.Attributes.Returns(isLink ? FileAttributes.ReparsePoint : FileAttributes.Normal);
                info.LinkTarget.Returns(isLink ? "//host.example/share" : null);
                return info;
            });
        }

        public IFileSystem FileSystem { get; } = Substitute.For<IFileSystem>();

        public List<string> Left { get; } = [];

        private string Asked(string path)
        {
            var name = path[Folder.Length..];
            if (Links.Any(link => name == link || name.StartsWith(link + "/", StringComparison.Ordinal)))
            {
                Left.Add(path);
            }

            return name;
        }
    }

    // the names are Windows' on every platform: a project is built on one and cloned on another.
    [TestMethod]
    [DataRow("App", true)]
    [DataRow("Gestion des \u00E9t\u00E9s - 2.0", true, DisplayName = "spaces, accents, hyphens and periods")]
    [DataRow("Acme Inc.", true)]
    [DataRow("..App", true)]
    [DataRow("Console", true)]
    [DataRow("COM10", true)]
    [DataRow("My.CON", true)]
    [DataRow(@"\\host.example\share\App", false)]
    [DataRow("//host.example/share/App", false)]
    [DataRow(@"..\App", false)]
    [DataRow("Sub/App", false)]
    [DataRow("C:App", false)]
    [DataRow("..", false)]
    [DataRow(".", false)]
    [DataRow("", false)]
    [DataRow(" ", false)]
    [DataRow("CON", false)]
    [DataRow("nul", false)]
    [DataRow("Nul.Tools", false)]
    [DataRow("NUL .Tools", false)]
    [DataRow("LPT1", false)]
    [DataRow("COM\u00B9", false, DisplayName = "COM and a superscript 1")]
    [DataRow("What?", false)]
    [DataRow("A*", false)]
    [DataRow("A|B", false)]
    [DataRow("A<B", false)]
    [DataRow("A>B", false)]
    [DataRow("A\"B", false)]
    [DataRow("A\tB", false, DisplayName = "a control character")]
    public void TheNameOfAProject_NamesAFile_WhenItIsOneName(string name, bool namesAFile)
        => Assert.AreEqual(namesAFile, ProjectFilePaths.NamesAFile(name));

    [TestMethod]
    [DataRow(@"D:\Shared\second", DisplayName = "an absolute target")]
    [DataRow(@"..\..\Other\second", DisplayName = "a relative target")]
    public void ALinkToALink_IsFollowedByTheirTexts(string first)
    {
        var second = first.StartsWith("D:", StringComparison.Ordinal) ? first : @"C:\Other\second";
        var files = new GuardedFileSystem((@"C:\Work\Proj\lnk", first), (second, Elsewhere));

        Assert.IsTrue(ProjectFilePaths.LeavesTheMachine(files, Local, @"lnk\Through.bas"));
        files.AssertNothingLeft();
    }

    [TestMethod]
    [DataRow(Local, @"\\host.example\share\Plain.bas", null, VbpImportNoteKind.AnotherMachine)]
    [DataRow(Local, @"//192.0.2.10/share/HasTil~1.bas", null, VbpImportNoteKind.AnotherMachine)]
    [DataRow(Local, @"\\.\pipe\Name", null, VbpImportNoteKind.AnotherMachine)]
    [DataRow(null, @"\\host.example\share\Plain.bas", null, VbpImportNoteKind.AnotherMachine)]
    [DataRow(Local, @"D:\Shared\Util.bas", null, VbpImportNoteKind.AbsolutePath)]
    [DataRow(Local, @"C:\Work\Shared\Util.bas", "../Shared/Util.bas", null)]
    [DataRow(Local, "C:Util.bas", null, VbpImportNoteKind.AbsolutePath, DisplayName = "relative to a drive")]
    [DataRow(Local, @"C:\Work\Proj\Sub\Main.bas", "Sub/Main.bas", null)]
    [DataRow(Local, @"..\Shared\Util~1.bas", "../Shared/Util~1.bas", null)]
    [DataRow(Local, @"..\..\..\..\Util.bas", "../../Util.bas", null, DisplayName = "no higher than the drive")]
    [DataRow(OnAShare, @"\\HOST.example\Share\Common\Util.bas", "../Common/Util.bas", null)]
    [DataRow(OnAShare, @"\\other.example\share\Util.bas", null, VbpImportNoteKind.AnotherMachine)]
    public void AModuleOfAVbp_IsListedRelative_OrNotedForWhatItsPathIs(string? folder, string path, string? listed, VbpImportNoteKind? note)
    {
        var import = VbpProjectImporter.Import($"Module=Util; {path}\r\n", "Proj.vbp", new CompositeLibrarySource(), folder);

        Assert.AreEqual(listed, import.Project.Modules.SingleOrDefault()?.RelativeUri);
        Assert.AreEqual(note is { } kind ? new VbpImportNote(kind, path) : null, import.Notes.SingleOrDefault());
    }

    [TestMethod]
    public void AProject_IsReadWithoutItsRefusedFiles_AndIsItselfWhenItHasNone()
    {
        var files = new GuardedFileSystem((@"C:\Work\Proj\lnk", Elsewhere));
        var local = new RDCoreProject
        {
            Modules = [new RDCoreModule { RelativeUri = "Main.bas" }],
            OtherFiles = [new RDCoreFile { RelativeUri = "ReadMe.md" }],
            Folders = ["Sub"],
        };
        var project = local with
        {
            Modules = [new RDCoreModule { RelativeUri = "lnk/A.bas" }, .. local.Modules],
            OtherFiles = [.. local.OtherFiles, new RDCoreFile { RelativeUri = @"\\host.example\share\Proj.res" }],
            Folders = ["lnk", .. local.Folders],
        };

        var read = ProjectFilePaths.WithoutRefused(files, Local, project);

        Assert.AreEqual("Main.bas", read.Modules.Single().RelativeUri);
        Assert.AreEqual("ReadMe.md", read.OtherFiles.Single().RelativeUri);
        Assert.AreEqual("Sub", read.Folders.Single());
        Assert.AreSame(local, ProjectFilePaths.WithoutRefused(files, Local, local));
        files.AssertNothingLeft();
    }

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "rdcore-paths", "Proj");

    private static Task<ProjectFile> OpenAsync(GuardedFileSystem files)
        => ProjectFileLoaderTests.Loader(files).LoadOrSynthesizeAsync(Root, SupportedLanguages.VB6);

    // whoever opens the folder refuses each file, and says which: the project lists it as the .vbp does.
    [TestMethod]
    public async Task AFolderOfAVbp_ListsWhatIsRefused_AsTheVbpWritesIt()
    {
        var files = new GuardedFileSystem((Path.Combine(Root, "lnk"), Elsewhere));
        files.AddFile(Path.Combine(Root, "Proj.vbp"), new(
            "Module=Main; Main.bas\r\nModule=A; \\\\host.example\\share\\HasTil~1.bas\r\nModule=B; lnk\\Through.bas\r\nResFile32=\"\\\\host.example\\share\\Proj.res\"\r\n"));

        var project = (await OpenAsync(files)).ProjectInfo;

        CollectionAssert.AreEqual(new[] { "Main.bas", "lnk/Through.bas", @"\\host.example\share\HasTil~1.bas" }, project.Modules.Select(module => module.RelativeUri).ToArray());
        CollectionAssert.AreEqual(new[] { @"\\host.example\share\Proj.res" }, project.OtherFiles.Select(file => file.RelativeUri).ToArray());
        files.AssertNothingLeft();
    }

    [TestMethod]
    public async Task AFolderWithNoProjectFile_ListsAModuleThatIsALink_Unread()
    {
        var files = new GuardedFileSystem((Path.Combine(Root, "Linked.bas"), Elsewhere + @"\Linked.bas"));
        files.AddFile(Path.Combine(Root, "Linked.bas"), new("Attribute VB_Name = \"Linked\"\r\n"));
        files.AddFile(Path.Combine(Root, "Main.bas"), new("Attribute VB_Name = \"Main\"\r\n"));

        var project = (await OpenAsync(files)).ProjectInfo;

        CollectionAssert.AreEqual(new[] { "Linked.bas", "Main.bas" }, project.Modules.Select(module => module.RelativeUri).ToArray());
        files.AssertNothingLeft();
    }

    [TestMethod]
    public void AFolderOfAWorkspace_ThatIsALinkToAnotherMachine_IsRefused()
    {
        var files = new GuardedFileSystem((Path.Combine(Root, "Linked"), Elsewhere));
        files.AddFile(Path.Combine(Root, WorkspaceFile.FileName), new("""{ "Folders": [ "Linked", "App" ] }"""));
        files.AddDirectory(Path.Combine(Root, "App"));

        var list = WorkspaceFolderList.Read(files, Root)!;

        Assert.AreEqual(new RefusedWorkspaceFolder(WorkspaceFolderRefusal.AnotherMachine, "Linked"), list.Refused.Single());
        Assert.AreEqual("App", list.Folders.Single().Name);
        StringAssert.Contains(list.Refused.Single().ToMessage(list.WorkspaceFilePath, CultureInfo.InvariantCulture), "link to another machine");
        files.AssertNothingLeft();
    }

    [TestMethod]
    [DataRow("Dialog.frm", "Dialog.frx", "Dialog.frx")]
    [DataRow("Dialog.frm", "lnk/Dialog.frx", "lnk", DisplayName = "in a folder that is a link")]
    [DataRow("Dialog.rdform", "", null, DisplayName = "the document of an RDForms form")]
    public void TheCompanionOfAForm_ThatIsALinkToAnotherMachine_IsNotRead(string module, string cited, string? link)
    {
        var path = Path.Combine(Root, module);
        var source = "VERSION 5.00\r\nBegin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} Dialog \r\n   OleObjectBlob   =   \"" + cited + "\":0000\r\nEnd\r\nAttribute VB_Name = \"Dialog\"\r\n";
        var document = FormDesigner.RDFormsDocumentOf(path);
        var files = new GuardedFileSystem((link is null ? document : Path.Combine(Root, link), Elsewhere));

        var read = FormDesigner.ReadCompanion(files, path, source, out var problem);

        Assert.IsTrue(read.IsEmpty);
        Assert.IsInstanceOfType<IOException>(problem);
        files.AssertNothingLeft();
    }

    [TestMethod]
    [DataRow("en", "'lnk/A.bas', listed by the project in 'C:\\Work', is not loaded")]
    [DataRow("fr", "« lnk/A.bas », listé par le projet de « C:\\Work », n'est pas chargé")]
    public void ARefusal_NamesThePath_InTheLanguageOfTheReader(string culture, string expected)
        => Assert.StartsWith(expected, ProjectFilePaths.RefusalOf(@"C:\Work", "lnk/A.bas", CultureInfo.GetCultureInfo(culture)));
}
