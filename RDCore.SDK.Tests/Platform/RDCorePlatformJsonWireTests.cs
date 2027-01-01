using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using RDCore.SDK.Client;
using RDCore.SDK.Model.Errors;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Platform;
using RDCore.SDK.Platform.Protocol;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Semantics.Refactoring;
using RDCore.SDK.Server.Serialization;
using RDCore.SDK.Workspace;
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using OmniSharpSerializer = OmniSharp.Extensions.JsonRpc.ISerializer;

namespace RDCore.Tests.Platform;

/// <summary>
/// A client that has only <c>RDCore.SDK.Protocols</c> writes and reads every message of it with <see cref="RDCorePlatformJson.Options"/>; the platform's own processes
/// write and read them with OmniSharp's Newtonsoft serializers. The JSON must be the same both ways, member for member.
/// </summary>
[TestClass]
public sealed class RDCorePlatformJsonWireTests
{
    private static readonly Uri Module = new("file:///c:/workspace/Module1.bas");

    private static readonly SourceRange Range = new(1, 2, 3, 4);

    /// <summary>
    /// One message of each Protocol type, with every member off its default, and what the platform puts on the wire for it: its SDK wrapper where the wrapper
    /// writes it differently from Newtonsoft's defaults (<see cref="SystemTextJsonBridge{T}"/>), the message itself otherwise.
    /// </summary>
    private static IEnumerable<(object Message, object OnTheWire)> Messages()
    {
        static (object, object) Same(object message) => (message, message);

        yield return Same(new SessionStatusParams { WaitMilliseconds = 250 });
        yield return Same(new SessionStatusResult
        {
            IsComposed = true,
            ProjectName = "VBAProject",
            ModuleCount = 3,
            ReferenceCount = 2,
            FormsLoaded = 1,
            Memory = new SessionMemoryStatus { ReservedBytes = 1, AvailableBytes = 2, AllocatedBytes = 3, FreeBytes = 4, CommittedBytes = 5, LargestFreeBlock = 6 },
        });
        yield return Same(new SessionExecuteParams { Source = "Debug.Print 1", ModuleName = "Module1", EntryPoint = "Main", Debug = true, SessionModule = true });
        yield return Same(new ExecuteResult
        {
            Outcome = ExecutionOutcome.Suspended,
            ExitCode = 4,
            FormsShown = true,
            Output = ["1"],
            DurationMilliseconds = 42,
            StreamedLines = 7,
            Diagnostics = ["RDC00001"],
            ErrorNumber = 13,
            ErrorMessage = "Type mismatch",
            ErrorVerbose = "Form1 is still loaded",
            ErrorCode = "VBR00013",
            ErrorTitle = "Type mismatch",
            ErrorSource = "VBAProject",
            ErrorLine = 3,
            ErrorCharacter = 4,
            ErrorModule = "Module1",
            ErrorDocumentUri = Module,
            ErrorLineNumber = 100,
            ConditionError = "x",
            StackTrace = [new ExecuteStackFrame("Main", 1, 2, [5, 6]) { Module = "Module1", DocumentUri = Module }],
            ReturnValue = new RunValue("Long", "5"),
            ByRef = new Dictionary<string, RunValue> { ["total"] = new("Double", "7.5") },
            Dialogs = [new ExecuteDialog { Kind = ExecuteDialogKind.InputBox, Title = "Calc", Prompt = "Name?", Style = 4, Answered = true, Result = 6, Value = "Ada" }],
            WaitedOnUserMilliseconds = 700,
            RefusedCalls = [new ExecuteRefusal { Call = "CreateObject", Reason = "automation is off", Module = "Module1", DocumentUri = Module, Line = 3, Character = 8 }],
            StoppedAtTimeLimit = true,
        });
        yield return Same(new ExecuteResult
        {
            Outcome = ExecutionOutcome.RuntimeError,
            ErrorNumber = 6,
            ErrorDetails = new VBErrorDetails("Overflow",
                new VBErrorExpression("Binary", "Module1.Main.x", new SourceLocation(Module, Range)),
                [new VBErrorFrame("node-1", [new VBErrorOperand("Long", "40000"), new VBErrorOperand("Variant", null)], new VBErrorCoercion(new VBErrorOperand("Long", "40000"), "Integer"))],
                FramesTruncated: true),
        });
        yield return Same(new SessionDiscardParams { ModuleName = "Module1", EndProgram = true });
        yield return Same(new DiscardResult { Discarded = 2 });
        yield return Same(new SessionPeekParams { Address = 16 });
        yield return Same(new PeekResult { Address = 16, IsAllocated = true, Value = 255 });
        yield return Same(new SessionPokeParams { Address = 16, Value = 7 });
        yield return Same(new PokeResult { Address = 16, IsWritten = true });
        yield return Same(new PokeResult { Address = 16, Error = "the program is running" });

        yield return Same(new SessionMessageBoxParams { Prompt = "Hello", Title = "Title", Style = 4, Output = ["before"] });
        yield return Same(new MessageBoxResult { Handled = true, Result = 6 });
        yield return Same(new SessionInputBoxParams { Prompt = "Name?", Title = "Title", Default = "x", XPos = 10, YPos = 20, Output = ["before"] });
        yield return Same(new InputBoxResult { Handled = true, Cancelled = true, Value = "y" });

        yield return Same(new SessionDebugResumeParams { Step = StepKind.Over });
        yield return Same(new SessionDebugResumeParams { Step = null });
        yield return Same(new SessionDebugPauseParams());
        yield return Same(new SessionDebugGotoParams { Line = 4, Label = "Retry" });
        yield return Same(new SessionDebugEditStatusParams());
        yield return Same(new SessionDebugTerminateParams { Wipe = true });
        yield return Same(new SessionDebugBreakpointsParams { ModuleName = "Module1", DocumentUri = Module, Breakpoints = [new SessionBreakpointLine { Line = 2, IsEnabled = false, Condition = "i > 3" }] });
        yield return Same(new SessionDebugErrorBreakParams { Mode = ErrorBreakMode.Unhandled });
        yield return Same(new SessionDebugStackParams());
        yield return Same(new SessionDebugVariablesParams { FrameId = 1, Scope = DebugVariableScope.Module, Reference = 9 });
        yield return Same(new SessionDebugEvaluateParams { FrameId = 1, Expression = "i + 1" });
        yield return Same(new SessionDebugExecuteParams { FrameId = 1, Statement = "i = 2" });
        yield return Same(new SessionDebugStoppedParams
        {
            Stop = new ExecuteResult { Outcome = ExecutionOutcome.Suspended, Output = ["clicked"], StackTrace = [new ExecuteStackFrame("Command1_Click", 4, 4) { Module = "Form1" }] },
        });

        yield return Same(new DebugAck { Acted = true });
        yield return Same(new DebugGotoResult { Moved = true, Reason = "moved", Line = 4, Character = 0 });
        yield return Same(new DebugGotoResult { Moved = false, Reason = null });
        yield return Same(new DebugEditStatusResult
        {
            Suspended = true,
            Edits = ImmutableArray.Create(
                new DebugEdit { Name = "Module1.Main", Kind = DebugEditKind.Restart, Reason = "signature", ModuleUri = Module, Range = Range },
                new DebugEdit { Name = "Module1.Other", ModuleUri = null, Range = null }),
        });
        yield return Same(new DebugBreakpointsResult { Breakpoints = [new DebugBreakpoint(2, true), new DebugBreakpoint(3, false, "Expected: expression")], Judged = true });
        yield return Same(new DebugStackResult { Frames = [new DebugStackFrame(1, "Main", "Module1", 2, 3, [4], "ErrHandler") { BeginsAnEvent = true, DocumentUri = Module }, new DebugStackFrame(2, "Other", "Module1", 5, 6)] });
        yield return Same(new DebugVariablesResult { Variables = [new DebugVariable("i", "1", "Integer"), new DebugVariable("o", "Object", "Class1", 3)], NotListed = 2 });
        yield return Same(new DebugEvaluateResult { Success = true, Value = "2", Type = "Integer", Reference = 1, Error = "none", Output = ["x"], EndedTheProgram = true });

        yield return Same(new PlatformInitializeParams
        {
            ExpectedComponent = CoreServerComponent.LanguageServer,
            Expected = new CorePlatformClientCapabilities
            {
                Parsing = new ParserCapabilities { ParseFullDocument = new ParseFullDocument(true) },
                EnvironmentHost = new EnvironmentHostCapabilities { DefineSymbols = new DefineSymbols(true), ProjectAnalysis = new ProjectAnalysis(true) },
                LanguageServer = new LanguageServerCapabilities
                {
                    SessionExecute = new SessionExecute(true), SessionInteraction = new SessionInteraction(true), SessionStops = new SessionStops(true),
                    Unattended = new Unattended(true),
                },
            },
        });
        yield return Same(new PlatformInitializeParams { ExpectedComponent = CoreServerComponent.LanguageServer, Expected = new CorePlatformClientCapabilities { LanguageServer = new() } });
        yield return Same(new PlatformInitializeResult { Component = CoreServerComponent.LanguageServer, Provided = ["SessionExecute", "SessionStatus"] });

        // declared by an extension's assembly and read from its manifest, in no capability group: written as they are.
        yield return Same(new DiagnoseDocument(true));
        yield return Same(new DiagnoseProject(true));
        yield return Same(new DiagnoseProjectModules(true));
        yield return Same(new CliCommand(true));

        // a client's opt-out of the dialogs, as the handshake carries it.
        yield return Same(new Unattended(true));

        yield return Same(new SourceLocation(Module, Range));

        yield return (new RubberduckIndenterSettingsParams(), new RubberduckIndenterSettingsRequest());

        var read = new RubberduckIndenterSettingsResult
        {
            Source = RubberduckIndenterSettingsSource.SmartIndenterRegistry,
            Values = new Dictionary<string, JsonElement>
            {
                ["IndentProc"] = JsonSerializer.SerializeToElement("Y"),
                ["AlignDimCol"] = JsonSerializer.SerializeToElement(15),
            },
            TabWidth = 4,
        };
        yield return (read, new RubberduckIndenterSettingsReply(read));

        var apply = new RubberduckIndenterSettingsApplyParams { Source = RubberduckIndenterSettingsSource.RubberduckConfig, Settings = new() { ["Formatting.IndentSpaces"] = "2" } };
        yield return (apply, new RubberduckIndenterSettingsApplyRequest(apply));
        yield return Same(new RubberduckIndenterSettingsApplyResult { Applied = 1, Refused = ["Formatting.Nope"] });

        var listed = new ListSettingValueParams { Key = "Analysis.DisabledDiagnostics", Value = "RDC01001", Scope = SettingScope.Workspace, Remove = true, Document = Module };
        yield return (listed, new ListSettingValueRequest(listed));
        yield return Same(new ListSettingValueResult { Applied = false, Reason = "Not the user's." });
        yield return Same(new ListSettingValue(true));

        yield return (new RefactorPrepareParams { Kind = RefactoringKinds.ExtractMethod, Uri = Module, Range = Range },
            new RefactorPrepareRequest { Kind = RefactoringKinds.ExtractMethod, Uri = Module, Range = Range });
        yield return Same(new RefactorPrepareResult
        {
            Choices =
            [
                new RefactorChoice { Id = "name", Kind = RefactorChoiceKind.Name, Label = "Name", Default = "NewMethod" },
                new RefactorChoice
                {
                    Id = "access", Kind = RefactorChoiceKind.Option, Label = "Access", Description = "Who can call it", Default = "Private",
                    Options = [new RefactorOption { Value = "Private", Label = "Private", Description = "This module" }],
                },
                new RefactorChoice
                {
                    Id = "parameters", Kind = RefactorChoiceKind.List, Label = "Parameters", CanReorder = true,
                    Items =
                    [
                        new RefactorItem
                        {
                            Id = "total", Label = "ByRef total As Long", Reason = "The selection assigns it",
                            Choices = [new RefactorChoice { Id = "byRef", Kind = RefactorChoiceKind.Flag, Label = "ByRef", Default = "true" }],
                        },
                    ],
                },
            ],
            Notices =
            [
                new RefactorNotice
                {
                    Code = "extractMethod.writeBack", Kind = RefactorNoticeKind.Change, Message = "m",
                    Location = new SourceLocation(Module, Range), Related = new SourceLocation(Module, Range),
                },
            ],
            Range = Range,
        });
        // the sites of an Inline Member, each a located item; a refused one is a refusal of its item.
        yield return Same(new RefactorPrepareResult
        {
            Choices =
            [
                new RefactorChoice
                {
                    Id = "sites", Kind = RefactorChoiceKind.List, Label = "Calls",
                    Items =
                    [
                        new RefactorItem
                        {
                            Id = "site0", Label = "Add 1", Reason = "The body is written before the statement", Location = new SourceLocation(Module, Range),
                            Choices = [new RefactorChoice { Id = "inline", Kind = RefactorChoiceKind.Flag, Label = "Inline", Default = "true" }],
                        },
                    ],
                },
                new RefactorChoice { Id = "remove", Kind = RefactorChoiceKind.Flag, Label = "Remove the member", Description = "m", Default = "false" },
            ],
            Notices =
            [
                new RefactorNotice
                {
                    Code = "inlineMember.lateBound", Kind = RefactorNoticeKind.Refusal, Message = "m", Location = new SourceLocation(Module, Range),
                    Choice = "sites", Item = "site0",
                },
            ],
            Range = Range,
        });
        static T Applied<T>() where T : RefactorApplyParams, new() => new T
        {
            Kind = RefactoringKinds.ExtractMethod, Uri = Module, Range = Range,
            Answers =
            [
                new RefactorAnswer { Id = "name", Value = "Total" },
                new RefactorAnswer { Id = "parameters", Items = [new RefactorItemAnswer { Id = "total", Answers = [new RefactorAnswer { Id = "byRef", Value = "false" }] }] },
            ],
            Accepted = ["extractMethod.writeBack"],
        };
        yield return (Applied<RefactorApplyParams>(), Applied<RefactorApplyRequest>());
        yield return Same(new RefactorWorkspaceEdit
        {
            Created = [new Uri("file:///c:/workspace/IShape.cls")],
            Documents = [new RefactorDocumentEdit { Uri = Module, Version = 3, Edits = [new RefactorTextEdit { Range = Range, NewText = "Total = Sum(total)" }] }],
        });
        static T Checked<T>() where T : RefactorIdentifierCheckParams, new() => new T
        {
            Kind = RefactoringKinds.ExtractMethod, Uri = Module, Range = Range,
            Answers = [new RefactorAnswer { Id = "parameters", Items = [new RefactorItemAnswer { Id = "total", Answers = [new RefactorAnswer { Id = "name", Value = "Sum" }] }] }],
        };
        yield return (Checked<RefactorIdentifierCheckParams>(), Checked<RefactorCheckIdentifierRequest>());
        yield return Same(new RefactorIdentifierCheckResult
        {
            Notices = [new RefactorNotice { Code = "extractMethod.shadows", Kind = RefactorNoticeKind.Note, Message = "m", Related = new SourceLocation(Module, Range), Choice = "name", Item = "total" }],
        });
        yield return Same(new Refactoring(true));
        yield return (new SemanticsDescribeParams { Uri = Module, Position = new SourcePosition(1, 2) }, new SemanticsDescribeRequest { Uri = Module, Position = new SourcePosition(1, 2) });
        yield return (new SemanticsOutlineParams { Uri = Module }, new SemanticsOutlineRequest { Uri = Module });
        var key = new KeyEditsParams { TextDocument = new KeyEditsDocument { Uri = Module }, Range = Range, Kind = KeyEditsKind.Wrapped, Deleted = "(" };
        yield return (key, new KeyEditsRequest(key));
        yield return Same(new FakesTable(
        [
            new FakeRow(
                "VBA.Interaction.MsgBox",
                [new FakeArgumentMatcher(0, FakeMatch.Like, new RunValue("String", "Save*")), new FakeArgumentMatcher(1, FakeMatch.Range, new RunValue("Long", "0"), new RunValue("Long", "4"))],
                new FakeInvocation(FakeInvocationKind.Nth, 2),
                new FakeAction(FakeActionKind.Return, new RunValue("Long", "6"), Assignments: [new FakeAssignment(3, new RunValue("Date", "2026-11-15T00:00:00"))])),
            new FakeRow("VBA.Interaction.Shell", [], FakeInvocation.Every, new FakeAction(FakeActionKind.Raise, ErrorNumber: 53, ErrorDescription: "File not found")),
        ]));
        yield return Same(new FakesTableDelta(true, [new FakeRow("VBA.DateTime.Now", [new FakeArgumentMatcher(0, FakeMatch.Any)], FakeInvocation.Every, new FakeAction(FakeActionKind.PassThrough))], ["VBA.Interaction.MsgBox"]));
        yield return Same(new FakeInvocationRecord("VBA.Interaction.MsgBox", 2, [new RunValue("String", "Save?"), new RunValue("Empty", null)], "Module1", "Main", 3, 4, true) { DocumentUri = Module });

        // the platform reads and writes the messages of a form designer, and says in its answer to initialize that it answers them, as JSON: WithJsonRequest.
        static (object, object) AsJson(object message) => (message, OmniSharpJson.ToToken(JsonSerializer.SerializeToElement(message, message.GetType(), RDCorePlatformJson.Options)));

        var form = new Uri("file:///c:/workspace/Form1.xaml");
        var tabs = new DesignerControlName { Name = "Tabs", Index = 2 };
        yield return AsJson(new DesignerServerCapability { Version = DesignerServerCapability.Edits });
        yield return AsJson(new DesignerShowParams
        {
            Uri = form, Text = "<Form/>", Scale = 1.5, Pages = [new DesignerPage { Control = tabs, Page = 1 }], IsDark = true, DesignerVersion = DesignerServerCapability.Layout,
        });
        yield return AsJson(new DesignerShowResult
        {
            Picture = new DesignerPicture { Width = 30, Height = 15, Scale = 1.5, Png = [1, 2, 3] },
            Controls =
            [
                new DesignerControl
                {
                    Control = tabs, ClassName = "MultiPage", Parent = new DesignerControlName { Name = "Box", Panel = 1 }, Page = 3, Label = "First", Client = new DesignerBounds { Left = 1, Top = 1, Width = 2, Height = 2 },
                    Bounds = new DesignerBounds { Left = 1, Top = 2, Width = 3, Height = 4.5 }, Inside = new DesignerPoint { Left = 5, Top = 6.5 }, Range = Range,
                    IsShown = true, IsContainer = true, CanMove = true, CanResize = true, Pages = ["A", "B"], SelectedPage = 1, StandIn = "why", TabIndex = 4, IsTabStop = true,
                    IsPanel = true, PlacesControls = true, Cells = [new DesignerBounds { Width = 5, Height = 6 }], Cell = 1, IsPlaced = true,
                    Handles = [DesignerSide.Left, DesignerSide.Bottom], Tabs = [new DesignerBounds { Width = 7, Height = 8 }],
                },
            ],
            Errors = [new DesignerError { Range = Range, Message = "wrong" }],
            Problem = "m",
            IsOutsideProject = true,
            Upgrade = new DesignerUpgrade
            {
                Notes = [new DesignerUpgradeNote { Uri = Module, Line = 7, Text = "check" }, new DesignerUpgradeNote { Text = "the whole form" }],
            },
        });
        yield return AsJson(new DesignerPropertiesParams { Uri = form, Text = "<Form/>", Controls = [tabs], DesignerVersion = DesignerServerCapability.Format, IsDark = true });
        var font = new DesignerFont { Name = "Arial", Size = 8.25, Weight = 700, IsBold = true, IsItalic = true, IsUnderline = true, IsStrikethrough = true };
        yield return AsJson(new DesignerPropertiesResult
        {
            Properties =
            [
                new DesignerProperty
                {
                    Name = "Align", Category = "Layout", Description = "Where.", Value = "1", Display = "Top", IsDefault = true, Editor = DesignerEditor.YesNo,
                    Choices = [new DesignerChoice { Value = "1", Label = "1 - Top", Color = "#FF0000" }], IsReadOnly = true,
                    Items = new DesignerItems
                    {
                        Columns = [new DesignerProperty { Name = "Caption" }], MaxLevel = 2, Note = "n",
                        Rows = [new DesignerItem { From = 0, Level = 1, Values = new Dictionary<string, string?> { ["Caption"] = "One", ["Tag"] = null } }],
                    },
                },
                new DesignerProperty { Name = "Font", Value = "Arial", IsDefault = true, IsInherited = true, Editor = DesignerEditor.Font, Font = font },
                new DesignerProperty { Name = "Anchor", Value = "Left, Top", Editor = DesignerEditor.Sides },
                new DesignerProperty
                {
                    Name = "Picture", Value = "assets/app.ico", Editor = DesignerEditor.Picture,
                    PictureFiles = new DesignerPictureFiles
                    {
                        ProjectFolder = new Uri("file:///c:/workspace/"), CopyFolder = new Uri("file:///c:/workspace/assets/"), Extensions = ["ico", "cur"],
                    },
                },
            ],
            Problem = "m",
        });
        yield return AsJson(new DesignerToolboxResult
        {
            Classes = [new DesignerClass { ClassName = "Label", Label = "A label", Group = "Common", Width = 80, Height = 20.5, Icon = "M0 0h16v16z" }],
            DesignerVersion = DesignerServerCapability.Format,
        });
        yield return AsJson(new DesignerEditParams
        {
            Uri = form, Text = "<Form/>",
            Action = new DesignerAction
            {
                Kind = DesignerActionKind.Set, Moves = [new DesignerMove { Control = tabs, Left = 1, Top = 2, Width = 3, Height = 4.5 }], ClassName = "Label",
                Container = tabs, Page = 1, Left = 1, Top = 2, Width = 3, Height = 4.5, Controls = [tabs], ToFront = true, Property = "Caption", Value = "x",
                Font = font, Slot = 2, Items = [new DesignerItem { Level = 1 }], Direction = DesignerSide.Right, Arrangement = DesignerArrangement.Widths, Elements = "<Label/>",
            },
        });
        yield return AsJson(new DesignerEditResult { Edits = [new RefactorTextEdit { Range = Range, NewText = "x" }], Select = [tabs], Problem = "m" });
        yield return AsJson(new DesignerHandlerParams { Uri = form, Text = "<Form/>", Control = tabs, Event = "Click" });
        yield return AsJson(new DesignerHandlerResult
        {
            Uri = Module, Version = 3, Position = new SourcePosition(3, 4), Problem = "m",
            Edit = new DesignerWorkspaceEdit
            {
                Changes = new Dictionary<string, IReadOnlyList<RefactorTextEdit>> { ["file:///c:/workspace/Module1.bas"] = [new RefactorTextEdit { Range = Range, NewText = "x" }] },
            },
        });
        yield return AsJson(new DesignerEditParams { Uri = form, Text = "<Form/>", Action = new DesignerAction { Kind = DesignerActionKind.Order, Controls = [tabs] } });
        yield return AsJson(new DesignerEditParams { Uri = form, Text = "<Form/>", Action = new DesignerAction { Kind = DesignerActionKind.Upgrade } });
        yield return AsJson(new DesignerEventsParams { Uri = form, Text = "<Form/>", Control = tabs });
        yield return AsJson(new DesignerEventsResult { Events = [new DesignerEvent { Name = "Click", Description = "d", IsDefault = true, IsHandled = true }], Problem = "m" });
        yield return AsJson(new DesignerRenameParams { Uri = form, Text = "<Form/>", Control = tabs, NewName = "Sheets" });
        var renamed = new Uri("file:///c:/workspace/Form2.xaml");
        yield return AsJson(new DesignerRenameResult
        {
            Edit = new DesignerRenameEdit
            {
                DocumentChanges =
                [
                    new DesignerDocumentChange
                    {
                        Kind = DesignerDocumentChange.RenameKind, OldUri = form, NewUri = renamed,
                        Options = new DesignerRenameFileOptions { Overwrite = false, IgnoreIfExists = true },
                    },
                    new DesignerDocumentChange
                    {
                        TextDocument = new DesignerDocumentVersion { Uri = renamed, Version = 3 },
                        Edits = [new RefactorTextEdit { Range = Range, NewText = "x" }],
                    },
                ],
            },
            Select = new DesignerControlName { Name = "Sheets", Index = 2 },
            Problem = "m",
        });
        yield return AsJson(new DesignerNewFormParams { Folder = new Uri("file:///c:/workspace/"), Name = "Form2" });
        yield return AsJson(new DesignerNewFormResult { Name = "Form2", Files = [new DesignerNewFile { Uri = renamed, Text = "<Form/>" }], Open = renamed, Problem = "m" });
        yield return AsJson(new DesignerFilesParams { Created = [renamed], Deleted = [form] });
        yield return AsJson(new DesignerFilesResult { Problem = "m" });
        yield return AsJson(new DesignerToolboxParams { DesignerVersion = DesignerServerCapability.Layout });
        yield return AsJson(new DesignerDropParams { Uri = form, Text = "<Form/>", Container = tabs, Page = 1, Controls = [tabs], ClassName = "Label", DesignerVersion = DesignerServerCapability.Layout, IsDark = true });
        var move = new DesignerMove { Control = tabs, Left = 1, Top = 2, Width = 3, Height = 4.5 };
        yield return AsJson(new DesignerDropResult
        {
            Slots = [new DesignerDropSlot { Slot = 1, Zone = new DesignerBounds { Width = 3, Height = 4 }, IsFree = true, Origin = new DesignerPoint { Left = 1, Top = 2 }, Place = [move], Moves = [move] }],
            Backdrop = new DesignerPicture { Width = 30, Height = 15, Scale = 1.5, Png = [1, 2, 3] }, Problem = "m",
        });
        yield return AsJson(new DesignerCopyParams { Uri = form, Text = "<Form/>", Controls = [tabs] });
        yield return AsJson(new DesignerCopyResult { Elements = "<Label/>", Problem = "m" });
    }

