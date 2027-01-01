using NSubstitute;
using OmniSharp.Extensions.LanguageServer.Client;
using RDCore.SDK.Extensibility;
using RDCore.SDK.Extensibility.Diagnostics;
using RDCore.SDK.Model;
using RDCore.SDK.Model.AST.Abstract;
using RDCore.SDK.Model.AST.Expressions;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Platform;
using RDCore.SDK.Platform.Components;
using RDCore.SDK.Platform.Protocol;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Workspace;
using System.IO.Pipelines;
using OmniSharpLanguageServer = OmniSharp.Extensions.LanguageServer.Server.LanguageServer;

namespace RDCore.Tests.Extensibility;

/// <summary>
/// What an extension sends the language server (<see cref="IPlatformRequests"/>): its run sessions (<see cref="RunProcedures.OpenAsync"/>), each request naming
/// the session the language server opened, closed once and never with a cancelled run; the reports of one library
/// (<see cref="HostRunSessionExecuteResult.ReportsOf"/>); and the workspace's modules (<see cref="WorkspaceModules.ReadAsync{T}"/>), read on a
/// large-stack thread. Over the wire, a request reaches the language server and its answer comes back (the extension's connection to the language server).
/// </summary>
[TestClass]
public sealed class PlatformRequestsTests
{
    // a cap on a hang, not a budget: each wait is on the answer itself, which a loaded machine gives as late as it does.
    private static readonly TimeSpan SafetyCap = TimeSpan.FromMinutes(5);

    private static readonly Uri Project = new("file:///ws/Project.rdproj");

    private readonly IPlatformRequests _requests = Substitute.For<IPlatformRequests>();

    public PlatformRequestsTests()
    {
        _requests.SendRequestAsync<RunOpenParams, HostRunSessionOpenResult>(Arg.Any<RunOpenParams>(), Arg.Any<CancellationToken>())
            .Returns(new HostRunSessionOpenResult { SessionId = "7" });
        _requests.SendRequestAsync<RunExecuteParams, HostRunSessionExecuteResult>(Arg.Any<RunExecuteParams>(), Arg.Any<CancellationToken>())
            .Returns(new HostRunSessionExecuteResult { Outcome = ExecutionOutcome.Completed });
        _requests.SendRequestAsync<RunCloseParams, HostRunSessionCloseResult>(Arg.Any<RunCloseParams>(), Arg.Any<CancellationToken>())
            .Returns(new HostRunSessionCloseResult { Closed = true });
    }

    [TestMethod]
    public async Task ASession_IsOpenedOnItsProject_AndEachRunNamesIt()
    {
        var arguments = new[] { new RunValue("Long", "42") };

        await using var session = await RunProcedures.OpenAsync(_requests, Project, CancellationToken.None);
        var ran = await session.ExecuteAsync("Tests", "Test1", arguments, CancellationToken.None);

        Assert.AreEqual("7", session.Id);
        Assert.AreEqual(ExecutionOutcome.Completed, ran.Outcome);
        await _requests.Received(1).SendRequestAsync<RunOpenParams, HostRunSessionOpenResult>(
            Arg.Is<RunOpenParams>(open => open.ProjectUri == Project), Arg.Any<CancellationToken>());
        await _requests.Received(1).SendRequestAsync<RunExecuteParams, HostRunSessionExecuteResult>(
            Arg.Is<RunExecuteParams>(run => run.SessionId == "7" && run.ModuleName == "Tests" && run.EntryPoint == "Test1" && run.Arguments == arguments
                && run.Fakes == null),
            Arg.Any<CancellationToken>());
    }

    // the tree is polymorphic, a member access included: the answer to a request is the expressions as they were given.
    [TestMethod]
    public async Task ConstantExpressions_AreAskedOfTheirModuleInTheSession_AndAnsweredInOrder()
    {
        var at = new SourceLocation(new Uri("file:///ws/Tests.bas"), new SourceRange(1, 2, 1, 11));
        SyntaxNodeId Id(params int[] lineage) => new("file:///ws/Tests.bas", [.. lineage]);
        ExpressionNode[] expressions =
        [
            new MemberAccessExpressionNode(Id(1), at, new SimpleNameExpressionNode(Id(1, 0), at, "Color"), new SimpleNameExpressionNode(Id(1, 1), at, "Red")),
            new VBBinaryOperatorExpressionNode(Tokens.MultiplicationOp, Id(2), at,
                [new LiteralExpressionNode(Id(2, 0), at, new VBIntegerValue(2)), new LiteralExpressionNode(Id(2, 1), at, new VBIntegerValue(3))]),
        ];
        var answers = new[] { new RunConstantValue { Value = new RunValue("Long", "1") }, new RunConstantValue { ErrorNumber = 6 } };
        RunConstantValuesParams? asked = null;
        _requests.SendRequestAsync<RunConstantValuesParams, HostRunSessionConstantValuesResult>(
                Arg.Do<RunConstantValuesParams>(request => asked = request), Arg.Any<CancellationToken>())
            .Returns(new HostRunSessionConstantValuesResult { Values = answers });

        await using var session = await RunProcedures.OpenAsync(_requests, Project, CancellationToken.None);
        var values = await session.ConstantValuesAsync("Tests", expressions, "Long", CancellationToken.None);

        CollectionAssert.AreEqual(answers, values.ToArray());
        Assert.AreEqual(("7", "Tests", "Long"), (asked!.SessionId, asked.ModuleName, asked.DeclaredType));
        Assert.AreEqual(PlatformJson.Serialize<IReadOnlyList<ExpressionNode>>(expressions),
            PlatformJson.Serialize(asked.Expressions.Unwrap<IReadOnlyList<ExpressionNode>>()));
        Assert.AreEqual("Red", ((MemberAccessExpressionNode)asked.Expressions.Unwrap<IReadOnlyList<ExpressionNode>>()[0]).Member.IdentifierName);
    }