    /// <summary>
    /// The wire of each message above, in the same order, as a client that has only the Protocol package must write it: what a rename of a member, or a change of the
    /// order of an enumeration, would change, and the two serializers compared with each other would not see.
    /// </summary>
    private static readonly (string Type, string Json)[] Goldens =
    [
        ("SessionStatusParams", """{"waitMilliseconds":250}"""),
        ("SessionStatusResult", """{"isComposed":true,"projectName":"VBAProject","moduleCount":3,"referenceCount":2,"formsLoaded":1,"memory":{"reservedBytes":1,"availableBytes":2,"allocatedBytes":3,"freeBytes":4,"committedBytes":5,"largestFreeBlock":6}}"""),
        ("SessionExecuteParams", """{"source":"Debug.Print 1","moduleName":"Module1","entryPoint":"Main","debug":true,"sessionModule":true}"""),
        ("ExecuteResult", """{"outcome":7,"exitCode":4,"output":["1"],"durationMilliseconds":42,"streamedLines":7,"diagnostics":["RDC00001"],"errorNumber":13,"errorMessage":"Type mismatch","errorVerbose":"Form1 is still loaded","errorCode":"VBR00013","errorTitle":"Type mismatch","errorSource":"VBAProject","errorLine":3,"errorModule":"Module1","errorDocumentUri":"file:///c:/workspace/Module1.bas","errorCharacter":4,"errorLineNumber":100,"conditionError":"x","stackTrace":[{"procedure":"Main","line":1,"character":2,"returnLines":[5,6],"module":"Module1","documentUri":"file:///c:/workspace/Module1.bas"}],"errorDetails":null,"formsShown":true,"returnValue":{"typeName":"Long","value":"5"},"byRef":{"total":{"typeName":"Double","value":"7.5"}},"dialogs":[{"kind":1,"title":"Calc","prompt":"Name?","style":4,"answered":true,"result":6,"value":"Ada"}],"waitedOnUserMilliseconds":700,"refusedCalls":[{"call":"CreateObject","reason":"automation is off","module":"Module1","documentUri":"file:///c:/workspace/Module1.bas","line":3,"character":8}],"stoppedAtTimeLimit":true}"""),
        ("ExecuteResult", """{"outcome":3,"exitCode":0,"output":[],"durationMilliseconds":0,"streamedLines":0,"diagnostics":[],"errorNumber":6,"errorMessage":"","errorVerbose":null,"errorCode":"","errorTitle":"","errorSource":"","errorLine":-1,"errorModule":"","errorDocumentUri":null,"errorCharacter":-1,"errorLineNumber":0,"conditionError":"","stackTrace":[],"errorDetails":{"message":"Overflow","expression":{"kind":"Binary","semanticId":"Module1.Main.x","location":{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}}},"frames":[{"nodeId":"node-1","inputs":[{"typeName":"Long","value":"40000"},{"typeName":"Variant","value":null}],"coercion":{"source":{"typeName":"Long","value":"40000"},"destinationTypeName":"Integer"}}],"framesTruncated":true},"formsShown":false,"returnValue":null,"byRef":{},"dialogs":[],"waitedOnUserMilliseconds":0,"refusedCalls":[],"stoppedAtTimeLimit":false}"""),
        ("SessionDiscardParams", """{"moduleName":"Module1","endProgram":true}"""),
        ("DiscardResult", """{"discarded":2}"""),
        ("SessionPeekParams", """{"address":16}"""),
        ("PeekResult", """{"address":16,"isAllocated":true,"value":255}"""),
        ("SessionPokeParams", """{"address":16,"value":7}"""),
        ("PokeResult", """{"address":16,"isWritten":true,"error":null}"""),
        ("PokeResult", """{"address":16,"isWritten":false,"error":"the program is running"}"""),
        ("SessionMessageBoxParams", """{"prompt":"Hello","title":"Title","style":4,"output":["before"]}"""),
        ("MessageBoxResult", """{"handled":true,"result":6,"declined":false,"failure":null}"""),
        ("SessionInputBoxParams", """{"prompt":"Name?","title":"Title","default":"x","xPos":10,"yPos":20,"output":["before"]}"""),
        ("InputBoxResult", """{"handled":true,"cancelled":true,"value":"y","declined":false}"""),
        ("SessionDebugResumeParams", """{"step":1}"""),
        ("SessionDebugResumeParams", """{"step":null}"""),
        ("SessionDebugPauseParams", """{}"""),
        ("SessionDebugGotoParams", """{"line":4,"label":"Retry"}"""),
        ("SessionDebugEditStatusParams", """{}"""),
        ("SessionDebugTerminateParams", """{"wipe":true}"""),
        ("SessionDebugBreakpointsParams", """{"moduleName":"Module1","documentUri":"file:///c:/workspace/Module1.bas","breakpoints":[{"line":2,"isEnabled":false,"condition":"i \u003E 3"}]}"""),
        ("SessionDebugErrorBreakParams", """{"mode":1}"""),
        ("SessionDebugStackParams", """{}"""),
        ("SessionDebugVariablesParams", """{"frameId":1,"scope":1,"reference":9}"""),
        ("SessionDebugEvaluateParams", """{"frameId":1,"expression":"i + 1"}"""),
        ("SessionDebugExecuteParams", """{"frameId":1,"statement":"i = 2"}"""),
        ("SessionDebugStoppedParams", """{"stop":{"outcome":7,"exitCode":0,"output":["clicked"],"durationMilliseconds":0,"streamedLines":0,"diagnostics":[],"errorNumber":0,"errorMessage":"","errorVerbose":null,"errorCode":"","errorTitle":"","errorSource":"","errorLine":-1,"errorModule":"","errorDocumentUri":null,"errorCharacter":-1,"errorLineNumber":0,"conditionError":"","stackTrace":[{"procedure":"Command1_Click","line":4,"character":4,"returnLines":[],"module":"Form1","documentUri":null}],"errorDetails":null,"formsShown":false,"returnValue":null,"byRef":{},"dialogs":[],"waitedOnUserMilliseconds":0,"refusedCalls":[],"stoppedAtTimeLimit":false}}"""),
        ("DebugAck", """{"acted":true,"stopping":false}"""),
        ("DebugGotoResult", """{"moved":true,"reason":"moved","line":4,"character":0}"""),
        ("DebugGotoResult", """{"moved":false,"reason":null,"line":-1,"character":-1}"""),
        ("DebugEditStatusResult", """{"suspended":true,"edits":[{"name":"Module1.Main","kind":1,"reason":"signature","moduleUri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}},{"name":"Module1.Other","kind":0,"reason":"","moduleUri":null,"range":null}]}"""),
        ("DebugBreakpointsResult", """{"breakpoints":[{"line":2,"verified":true,"conditionError":null,"message":null},{"line":3,"verified":false,"conditionError":"Expected: expression","message":null}],"judged":true}"""),
        ("DebugStackResult", """{"frames":[{"id":1,"procedure":"Main","module":"Module1","line":2,"character":3,"handler":"ErrHandler","returnLines":[4],"beginsAnEvent":true,"documentUri":"file:///c:/workspace/Module1.bas"},{"id":2,"procedure":"Other","module":"Module1","line":5,"character":6,"handler":null,"returnLines":[],"beginsAnEvent":false,"documentUri":null}]}"""),
        ("DebugVariablesResult", """{"variables":[{"name":"i","value":"1","type":"Integer","reference":0},{"name":"o","value":"Object","type":"Class1","reference":3}],"notListed":2}"""),
        ("DebugEvaluateResult", """{"success":true,"value":"2","type":"Integer","reference":1,"error":"none","output":["x"],"endedTheProgram":true}"""),
        ("PlatformInitializeParams", """{"expectedComponent":1,"expected":{"parsing":{"parseFullDocument":{"isSupported":true},"parseTokens":{"isSupported":false}},"environmentHost":{"defineSymbols":{"isSupported":true},"sessionStatus":{"isSupported":false},"sessionExecute":{"isSupported":false},"sessionDiscard":{"isSupported":false},"projectReload":{"isSupported":false},"projectAnalysis":{"isSupported":true},"programDebugging":{"isSupported":false},"semanticAnalysis":{"isSupported":false},"sessionMemoryAccess":{"isSupported":false}},"languageServer":{"sessionStatus":{"isSupported":false},"sessionExecute":{"isSupported":true},"programDebugging":{"isSupported":false},"sessionDiscard":{"isSupported":false},"sessionAnalyze":{"isSupported":false},"sessionCompletion":{"isSupported":false},"sessionSignatureHelp":{"isSupported":false},"sessionSemanticTokens":{"isSupported":false},"sessionMemoryAccess":{"isSupported":false},"sessionInteraction":{"isSupported":true},"sessionStops":{"isSupported":true},"unattended":{"isSupported":true},"rubberduckIndenterSettings":{"isSupported":false},"listSettingValue":{"isSupported":false},"refactoring":{"isSupported":false},"assistantTools":{"isSupported":false},"assistantRuns":{"isSupported":false}}}}"""),
        ("PlatformInitializeParams", """{"expectedComponent":1,"expected":{"languageServer":{"sessionStatus":{"isSupported":false},"sessionExecute":{"isSupported":false},"programDebugging":{"isSupported":false},"sessionDiscard":{"isSupported":false},"sessionAnalyze":{"isSupported":false},"sessionCompletion":{"isSupported":false},"sessionSignatureHelp":{"isSupported":false},"sessionSemanticTokens":{"isSupported":false},"sessionMemoryAccess":{"isSupported":false},"sessionInteraction":{"isSupported":false},"sessionStops":{"isSupported":false},"unattended":{"isSupported":false},"rubberduckIndenterSettings":{"isSupported":false},"listSettingValue":{"isSupported":false},"refactoring":{"isSupported":false},"assistantTools":{"isSupported":false},"assistantRuns":{"isSupported":false}}}}"""),
        ("PlatformInitializeResult", """{"component":1,"provided":["SessionExecute","SessionStatus"]}"""),
        ("DiagnoseDocument", """{"isSupported":true}"""),
        ("DiagnoseProject", """{"isSupported":true}"""),
        ("DiagnoseProjectModules", """{"isSupported":true}"""),
        ("CliCommand", """{"isSupported":true}"""),
        ("Unattended", """{"isSupported":true}"""),
        ("SourceLocation", """{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}}"""),
        ("RubberduckIndenterSettingsParams", """{}"""),
        ("RubberduckIndenterSettingsResult", """{"source":"SmartIndenterRegistry","values":{"IndentProc":"Y","AlignDimCol":15},"tabWidth":4}"""),
        ("RubberduckIndenterSettingsApplyParams", """{"source":"RubberduckConfig","settings":{"Formatting.IndentSpaces":"2"}}"""),
        ("RubberduckIndenterSettingsApplyResult", """{"applied":1,"refused":["Formatting.Nope"]}"""),
        ("ListSettingValueParams", """{"key":"Analysis.DisabledDiagnostics","value":"RDC01001","scope":1,"remove":true,"document":"file:///c:/workspace/Module1.bas"}"""),
        ("ListSettingValueResult", """{"applied":false,"reason":"Not the user's."}"""),
        ("ListSettingValue", """{"isSupported":true}"""),
        ("RefactorPrepareParams", """{"kind":"refactor.extract.method","uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}}"""),
        ("RefactorPrepareResult", """{"choices":[{"id":"name","kind":0,"label":"Name","description":null,"default":"NewMethod","options":[],"items":[],"canReorder":false},{"id":"access","kind":1,"label":"Access","description":"Who can call it","default":"Private","options":[{"value":"Private","label":"Private","description":"This module"}],"items":[],"canReorder":false},{"id":"parameters","kind":3,"label":"Parameters","description":null,"default":null,"options":[],"items":[{"id":"total","label":"ByRef total As Long","reason":"The selection assigns it","location":null,"choices":[{"id":"byRef","kind":2,"label":"ByRef","description":null,"default":"true","options":[],"items":[],"canReorder":false}]}],"canReorder":true}],"notices":[{"code":"extractMethod.writeBack","kind":1,"message":"m","location":{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}},"related":{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}},"choice":null,"item":null}],"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}}"""),
        ("RefactorPrepareResult", """{"choices":[{"id":"sites","kind":3,"label":"Calls","description":null,"default":null,"options":[],"items":[{"id":"site0","label":"Add 1","reason":"The body is written before the statement","location":{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}},"choices":[{"id":"inline","kind":2,"label":"Inline","description":null,"default":"true","options":[],"items":[],"canReorder":false}]}],"canReorder":false},{"id":"remove","kind":2,"label":"Remove the member","description":"m","default":"false","options":[],"items":[],"canReorder":false}],"notices":[{"code":"inlineMember.lateBound","kind":0,"message":"m","location":{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}},"related":null,"choice":"sites","item":"site0"}],"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}}"""),
        ("RefactorApplyParams", """{"kind":"refactor.extract.method","uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"answers":[{"id":"name","value":"Total","items":[]},{"id":"parameters","value":null,"items":[{"id":"total","answers":[{"id":"byRef","value":"false","items":[]}]}]}],"accepted":["extractMethod.writeBack"]}"""),
        ("RefactorWorkspaceEdit", """{"created":["file:///c:/workspace/IShape.cls"],"documents":[{"uri":"file:///c:/workspace/Module1.bas","version":3,"edits":[{"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"newText":"Total = Sum(total)"}]}]}"""),
        ("RefactorIdentifierCheckParams", """{"kind":"refactor.extract.method","uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"answers":[{"id":"parameters","value":null,"items":[{"id":"total","answers":[{"id":"name","value":"Sum","items":[]}]}]}]}"""),
        ("RefactorIdentifierCheckResult", """{"notices":[{"code":"extractMethod.shadows","kind":2,"message":"m","location":null,"related":{"uri":"file:///c:/workspace/Module1.bas","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false}},"choice":"name","item":"total"}]}"""),
        ("Refactoring", """{"isSupported":true}"""),
        ("SemanticsDescribeParams", """{"uri":"file:///c:/workspace/Module1.bas","position":{"line":1,"character":2}}"""),
        ("SemanticsOutlineParams", """{"uri":"file:///c:/workspace/Module1.bas"}"""),
        ("KeyEditsParams", """{"textDocument":{"uri":"file:///c:/workspace/Module1.bas"},"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"kind":"wrapped","deleted":"("}"""),
        ("FakesTable", """{"rows":[{"target":"VBA.Interaction.MsgBox","arguments":[{"index":0,"match":2,"value":{"typeName":"String","value":"Save*"},"upper":null},{"index":1,"match":3,"value":{"typeName":"Long","value":"0"},"upper":{"typeName":"Long","value":"4"}}],"when":{"kind":1,"n":2},"action":{"kind":0,"value":{"typeName":"Long","value":"6"},"errorNumber":0,"errorDescription":null,"assignments":[{"index":3,"value":{"typeName":"Date","value":"2026-11-15T00:00:00"}}]}},{"target":"VBA.Interaction.Shell","arguments":[],"when":{"kind":0,"n":0},"action":{"kind":1,"value":null,"errorNumber":53,"errorDescription":"File not found","assignments":[]}}]}"""),
        ("FakesTableDelta", """{"reset":true,"add":[{"target":"VBA.DateTime.Now","arguments":[{"index":0,"match":0,"value":null,"upper":null}],"when":{"kind":0,"n":0},"action":{"kind":2,"value":null,"errorNumber":0,"errorDescription":null,"assignments":[]}}],"remove":["VBA.Interaction.MsgBox"]}"""),
        ("FakeInvocationRecord", """{"target":"VBA.Interaction.MsgBox","ordinal":2,"arguments":[{"typeName":"String","value":"Save?"},{"typeName":"Empty","value":null}],"module":"Module1","procedure":"Main","line":3,"character":4,"answered":true,"documentUri":"file:///c:/workspace/Module1.bas"}"""),
        ("DesignerServerCapability", """{"version":2}"""),
        ("DesignerShowParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","scale":1.5,"pages":[{"control":{"name":"Tabs","index":2,"panel":null},"page":1}],"isDark":true,"designerVersion":5}"""),
        ("DesignerShowResult", """{"picture":{"width":30,"height":15,"scale":1.5,"png":"AQID"},"controls":[{"control":{"name":"Tabs","index":2,"panel":null},"className":"MultiPage","label":"First","parent":{"name":"Box","index":null,"panel":1},"page":3,"bounds":{"left":1,"top":2,"width":3,"height":4.5},"inside":{"left":5,"top":6.5},"client":{"left":1,"top":1,"width":2,"height":2},"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"isShown":true,"isContainer":true,"isPanel":true,"placesControls":true,"cells":[{"left":0,"top":0,"width":5,"height":6}],"cell":1,"canMove":true,"isPlaced":true,"canResize":true,"handles":["left","bottom"],"pages":["A","B"],"tabs":[{"left":0,"top":0,"width":7,"height":8}],"selectedPage":1,"standIn":"why","tabIndex":4,"isTabStop":true}],"errors":[{"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"message":"wrong"}],"problem":"m","upgrade":{"notes":[{"uri":"file:///c:/workspace/Module1.bas","line":7,"text":"check"},{"uri":null,"line":null,"text":"the whole form"}]},"isOutsideProject":true}"""),
        ("DesignerPropertiesParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","controls":[{"name":"Tabs","index":2,"panel":null}],"designerVersion":4,"isDark":true}"""),
        ("DesignerPropertiesResult", """{"properties":[{"name":"Align","category":"Layout","description":"Where.","value":"1","display":"Top","isDefault":true,"isInherited":false,"editor":"yesNo","choices":[{"value":"1","label":"1 - Top","color":"#FF0000"}],"isReadOnly":true,"font":null,"pictureFiles":null,"items":{"columns":[{"name":"Caption","category":"","description":"","value":null,"display":null,"isDefault":false,"isInherited":false,"editor":"none","choices":[],"isReadOnly":false,"font":null,"pictureFiles":null,"items":null}],"rows":[{"from":0,"level":1,"values":{"Caption":"One","Tag":null}}],"maxLevel":2,"note":"n"}},{"name":"Font","category":"","description":"","value":"Arial","display":null,"isDefault":true,"isInherited":true,"editor":"font","choices":[],"isReadOnly":false,"font":{"name":"Arial","size":8.25,"weight":700,"isBold":true,"isItalic":true,"isUnderline":true,"isStrikethrough":true},"pictureFiles":null,"items":null},{"name":"Anchor","category":"","description":"","value":"Left, Top","display":null,"isDefault":false,"isInherited":false,"editor":"sides","choices":[],"isReadOnly":false,"font":null,"pictureFiles":null,"items":null},{"name":"Picture","category":"","description":"","value":"assets/app.ico","display":null,"isDefault":false,"isInherited":false,"editor":"picture","choices":[],"isReadOnly":false,"font":null,"pictureFiles":{"projectFolder":"file:///c:/workspace/","copyFolder":"file:///c:/workspace/assets/","extensions":["ico","cur"]},"items":null}],"problem":"m"}"""),
        ("DesignerToolboxResult", """{"classes":[{"className":"Label","label":"A label","group":"Common","width":80,"height":20.5,"icon":"M0 0h16v16z"}],"designerVersion":4}"""),
        ("DesignerEditParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","action":{"kind":"set","moves":[{"control":{"name":"Tabs","index":2,"panel":null},"left":1,"top":2,"width":3,"height":4.5}],"className":"Label","container":{"name":"Tabs","index":2,"panel":null},"page":1,"slot":2,"left":1,"top":2,"width":3,"height":4.5,"controls":[{"name":"Tabs","index":2,"panel":null}],"toFront":true,"property":"Caption","value":"x","font":{"name":"Arial","size":8.25,"weight":700,"isBold":true,"isItalic":true,"isUnderline":true,"isStrikethrough":true},"items":[{"from":null,"level":1,"values":{}}],"direction":"right","arrangement":"widths","elements":"\u003CLabel/\u003E"}}"""),
        ("DesignerEditResult", """{"edits":[{"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"newText":"x"}],"select":[{"name":"Tabs","index":2,"panel":null}],"problem":"m"}"""),
        ("DesignerHandlerParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","control":{"name":"Tabs","index":2,"panel":null},"event":"Click"}"""),
        ("DesignerHandlerResult", """{"uri":"file:///c:/workspace/Module1.bas","version":3,"position":{"line":3,"character":4},"edit":{"changes":{"file:///c:/workspace/Module1.bas":[{"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"newText":"x"}]}},"problem":"m"}"""),
        ("DesignerEditParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","action":{"kind":"order","moves":[],"className":null,"container":null,"page":null,"slot":null,"left":0,"top":0,"width":null,"height":null,"controls":[{"name":"Tabs","index":2,"panel":null}],"toFront":false,"property":null,"value":null,"font":null,"items":null,"direction":"unknown","arrangement":"unknown","elements":null}}"""),
        ("DesignerEditParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","action":{"kind":"upgrade","moves":[],"className":null,"container":null,"page":null,"slot":null,"left":0,"top":0,"width":null,"height":null,"controls":[],"toFront":false,"property":null,"value":null,"font":null,"items":null,"direction":"unknown","arrangement":"unknown","elements":null}}"""),
        ("DesignerEventsParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","control":{"name":"Tabs","index":2,"panel":null}}"""),
        ("DesignerEventsResult", """{"events":[{"name":"Click","description":"d","isDefault":true,"isHandled":true}],"problem":"m"}"""),
        ("DesignerRenameParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","control":{"name":"Tabs","index":2,"panel":null},"newName":"Sheets"}"""),
        ("DesignerRenameResult", """{"edit":{"documentChanges":[{"kind":"rename","edits":[],"oldUri":"file:///c:/workspace/Form1.xaml","newUri":"file:///c:/workspace/Form2.xaml","options":{"overwrite":false,"ignoreIfExists":true}},{"textDocument":{"uri":"file:///c:/workspace/Form2.xaml","version":3},"edits":[{"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4},"isEmpty":false},"newText":"x"}]}]},"select":{"name":"Sheets","index":2,"panel":null},"problem":"m"}"""),
        ("DesignerNewFormParams", """{"folder":"file:///c:/workspace/","name":"Form2"}"""),
        ("DesignerNewFormResult", """{"name":"Form2","files":[{"uri":"file:///c:/workspace/Form2.xaml","text":"<Form/>"}],"open":"file:///c:/workspace/Form2.xaml","problem":"m"}"""),
        ("DesignerFilesParams", """{"created":["file:///c:/workspace/Form2.xaml"],"deleted":["file:///c:/workspace/Form1.xaml"]}"""),
        ("DesignerFilesResult", """{"problem":"m"}"""),
        ("DesignerToolboxParams", """{"designerVersion":5}"""),
        ("DesignerDropParams", """{"container":{"name":"Tabs","index":2,"panel":null},"page":1,"controls":[{"name":"Tabs","index":2,"panel":null}],"className":"Label","uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","scale":1,"pages":[],"isDark":true,"designerVersion":5}"""),
        ("DesignerDropResult", """{"slots":[{"slot":1,"zone":{"left":0,"top":0,"width":3,"height":4},"isFree":true,"origin":{"left":1,"top":2},"place":[{"control":{"name":"Tabs","index":2,"panel":null},"left":1,"top":2,"width":3,"height":4.5}],"moves":[{"control":{"name":"Tabs","index":2,"panel":null},"left":1,"top":2,"width":3,"height":4.5}]}],"backdrop":{"width":30,"height":15,"scale":1.5,"png":"AQID"},"problem":"m"}"""),
        ("DesignerCopyParams", """{"uri":"file:///c:/workspace/Form1.xaml","text":"\u003CForm/\u003E","controls":[{"name":"Tabs","index":2,"panel":null}]}"""),
        ("DesignerCopyResult", """{"elements":"\u003CLabel/\u003E","problem":"m"}"""),
    ];

    private static IEnumerable<OmniSharpSerializer> PlatformSerializers() => [new LspSerializer(), new PullDiagnosticsLspSerializer()];

    [TestMethod]
    public void EveryMessage_IsWrittenAsItsGoldenJsonSays()
    {
        var messages = Messages().ToArray();
        Assert.HasCount(messages.Length, Goldens, "a golden for every message above");

        foreach (var ((message, _), (type, golden)) in messages.Zip(Goldens))
        {
            Assert.AreEqual(type, message.GetType().Name, "the goldens are in the order of the messages");
            AssertSameJson(golden, JsonSerializer.Serialize(message, message.GetType(), RDCorePlatformJson.Options), type);
        }
    }

    private static JsonNode? Parse(string json) => JsonNode.Parse(json);

    private static void AssertSameJson(string expected, string actual, string what)
        => Assert.IsTrue(JsonNode.DeepEquals(Parse(expected), Parse(actual)), $"{what}\nexpected: {expected}\nactual:   {actual}");

    [TestMethod]
    public void EveryMessage_IsWrittenTheSame_ByTheProtocolOptionsAndByThePlatform()
    {
        foreach (var serializer in PlatformSerializers())
        {
            foreach (var (message, onTheWire) in Messages())
            {
                var protocol = JsonSerializer.Serialize(message, message.GetType(), RDCorePlatformJson.Options);
                var platform = serializer.SerializeObject(onTheWire);

                AssertSameJson(platform, protocol, $"{message.GetType().Name}, {serializer.GetType().Name}");
            }
        }
    }

    [TestMethod]
    public void WhatThePlatformWrites_TheProtocolOptionsRead_AsTheSameMessage()
    {
        foreach (var serializer in PlatformSerializers())
        {
            foreach (var (message, onTheWire) in Messages())
            {
                var platform = serializer.SerializeObject(onTheWire);
                var read = JsonSerializer.Deserialize(platform, message.GetType(), RDCorePlatformJson.Options);

                AssertSameJson(platform, JsonSerializer.Serialize(read, message.GetType(), RDCorePlatformJson.Options), $"{message.GetType().Name}, {serializer.GetType().Name}");
            }
        }
    }

    [TestMethod]
    public void WhatTheProtocolOptionsWrite_ThePlatformReads_AsTheSameMessage()
    {
        foreach (var serializer in PlatformSerializers())
        {
            foreach (var (message, onTheWire) in Messages())
            {
                var protocol = JsonSerializer.Serialize(message, message.GetType(), RDCorePlatformJson.Options);
                var read = serializer.DeserializeObject(protocol, onTheWire.GetType());

                AssertSameJson(protocol, serializer.SerializeObject(read), $"{message.GetType().Name}, {serializer.GetType().Name}");
            }
        }
    }

    /// <summary>
    /// The name on the wire of each method a client sends or answers, and of each key a client reads, as a client that has only the Protocol package must
    /// send, answer or read it: what a change of a value of <see cref="RDCorePlatformProtocol"/> would change, and a client and a language server built from
    /// the same source would not see.
    /// </summary>
    private static readonly (string Constant, string Method)[] MethodGoldens =
    [
        ("PlatformInitialize", "rdcore/platform/initialize"),
        ("SessionStatus", "rdcore/session/status"),
        ("SessionExecute", "rdcore/session/execute"),
        ("SessionDiscard", "rdcore/session/discard"),
        ("SessionMessageBox", "rdcore/session/interaction/msgBox"),
        ("SessionInputBox", "rdcore/session/interaction/inputBox"),
        ("SessionDebugResume", "rdcore/session/debug/resume"),
        ("SessionDebugPause", "rdcore/session/debug/pause"),
        ("SessionDebugGoto", "rdcore/session/debug/goto"),
        ("SessionDebugEditStatus", "rdcore/session/debug/editStatus"),
        ("SessionDebugTerminate", "rdcore/session/debug/terminate"),
        ("SessionDebugBreakpoints", "rdcore/session/debug/breakpoints"),
        ("SessionDebugErrorBreak", "rdcore/session/debug/errorBreak"),
        ("SessionDebugStack", "rdcore/session/debug/stack"),
        ("SessionDebugVariables", "rdcore/session/debug/variables"),
        ("SessionDebugEvaluate", "rdcore/session/debug/evaluate"),
        ("SessionDebugExecute", "rdcore/session/debug/execute"),
        ("SessionDebugStopped", "rdcore/session/debug/stopped"),
        ("SessionAnalyze", "rdcore/session/analyze"),
        ("SessionCompletion", "rdcore/session/completion"),
        ("RubberduckIndenterSettings", "rdcore/formatting/indenterSettings"),
        ("RubberduckIndenterSettingsApply", "rdcore/formatting/indenterSettings/apply"),
        ("ListSettingValue", "rdcore/settings/listValue"),
        ("SessionSignatureHelp", "rdcore/session/signatureHelp"),
        ("SessionSemanticTokens", "rdcore/session/semanticTokens"),
        ("SessionCommands", "rdcore/session/commands"),
        ("SessionPeek", "rdcore/session/memory/peek"),
        ("SessionPoke", "rdcore/session/memory/poke"),
        ("RefactorPrepare", "rdcore/refactor/prepare"),
        ("RefactorApply", "rdcore/refactor/apply"),
        ("RefactorCheckIdentifier", "rdcore/refactor/checkIdentifier"),
        ("ToolsList", "rdcore/tools/list"),
        ("ToolsCall", "rdcore/tools/call"),
        ("ToolsInProcessLibraries", "rdcore/tools/inProcessLibraries"),
        ("ChatToolsCapability", "hexide.chatTools"),
        ("RunsCodeAnnotation", "hexide.runsCode"),
        ("SemanticsDescribe", "rdcore/semantics/describe"),
        ("SemanticsOutline", "rdcore/semantics/outline"),
        ("KeyEdits", "rdcore/textDocument/keyEdits"),
        ("DesignerCapability", "designer"),
        ("DesignerShow", "rdcore/designer/show"),
        ("DesignerProperties", "rdcore/designer/properties"),
        ("DesignerToolbox", "rdcore/designer/toolbox"),
        ("DesignerEdit", "rdcore/designer/edit"),
        ("DesignerHandler", "rdcore/designer/handler"),
        ("DesignerEvents", "rdcore/designer/events"),
        ("DesignerRename", "rdcore/designer/rename"),
        ("DesignerNewForm", "rdcore/designer/newForm"),
        ("DesignerFiles", "rdcore/designer/files"),
        ("DesignerDrop", "rdcore/designer/drop"),
        ("DesignerCopy", "rdcore/designer/copy"),
    ];

    [TestMethod]
    public void EveryMethodOfTheClient_IsNamedAsItsGoldenSays()
    {
        var methods = typeof(RDCorePlatformProtocol).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (field.Name, (string)field.GetRawConstantValue()!))
            .ToArray();

        CollectionAssert.AreEqual(MethodGoldens, methods, "\n" + string.Join("\n", methods));
    }

    [TestMethod]
    public void EveryTypeOfTheProtocol_IsInAMessageAbove()
    {
        var reached = new HashSet<Type>();
        foreach (var (message, _) in Messages())
        {
            Reach(message, reached);
        }

        // the client logic sends and answers messages, and is none; the pre-launch preparations (the language server's, the debug adapter's) are local to the
        // client; the manifests are files of the platform root, a version is a value they hold, and the shared platform root is a set of folders.
        Type[] notMessages =
        [
            typeof(RDCorePlatformClient),
            typeof(RDCoreLanguageServerLaunch), typeof(RDCoreLanguageServerLaunchOptions),
            typeof(RDCoreDebugAdapterLaunch), typeof(RDCoreDebugAdapterLaunchOptions),
            typeof(PlatformManifest), typeof(PlatformVersion),
            typeof(PlatformReleaseManifest), typeof(PlatformReleasePackage), typeof(PlatformReleaseRuntime),
            typeof(SharedPlatformRoot), typeof(DeployedPlatform),
            // an extension package is a zip file and its manifest a file in it; the class a designer's Begin line names is read from a module's header.
            typeof(ExtensionPackageManifest), typeof(ExtensionTarget), typeof(CarriedExtensions), typeof(PlatformVersionJsonConverter),
            typeof(RDCore.SDK.Workspace.Forms.FormControlClass),
            // a program's invocation result is what an in-process host gets back from a program machine: no message carries it.
            typeof(ProgramInvocationResult),
            // a build's result is what rdc build --json writes to its standard output: no message carries it.
            typeof(BuildResult), typeof(BuildError),
            // the arguments of the refactoring commands travel as the JSON of an LSP Command's arguments: RefactoringCommandArgumentsTests has them all.
            typeof(CommandLocation), typeof(RenameCommandArguments), typeof(ShowReferencesCommandArguments), typeof(GoToLocationCommandArguments),
        ];
        // the project file model is a workspace's .rdproj, which a client reads from disk: it is no message either.
        var projectFileModel = typeof(ProjectFile).Namespace;
        // the rdcore/tools/* messages hold JSON, and the tools' arguments and results travel inside it: AssistantToolsWireTests has them all.
        var assistantTools = typeof(RDCore.SDK.Assistant.ToolDescriptor).Namespace;

        var unreached = typeof(RDCorePlatformJson).Assembly.GetExportedTypes()
            .Where(type => !type.IsAbstract && !type.IsEnum && !type.IsInterface && !typeof(Exception).IsAssignableFrom(type) && !notMessages.Contains(type) && !reached.Contains(type))
            .Where(type => type.Namespace != projectFileModel && type.Namespace != assistantTools)
            .Select(type => type.FullName)
            .ToList();

        Assert.IsEmpty(unreached, "Protocol types no message above has: " + string.Join(", ", unreached));
    }

    // every type a message is made of, through its public properties and the items of its collections.
    private static void Reach(object? value, HashSet<Type> reached)
    {
        if (value is null or string or Uri or JsonElement || value.GetType().IsPrimitive || value.GetType().IsEnum)
        {
            return;
        }

        if (value is IEnumerable items)
        {
            foreach (var item in items)
            {
                Reach(item, reached);
            }

            return;
        }

        reached.Add(value.GetType());
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0))
        {
            Reach(property.GetValue(value), reached);
        }
    }
}