    [TestMethod]
    public async Task ASession_IsClosedOnce_WithATokenThatIsNotCancelled_HoweverOftenItIsDisposed()
    {
        using var cancelled = new CancellationTokenSource();
        var session = await RunProcedures.OpenAsync(_requests, Project, CancellationToken.None);
        await cancelled.CancelAsync();

        await session.DisposeAsync();
        await session.DisposeAsync();

        await _requests.Received(1).SendRequestAsync<RunCloseParams, HostRunSessionCloseResult>(
            Arg.Is<RunCloseParams>(close => close.SessionId == "7"), Arg.Is<CancellationToken>(token => !token.CanBeCanceled));
    }

    [TestMethod]
    public void TheReportsOfALibrary_AreItsOwn_InTheOrderOfTheCalls_WhateverTheCaseOfItsName()
    {
        var result = new HostRunSessionExecuteResult
        {
            Reports =
            [
                new RunReport { Library = "RDTest", Kind = "Passed", Line = 1 },
                new RunReport { Library = "Other", Kind = "Passed", Line = 2 },
                new RunReport { Library = "rdtest", Kind = "Failed", Line = 3 },
            ],
        };

        CollectionAssert.AreEqual(new[] { 1, 3 }, result.ReportsOf("RDTEST").Select(report => report.Line).ToArray());
        Assert.IsEmpty(result.ReportsOf("Missing"));
    }

    [TestMethod]
    [TestCategory("Slow")]
    public async Task TheWorkspacesModules_AreReadFromTheAnswer_OnALargeStackThread()
    {
        var payload = new WorkspaceModulesPayload([new DiagnoseProjectModulesPayload(Project, new RDCoreProject { Name = "Project" }, [])]);
        _requests.SendRequestAsync<WorkspaceModulesParams, PlatformJsonEnvelope>(Arg.Any<WorkspaceModulesParams>(), Arg.Any<CancellationToken>())
            .Returns(PlatformJsonEnvelope.Of(payload));
        var onLargeStack = false;

        var projects = await WorkspaceModules.ReadAsync(_requests, workspace =>
        {
            onLargeStack = LargeStackThread.IsCurrent;
            return workspace.Projects.Select(project => project.ProjectFile).ToArray();
        }, CancellationToken.None);

        Assert.IsTrue(onLargeStack, "a walk of a syntax tree goes as deep as its code nests");
        CollectionAssert.AreEqual(new[] { Project }, projects);    }

    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    [TestCategory("Slow")]
    public async Task ARequest_ReachesTheLanguageServerOverTheExtensionsConnection_AndItsAnswerComesBack()
    {
        using var timeout = new CancellationTokenSource(SafetyCap);
        var toServer = new Pipe();
        var toClient = new Pipe();
        var serving = OmniSharpLanguageServer.From(options => options.WithInput(toServer.Reader).WithOutput(toClient.Writer), timeout.Token);
        var connecting = LanguageClient.From(options => options
            .WithInput(toClient.Reader)
            .WithOutput(toServer.Writer)
            .OnRequest<RunOpenParams, HostRunSessionOpenResult>(RDCorePlatformRequests.RunOpen,
                (open, _) => Task.FromResult(new HostRunSessionOpenResult { SessionId = $"opened {open.ProjectUri}" })),
            timeout.Token);
        await Task.WhenAll(serving, connecting);
        using var extension = await serving;
        using var languageServer = await connecting;

        var session = await RunProcedures.OpenAsync(new LanguageServerPlatformRequests(extension), Project, timeout.Token);

        Assert.AreEqual($"opened {Project}", session.Id);
    }
}
