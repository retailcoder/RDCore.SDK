using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using NSubstitute;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.JsonRpc.Server;
using OmniSharp.Extensions.LanguageServer.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Server;
using RDCore.SDK;
using RDCore.SDK.Client;
using RDCore.SDK.Platform.Components;
using RDCore.SDK.Server;
using RDCore.SDK.Server.Configuration;
using RDCore.SDK.Server.Services;
using RDCore.SDK.Server.Services.States;
using System.Collections;
using System.IO.Pipelines;
using System.IO.Pipes;
using System.Reactive.Concurrency;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using OmniSharpLanguageServer = OmniSharp.Extensions.LanguageServer.Server.LanguageServer;
using PipeOptions = System.IO.Pipes.PipeOptions;

namespace RDCore.Tests.Server;

/// <summary>
/// What a server or a client received is let go of once it is handled (<see cref="RDCoreRequestInvoker"/>). OmniSharp keeps it in its scheduler for as long as
/// only one kind of message arrives (in order, or in parallel), and in its table of requests that can be cancelled for good when the request's handler does
/// not wait. The invoker is written to a private field of OmniSharp's (<see cref="RequestInvokerReplacement"/>): these tests are what fails when an upgrade
/// changes it.
/// </summary>
[TestClass]
public sealed class WhatIsHandledIsLetGoTests
{
    // a cap on a hang, not a budget: each wait is on the answer itself.
    private static readonly TimeSpan SafetyCap = TimeSpan.FromMinutes(5);

    // the last message may still be held by what is finishing with it: later ones take its place. What is kept is kept however many of them there are.
    private const int LaterMessages = 50;

    private const int Messages = 5;

    // what RDCoreRequestInvoker.KeptAtMost says, and three times as many.
    private const int KeptAtMost = 64;
    private const int ManyMessages = 3 * KeptAtMost;

    public enum Connected { Server, LanguageServer, LanguageClient }

    // notes the parameters of what is received, and the id of a request or the method of a notification. It holds none of them.
    private sealed class Notes : Receiver
    {
        public List<WeakReference> Parameters { get; } = [];

        public List<WeakReference> Ids { get; } = [];

        public List<WeakReference> Methods { get; } = [];

        public bool Noting { get; set; } = true;

        public override (IEnumerable<Renor> results, bool hasResponse) GetRequests(JToken container)
        {
            var received = base.GetRequests(container);
            foreach (var renor in Noting ? received.results : [])
            {
                Parameters.Add(new WeakReference(renor.Request?.Params ?? renor.Notification?.Params));
                if (renor.Request is { } request)
                {
                    Ids.Add(new WeakReference(request.Id));
                }
                else
                {
                    Methods.Add(new WeakReference(renor.Notification?.Method));
                }
            }

            return received;
        }
    }

    private sealed class Errors : ILogger
    {
        public int Count { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Count += logLevel == LogLevel.Error ? 1 : 0;
    }

    // a handler that waits to be told to end, and how many ran beside it as it started.
    private sealed record class Running(string Name, int Beside, CancellationToken Token)
    {
        public TaskCompletionSource End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // do what the parameters say: answer at once, answer later, fail, or wait to be told to end. A request is answered its name.
    private sealed class Handlers
    {
        private readonly Channel<Running> _started = Channel.CreateUnbounded<Running>();
        private int _running;

        public IncomingDocumentChanges Incoming { get; } = new();

        public ChannelReader<Running> Started => _started.Reader;

        public T AddTo<T>(T options) where T : JsonRpcServerOptionsBase<T>
        {
            foreach (var kind in new[] { RequestProcessType.Serial, RequestProcessType.Parallel })
            {
                options.OnJsonRequest($"test/{kind}", async (parameters, token) =>
                {
                    await HandleAsync(parameters, token);
                    return new JValue((string?)parameters["name"] ?? "");
                }, new JsonRpcHandlerOptions { RequestProcessType = kind });
            }

            foreach (var runsAProgram in new[] { RDCoreComponentProtocol.HostExecute, RDCoreComponentProtocol.HostRunSessionExecute })
            {
                options.OnJsonRequest(runsAProgram, async (parameters, token) =>
                {
                    await HandleAsync(parameters, token);
                    return new JObject();
                }, new JsonRpcHandlerOptions { RequestProcessType = RequestProcessType.Serial });
            }

            // a diagnostic pull of the workspace, as a server answers one.
            options.OnJsonRequest("test/pull", (parameters, token) => Incoming.WhileWorkspaceDiagnosticsCurrentAsync<JToken>(token, async current =>
            {
                await HandleAsync(parameters, current);
                return new JValue("pulled");
            }), new JsonRpcHandlerOptions { RequestProcessType = RequestProcessType.Parallel });

            options.OnJsonNotification("test/note", HandleAsync, new JsonRpcHandlerOptions { RequestProcessType = RequestProcessType.Serial });
            return options;
        }

        private async Task HandleAsync(JToken parameters, CancellationToken token)
        {
            switch ((string?)parameters["does"])
            {
                case "waits":
                    await Task.Yield();
                    break;
                case "fails":
                    throw new InvalidOperationException("the handler failed");
                case "runs":
                    var running = new Running((string)parameters["name"]!, Interlocked.Increment(ref _running) - 1, token);
                    try
                    {
                        _ = _started.Writer.TryWrite(running);
                        await running.End.Task.WaitAsync(token);
                    }
                    finally
                    {
                        _ = Interlocked.Decrement(ref _running);
                    }
                    break;
            }
        }
    }

    // the other end of a server or a client: speaks to it message by message.
    private sealed class Peer(Handlers handlers, Notes notes, PipeWriter to, Stream from, CancellationTokenSource cap) : IDisposable
    {
        private readonly List<JObject> _received = [];
        private int _id = 100;

        public Notes Notes => notes;

        public IDisposable Subject { get; private set; } = null!;

        // the requests that can be cancelled.
        public int InTheTable => ((ICollection)Private(Private(Subject.GetConnection(), "_inputHandler"), "_requests")).Count;

        public static async Task<Peer> StartAsync(Connected kind = Connected.Server, bool abandons = false, ILogger? logger = null,
            RequestInvokerReplacement.Library? library = null, TimeSpan? timeout = null, IScheduler? scheduler = null)
        {
            var (handlers, notes, toSubject, fromSubject) = (new Handlers(), new Notes(), new Pipe(), new Pipe());
            var cap = new CancellationTokenSource(SafetyCap);
            var peer = new Peer(handlers, notes, toSubject.Writer, fromSubject.Reader.AsStream(), cap);
            switch (kind)
            {
                case Connected.Server:
                    var serverOptions = Configure(new JsonRpcServerOptions()).WithReceiver(notes);
                    var server = JsonRpcServer.Create(serverOptions);
                    Replace(server, serverOptions);
                    await server.Initialize(cap.Token);
                    break;
                case Connected.LanguageServer:
                    var languageServerOptions = Configure(new LanguageServerOptions());
                    var languageServer = OmniSharpLanguageServer.Create(languageServerOptions);
                    Replace(languageServer, languageServerOptions);
                    var serving = languageServer.Initialize(cap.Token);
                    await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"processId":null,"rootUri":null,"capabilities":{}}}""");
                    _ = await peer.AnswerAsync("1");
                    await peer.SendAsync("""{"jsonrpc":"2.0","method":"initialized","params":{}}""");
                    await serving.WaitAsync(cap.Token);
                    break;
                case Connected.LanguageClient:
                    var clientOptions = Configure(new LanguageClientOptions());
                    var client = LanguageClient.Create(clientOptions);
                    Replace(client, clientOptions);
                    var connecting = client.Initialize(cap.Token);
                    var initialize = await RawMessages.ReceiveAsync(fromSubject.Reader.AsStream(), cap.Token);
                    await peer.SendAsync($$$$"""{"jsonrpc":"2.0","id":{{{{initialize["id"]!.ToString(Newtonsoft.Json.Formatting.None)}}}},"result":{"capabilities":{}}}""");
                    await connecting.WaitAsync(cap.Token);
                    break;
            }

            return peer;

            T Configure<T>(T options) where T : JsonRpcServerOptionsBase<T>
            {
                options.WithInput(toSubject.Reader).WithOutput(fromSubject.Writer).WithContentModifiedSupport(abandons).WithNoRequestBudget();
                options.MaximumRequestTimeout = timeout ?? options.MaximumRequestTimeout;
                options.DefaultScheduler = scheduler ?? options.DefaultScheduler;
                return handlers.AddTo(options);
            }

            void Replace<T>(IDisposable subject, JsonRpcServerOptionsBase<T> options) where T : IJsonRpcHandlerRegistry<T>
            {
                peer.Subject = subject;
                RequestInvokerReplacement.Replace((IServiceProvider)subject, options.DefaultScheduler, logger ?? NullLogger.Instance, library,
                    handlers.Incoming);
            }
        }

        public async Task<Running> StartedAsync() => await handlers.Started.ReadAsync(cap.Token);

        public bool NothingElseStarted => !handlers.Started.TryPeek(out _);

        public Task SendAsync(string message) => RawMessages.SendAsync(to, message, cap.Token);

        public Task SendAsync(string id, RequestProcessType kind, string does, string name = "")
            => SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"test/{{{kind}}}","params":{"does":"{{{does}}}","name":"{{{name}}}"}}""");

        public Task NotifyAsync(string does = "answers", string name = "")
            => SendAsync($$$"""{"jsonrpc":"2.0","method":"test/note","params":{"does":"{{{does}}}","name":"{{{name}}}"}}""");

        public Task PullAsync(string id, string does)
            => SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"test/pull","params":{"does":"{{{does}}}","name":"pull"}}""");

        public async Task AssertPulledAsync(string id) => Assert.AreEqual("pulled", (string?)(await AnswerAsync(id))["result"]);

        // ServerCancelled: the client is asked to pull again.
        public async Task AssertPullEndedAsync(string id) => Assert.AreEqual(-32802, (int?)(await AnswerAsync(id))["error"]?["code"]);

        public Task CancelAsync(string id) => SendAsync($$$"""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":{{{id}}}}}""");

        // the next answer to a request of this id; the others are kept for whoever asks for them.
        public async Task<JObject> AnswerAsync(string id)
        {
            while (true)
            {
                if (_received.Find(answer => answer["id"]?.ToString() == id) is { } answered)
                {
                    _ = _received.Remove(answered);
                    return answered;
                }

                _received.Add(await RawMessages.ReceiveAsync(from, cap.Token));
            }
        }

        public async Task<JObject> RequestAsync(RequestProcessType kind, string does)
        {
            var id = $"{++_id}";
            await SendAsync(id, kind, does);
            return await AnswerAsync(id);
        }

        // a method nobody handles is answered as it is read: what was sent before it is read by then.
        public async Task AllIsReadAsync()
        {
            var id = $"{++_id}";
            await SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"test/none","params":{}}""");
            _ = await AnswerAsync(id);
        }

        public async Task CloseAsync()
        {
            await to.CompleteAsync();
            _ = await Assert.ThrowsExactlyAsync<EndOfStreamException>(async () => { while (true) { _ = await RawMessages.ReceiveAsync(from, cap.Token); } });
        }

        // how many of what was noted are still held, once later messages of these kinds are handled.
        public async Task<int> StillHeldAsync(List<WeakReference> noted, params RequestProcessType[] later)
        {
            notes.Noting = false;
            for (var sent = 0; sent < LaterMessages && Held(noted) > 0; sent++)
            {
                foreach (var kind in later)
                {
                    _ = await RequestAsync(kind, "answers");
                }
            }

            return Held(noted);
        }

        public static int Held(List<WeakReference> noted)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return noted.Count(reference => reference.IsAlive);
        }

        public void Dispose()
        {
            Subject.Dispose();
            cap.Dispose();
        }
    }

    // each kind of connection. The last request stays in the table until the next message is scheduled.
    [TestMethod]
    [DataRow(Connected.Server)]
    [DataRow(Connected.LanguageServer)]
    [DataRow(Connected.LanguageClient)]
    public async Task RequestsHandledAtOnce_LeaveTheTable_WhateverIsConnected(Connected kind)
    {
        using var peer = await Peer.StartAsync(kind);

        for (var sent = 0; sent < Messages; sent++)
        {
            Assert.IsNull((await peer.RequestAsync(RequestProcessType.Serial, "answers"))["error"]);
        }

        await peer.AllIsReadAsync();
        Assert.IsInstanceOfType<RDCoreRequestInvoker>(peer.Subject.GetInvoker());
        Assert.AreEqual(1, peer.InTheTable);
    }

    // the scheduler: nothing but requests handled in order arrives.
    [TestMethod]
    [DataRow("answers", DisplayName = "a handler that answers at once")]
    [DataRow("waits", DisplayName = "a handler that waits")]
    [DataRow("fails", DisplayName = "a handler that fails")]
    public async Task TheParametersOfRequestsOfOneKind_AreLetGo(string does)
    {
        using var peer = await Peer.StartAsync();

        for (var sent = 0; sent < Messages; sent++)
        {
            Assert.AreEqual(does == "fails" ? -32603 : null, (int?)(await peer.RequestAsync(RequestProcessType.Serial, does))["error"]?["code"]);
        }

        Assert.HasCount(Messages, peer.Notes.Parameters);
        Assert.AreEqual(0, await peer.StillHeldAsync(peer.Notes.Parameters, RequestProcessType.Serial));
    }

    [TestMethod]
    public async Task TheParametersOfNotificationsOfOneKind_AreLetGo()
    {
        using var peer = await Peer.StartAsync();

        for (var sent = 0; sent < Messages; sent++)
        {
            await peer.NotifyAsync();
        }

        _ = await peer.RequestAsync(RequestProcessType.Serial, "answers");
        Assert.HasCount(Messages + 1, peer.Notes.Parameters);
        Assert.AreEqual(0, await peer.StillHeldAsync(peer.Notes.Parameters, RequestProcessType.Serial));
    }

    // the scheduler is made to let go of the stand-ins: nothing but messages handled in order arrives.
    [TestMethod]
    public async Task HandledRequestsInOrder_AreKeptUpToABound()
    {
        using var peer = await Peer.StartAsync();

        for (var sent = 0; sent < ManyMessages; sent++)
        {
            Assert.IsNull((await peer.RequestAsync(RequestProcessType.Serial, "answers"))["error"]);
        }

        Assert.HasCount(ManyMessages, peer.Notes.Ids);
        Assert.IsLessThanOrEqualTo(KeptAtMost, Peer.Held(peer.Notes.Ids));
    }

    [TestMethod]
    public async Task HandledNotificationsInOrder_AreKeptUpToABound()
    {
        using var peer = await Peer.StartAsync();

        for (var sent = 0; sent < ManyMessages; sent++)
        {
            await peer.NotifyAsync();
        }

        _ = await peer.RequestAsync(RequestProcessType.Serial, "answers");

        Assert.HasCount(ManyMessages, peer.Notes.Methods);
        Assert.IsLessThanOrEqualTo(KeptAtMost, Peer.Held(peer.Notes.Methods));
    }

    [TestMethod]
    [DataRow("test/Serial", true, DisplayName = "another request")]
    [DataRow(RDCoreComponentProtocol.HostExecute, false, DisplayName = "a program run")]
    [DataRow(RDCoreComponentProtocol.HostRunSessionExecute, false, DisplayName = "a procedure run in a run session")]
    public async Task AServer_IsNotAtRest_WhileARequestRuns_NorOnceItRanAProgram(string method, bool restsAfter)
    {
        using var peer = await Peer.StartAsync();
        var invoker = (RDCoreRequestInvoker)peer.Subject.GetInvoker();
        Assert.IsTrue(invoker.IsAtRest, "before anything is received");

        await peer.SendAsync($$$"""{"jsonrpc":"2.0","id":1,"method":"{{{method}}}","params":{"does":"runs","name":"it"}}""");
        var running = await peer.StartedAsync();
        Assert.IsFalse(invoker.IsAtRest, "while the request runs");
        running.End.SetResult();
        _ = await peer.AnswerAsync("1");

        Assert.AreEqual(restsAfter, invoker.IsAtRest, "once it is answered");
    }

    // an empty message would hold up the next one until the earlier ones are done with: all their stand-ins are still there.
    [TestMethod]
    public async Task MessagesInParallel_AreNeverFollowedByAnEmptyOne()
    {
        const int Sent = 2 * KeptAtMost;
        using var peer = await Peer.StartAsync();

        for (var sent = 0; sent < Sent; sent++)
        {
            Assert.IsNull((await peer.RequestAsync(RequestProcessType.Parallel, "answers"))["error"]);
        }

        Assert.AreEqual(Sent, Peer.Held(peer.Notes.Ids));
    }

    [TestMethod]
    public async Task RequestsInOrder_AfterTheSchedulerLetGo_RunOneAtATime_AsTheyWereSent()
    {
        using var peer = await Peer.StartAsync();
        for (var sent = 0; sent < KeptAtMost; sent++)
        {
            _ = await peer.RequestAsync(RequestProcessType.Serial, "answers");
        }

        await AssertRunOneAtATimeAsync(peer);
    }

    [TestMethod]
    public async Task ARequestCancelledAfterTheSchedulerLetGo_IsAnsweredThatItIs()
    {
        using var peer = await Peer.StartAsync();
        for (var sent = 0; sent < KeptAtMost; sent++)
        {
            _ = await peer.RequestAsync(RequestProcessType.Serial, "answers");
        }

        await peer.SendAsync("1", RequestProcessType.Serial, "runs");
        var running = await peer.StartedAsync();
        await peer.CancelAsync("1");
        await peer.AllIsReadAsync();

        Assert.IsTrue(running.Token.IsCancellationRequested);
        Assert.AreEqual(-32800, (int?)(await peer.AnswerAsync("1"))["error"]?["code"]);
    }

    // the table: messages of both kinds arrive, so the scheduler keeps none, and the id of a request is held by its entry alone.
    [TestMethod]
    [DataRow("answers", DisplayName = "a handler that answers at once")]
    [DataRow("fails", DisplayName = "a handler that fails at once")]
    public async Task ARequestHandledAtOnce_LeavesTheTableOfRequestsThatCanBeCancelled(string does)
    {
        using var peer = await Peer.StartAsync();

        for (var sent = 0; sent < Messages; sent++)
        {
            _ = await peer.RequestAsync(RequestProcessType.Serial, does);
        }

        Assert.HasCount(Messages, peer.Notes.Ids);
        Assert.AreEqual(0, await peer.StillHeldAsync(peer.Notes.Ids, RequestProcessType.Parallel, RequestProcessType.Serial));
    }

    // a server that supports ContentModified abandons a request that waits its turn when a message of the other kind arrives, and answers it nothing: it is
    // never handed to its handler.
    [TestMethod]
    public async Task ARequestAbandonedBeforeItIsHandled_LeavesTheTableOfRequestsThatCanBeCancelled()
    {
        using var peer = await Peer.StartAsync(abandons: true);

        await peer.SendAsync("1", RequestProcessType.Serial, "runs");
        await peer.SendAsync("2", RequestProcessType.Parallel, "answers");
        await peer.SendAsync("3", RequestProcessType.Serial, "answers");
        await peer.AllIsReadAsync();
        (await peer.StartedAsync()).End.SetResult();
        _ = await peer.AnswerAsync("1");
        _ = await peer.AnswerAsync("3");

        Assert.HasCount(4, peer.Notes.Ids);
        Assert.AreEqual(0, await peer.StillHeldAsync(peer.Notes.Ids, RequestProcessType.Serial, RequestProcessType.Parallel));
    }

    // a message that arrives meanwhile, as an editor's do, doesn't take the request that runs out of the table.
    [TestMethod]
    [DataRow(RequestProcessType.Serial, "nothing")]
    [DataRow(RequestProcessType.Serial, "request")]
    [DataRow(RequestProcessType.Serial, "notification")]
    [DataRow(RequestProcessType.Parallel, "nothing")]
    [DataRow(RequestProcessType.Parallel, "request")]
    [DataRow(RequestProcessType.Parallel, "notification")]
    public async Task ARequestCancelledWhileItRuns_IsAnsweredThatItIs(RequestProcessType kind, string meanwhile)
    {
        using var peer = await Peer.StartAsync();

        await peer.SendAsync("1", kind, "runs");
        var running = await peer.StartedAsync();
        await (meanwhile switch
        {
            "request" => peer.SendAsync("2", RequestProcessType.Parallel, "answers"),
            "notification" => peer.NotifyAsync(),
            _ => Task.CompletedTask,
        });
        await peer.CancelAsync("1");
        await peer.AllIsReadAsync();

        Assert.IsTrue(running.Token.IsCancellationRequested);
        Assert.AreEqual(-32800, (int?)(await peer.AnswerAsync("1"))["error"]?["code"]);
    }

    // the pull is never told to end: only the message handled in order, which waits for it, ends it.
    [TestMethod]
    [DataRow("request")]
    [DataRow("notification")]
    public async Task AMessageInOrder_EndsTheWorkspacePullThatRuns_AndIsHandled(string message)
    {
        using var peer = await Peer.StartAsync();
        await peer.PullAsync("1", "runs");
        _ = await peer.StartedAsync();

        await (message == "request" ? peer.SendAsync("2", RequestProcessType.Serial, "runs", "in order") : peer.NotifyAsync("runs", "in order"));

        await peer.AssertPullEndedAsync("1");
        var handled = await peer.StartedAsync();
        Assert.AreEqual("in order", handled.Name);
        handled.End.SetResult();
        await peer.PullAsync("3", "answers");
        await peer.AssertPulledAsync("3");
    }

    [TestMethod]
    public async Task AMessageInParallel_LeavesTheWorkspacePullRunning()
    {
        using var peer = await Peer.StartAsync();
        await peer.PullAsync("1", "runs");
        var pull = await peer.StartedAsync();

        Assert.IsNull((await peer.RequestAsync(RequestProcessType.Parallel, "answers"))["error"]);
        Assert.IsFalse(pull.Token.IsCancellationRequested);

        pull.End.SetResult();
        await peer.AssertPulledAsync("1");
    }

    // a message in order that is never said to be handled would end every workspace pull after it, for good.
    [TestMethod]
    [DataRow("answers")]
    [DataRow("waits")]
    [DataRow("fails")]
    public async Task AWorkspacePull_IsAnswered_AfterTheMessagesInOrderBeforeIt(string does)
    {
        using var peer = await Peer.StartAsync();

        _ = await peer.RequestAsync(RequestProcessType.Serial, does);
        await peer.NotifyAsync(does);
        await peer.PullAsync("1", "answers");

        await peer.AssertPulledAsync("1");
    }

    [TestMethod]
    public async Task AWorkspacePull_IsAnswered_AfterARequestInOrderCancelledWhileItWaited()
    {
        using var peer = await Peer.StartAsync();
        await peer.SendAsync("1", RequestProcessType.Serial, "runs");
        var running = await peer.StartedAsync();
        await peer.SendAsync("2", RequestProcessType.Serial, "answers");
        await peer.CancelAsync("2");
        await peer.AllIsReadAsync();
        running.End.SetResult();
        Assert.AreEqual(-32800, (int?)(await peer.AnswerAsync("2"))["error"]?["code"]);

        await peer.PullAsync("3", "answers");

        await peer.AssertPulledAsync("3");
    }

    // the empty message goes before the last of these.
    [TestMethod]
    public async Task AWorkspacePull_IsAnswered_AfterTheSchedulerLetGo()
    {
        using var peer = await Peer.StartAsync();
        for (var sent = 0; sent <= KeptAtMost; sent++)
        {
            _ = await peer.RequestAsync(RequestProcessType.Serial, "answers");
        }

        await peer.PullAsync("1", "answers");

        await peer.AssertPulledAsync("1");
    }

    // an edit, a save and a run on one another's heels, with the client pulling in between: every pull but the last has something waiting for it.
    [TestMethod]
    public async Task ABurstOfMessagesInOrder_EndsEachPullBeforeTheLast_AndTheLastIsAnswered()
    {
        using var peer = await Peer.StartAsync();
        await peer.PullAsync("1", "runs");
        _ = await peer.StartedAsync();

        await peer.NotifyAsync();
        await peer.PullAsync("2", "runs");
        await peer.NotifyAsync();
        await peer.PullAsync("3", "runs");
        await peer.SendAsync("4", RequestProcessType.Serial, "answers");
        await peer.PullAsync("5", "answers");

        await peer.AssertPullEndedAsync("1");
        await peer.AssertPullEndedAsync("2");
        await peer.AssertPullEndedAsync("3");
        Assert.IsNull((await peer.AnswerAsync("4"))["error"]);
        await peer.AssertPulledAsync("5");
    }

    // the replacement has the options of the server: whether a message handled in order abandons the requests that run in parallel.
    [TestMethod]
    [DataRow(false, null, "result")]
    [DataRow(true, -32801, null)]
    public async Task ARequestThatRuns_WhenANotificationInOrderArrives_IsAbandonedOnlyIfTheOptionsSaySo(bool abandons, int? error, string? result)
    {
        using var peer = await Peer.StartAsync(abandons: abandons);

        await peer.SendAsync("1", RequestProcessType.Parallel, "runs", "result");
        var running = await peer.StartedAsync();
        await peer.NotifyAsync();
        await peer.AllIsReadAsync();
        running.End.SetResult();
        var answer = await peer.AnswerAsync("1");

        Assert.AreEqual((error, result), ((int?)answer["error"]?["code"], (string?)answer["result"]));
    }

    // and their timeout, by the clock of their default scheduler, which only the test moves.
    [TestMethod]
    public async Task ARequestThatOutlivesTheTimeoutOfTheOptions_IsAnsweredThatItIsCancelled()
    {
        var timeout = TimeSpan.FromMinutes(1);
        var clock = new HistoricalScheduler();
        using var peer = await Peer.StartAsync(timeout: timeout, scheduler: clock);

        await peer.SendAsync("1", RequestProcessType.Parallel, "runs");
        var running = await peer.StartedAsync();
        // the handler says it started before OmniSharp has what cancels it: it has once it reads the next message.
        await peer.AllIsReadAsync();
        clock.AdvanceBy(timeout - TimeSpan.FromTicks(1));
        Assert.IsFalse(running.Token.IsCancellationRequested);
        clock.AdvanceBy(TimeSpan.FromTicks(1));

        Assert.IsTrue(running.Token.IsCancellationRequested);
        Assert.AreEqual(-32800, (int?)(await peer.AnswerAsync("1"))["error"]?["code"]);
    }

    // a request that stayed in the table would be the one cancelled.
    [TestMethod]
    public async Task ACancellation_ReachesTheRequestThatRuns_WhenItsIdIsThatOfOneAlreadyAnswered()
    {
        using var peer = await Peer.StartAsync();

        await peer.SendAsync("1", RequestProcessType.Serial, "answers");
        _ = await peer.AnswerAsync("1");
        await peer.SendAsync("1", RequestProcessType.Parallel, "runs");
        var running = await peer.StartedAsync();
        await peer.CancelAsync("1");
        await peer.AllIsReadAsync();

        Assert.IsTrue(running.Token.IsCancellationRequested);
        Assert.AreEqual(-32800, (int?)(await peer.AnswerAsync("1"))["error"]?["code"]);
    }

    [TestMethod]
    public async Task ARequestCancelledAfterItsAnswer_IsNotAnsweredAgain()
    {
        using var peer = await Peer.StartAsync();

        await peer.SendAsync("1", RequestProcessType.Serial, "answers", "first");
        Assert.AreEqual("first", (string?)(await peer.AnswerAsync("1"))["result"]);
        await peer.CancelAsync("1");
        await peer.SendAsync("1", RequestProcessType.Serial, "answers", "second");

        Assert.AreEqual("second", (string?)(await peer.AnswerAsync("1"))["result"]);
    }

    [TestMethod]
    public async Task TwoRequestsOfOneId_AreEachAnswered()
    {
        using var peer = await Peer.StartAsync();

        await peer.SendAsync("1", RequestProcessType.Parallel, "runs", "first");
        var first = await peer.StartedAsync();
        await peer.SendAsync("1", RequestProcessType.Parallel, "runs", "second");
        var second = await peer.StartedAsync();
        second.End.SetResult();
        Assert.AreEqual("second", (string?)(await peer.AnswerAsync("1"))["result"]);
        first.End.SetResult();

        Assert.AreEqual("first", (string?)(await peer.AnswerAsync("1"))["result"]);
    }

    [TestMethod]
    public async Task RequestsHandledInOrder_RunOneAtATime_AsTheyWereSent()
    {
        using var peer = await Peer.StartAsync();
        await AssertRunOneAtATimeAsync(peer);
    }

    private static async Task AssertRunOneAtATimeAsync(Peer peer)
    {
        string[] ids = ["1", "2", "3"];
        foreach (var id in ids)
        {
            await peer.SendAsync(id, RequestProcessType.Serial, "runs", id);
        }

        await peer.AllIsReadAsync();
        foreach (var id in ids)
        {
            var running = await peer.StartedAsync();
            Assert.AreEqual((id, 0), (running.Name, running.Beside));
            running.End.SetResult();
            Assert.AreEqual(id, (string?)(await peer.AnswerAsync(id))["result"]);
        }
    }

    [TestMethod]
    public async Task RequestsHandledInParallel_RunTogether_AndAreAnsweredAsTheyEnd()
    {
        using var peer = await Peer.StartAsync();
        string[] ids = ["1", "2", "3"];
        var running = new Dictionary<string, Running>();
        foreach (var id in ids)
        {
            await peer.SendAsync(id, RequestProcessType.Parallel, "runs", id);
            running[id] = await peer.StartedAsync();
        }

        foreach (var id in Enumerable.Reverse(ids))
        {
            running[id].End.SetResult();
            Assert.AreEqual(id, (string?)(await peer.AnswerAsync(id))["result"]);
        }
    }

    // there is nobody left to answer, and no later message: the parameters are let go of all the same.
    [TestMethod]
    public async Task ARequestThatEndsAfterTheConnectionClosed_IsLetGo()
    {
        using var peer = await Peer.StartAsync();

        await peer.SendAsync("1", RequestProcessType.Serial, "runs");
        var running = await peer.StartedAsync();
        await peer.CloseAsync();
        running.End.SetResult();

        // nothing says when the handler's caller is done with it: it is looked for until then, and what is kept is still there after the last look.
        for (var look = 0; look < 500 && Peer.Held(peer.Notes.Parameters) > 0; look++)
        {
            await Task.Delay(10);
        }

        Assert.HasCount(1, peer.Notes.Parameters);
        Assert.AreEqual(0, Peer.Held(peer.Notes.Parameters));
    }

    // the replacement is disposed with the connection, as the invoker it replaces was.
    [TestMethod]
    public async Task ShutDown_CancelsTheRequestThatRuns_AndStartsNoneOfThoseThatWait()
    {
        using var peer = await Peer.StartAsync();

        await peer.SendAsync("1", RequestProcessType.Serial, "runs", "first");
        await peer.SendAsync("2", RequestProcessType.Serial, "runs", "second");
        await peer.AllIsReadAsync();
        var running = await peer.StartedAsync();
        peer.Subject.Dispose();

        Assert.IsTrue(running.Token.IsCancellationRequested);
        Assert.IsTrue(peer.NothingElseStarted);
    }

    // stands for an upgrade of OmniSharp: a version or a field that is not the one the replacement was written for.
    [TestMethod]
    [DataRow("version")]
    [DataRow("input")]
    [DataRow("invoker")]
    [DataRow("disposables")]
    [DataRow("type")]
    public async Task ALibraryThatDiffers_IsLeftAsItIs_AndServes_AndItIsLogged(string differs)
    {
        var known = RequestInvokerReplacement.Library.Known;
        var library = differs switch
        {
            "version" => known with { Version = "0.19.10.0" },
            "input" => known with { Input = known.Input with { Name = "_input" } },
            "invoker" => known with { Invoker = known.Invoker with { Name = "_invoker" } },
            "disposables" => known with { Disposables = known.Disposables with { Name = "_disposables" } },
            _ => known with { Invoker = known.Invoker with { FieldType = typeof(DefaultRequestInvoker) } },
        };
        var errors = new Errors();
        using var peer = await Peer.StartAsync(logger: errors, library: library);

        Assert.AreEqual(1, errors.Count);
        Assert.AreEqual(typeof(DefaultRequestInvoker), peer.Subject.GetInvoker().GetType());
        Assert.IsNull((await peer.RequestAsync(RequestProcessType.Serial, "answers"))["error"]);
    }

    [TestMethod]
    public async Task TheLibraryReferenced_IsTheOneKnown()
    {
        var errors = new Errors();
        using var peer = await Peer.StartAsync(logger: errors);

        Assert.AreEqual(0, errors.Count);
    }

    private sealed class App(ILanguageServerProtocolTransportLayer transport, IServerStateProvider state, TaskCompletionSource<ILanguageServer> started)
        : RDCoreServerApp(Options.Create(new SdkAppOptions()), state, Substitute.For<IHealthCheckService<RDCoreServerApp>>(), transport, NullLogger<RDCoreServerApp>.Instance)
    {
        public override CoreServerComponent PlatformComponent => CoreServerComponent.LanguageServer;

        // a request is handled in parallel, a notification in order.
        protected override void ConfigureHandlers(IRDCoreLSPHandlerConfigurationBuilder builder) => builder
            .WithJsonRequest("test/asked", (_, _) => Task.FromResult<JsonElement?>(null))
            .WithJsonNotification("test/told", (_, _) => Task.CompletedTask);

        protected override void RegisterServerCapabilities(ILanguageServer server, ClientCapabilities clientCapabilities) { }

        protected override void OnLanguageServerStarted(ILanguageServer server) => started.TrySetResult(server);
    }

    // a cap on a hang, as SafetyCap is, for the row below: it takes about a second.
    private static readonly TimeSpan RealPipeCap = TimeSpan.FromMinutes(1);

    [TestMethod]
    // an app on a pipe of its own, up and down.
    [TestCategory("Slow")]
    public async Task AnRDCoreServer_OnARealPipe_LetsGoOfWhatIsHandled_AndEndsAWorkspacePullForAMessageInOrder()
    {
        using var cap = new CancellationTokenSource(RealPipeCap);
        // macOS: a pipe is a socket under $TMPDIR, and a socket path is at most 104 characters.
        var name = "rdc-let-" + Guid.NewGuid().ToString("N")[..12];
        var transport = Substitute.For<ILanguageServerProtocolTransportLayer>();
        transport.ConfigureServer().Returns(_ => new NamedPipeServerStream(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous));
        using var state = new ServerStateProvider(Options.Create(new SdkServerOptions()));
        var started = new TaskCompletionSource<ILanguageServer>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var services = new ServiceCollection().AddSingleton<IServerStateProvider>(state).BuildServiceProvider();
        using var app = new App(transport, state, started);
        var running = app.RunAsync(services, []);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(cap.Token);
        var writer = PipeWriter.Create(client);
        await RawMessages.SendAsync(writer, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"processId":null,"rootUri":null,"capabilities":{}}}""", cap.Token);
        _ = await AwaitedAsync("the answer to initialize", AnswerAsync(1));

        await RawMessages.SendAsync(writer, """{"jsonrpc":"2.0","method":"initialized","params":{}}""", cap.Token);
        var server = await AwaitedAsync("the start of the server", started.Task);

        Assert.IsInstanceOfType<RDCoreRequestInvoker>(server.GetInvoker());

        // initialized is handled in order, and ends a pull itself. A request handled in parallel is answered once everything sent in order before it is handled.
        await RawMessages.SendAsync(writer, """{"jsonrpc":"2.0","id":2,"method":"test/asked","params":{}}""", cap.Token);
        _ = await AwaitedAsync("the answer that says initialized is handled", AnswerAsync(2));
        var pull = server.Services.GetRequiredService<IncomingDocumentChanges>()
            .WhileWorkspaceDiagnosticsCurrentAsync(CancellationToken.None, _ => new TaskCompletionSource<int>().Task);
        Assert.IsFalse(pull.IsCompleted, "nothing in order is waiting, and the pull ended");

        await RawMessages.SendAsync(writer, """{"jsonrpc":"2.0","method":"test/told","params":{}}""", cap.Token);
        _ = await AwaitedAsync("the end of the pull", Task.WhenAny(pull));
        var ended = await Assert.ThrowsExactlyAsync<RpcErrorException>(() => pull);
        Assert.AreEqual(ErrorCodes.ServerCancelled, ended.Code);
        await state.ProcessTokenSource.CancelAsync();
        await running.WaitAsync(cap.Token);

        async Task<JObject> AnswerAsync(int id)
        {
            while (true)
            {
                // a request of the server's has an id of its own.
                if (await RawMessages.ReceiveAsync(client, cap.Token) is var received && (int?)received["id"] == id && received["method"] is null)
                {
                    return received;
                }
            }
        }

        async Task<T> AwaitedAsync<T>(string what, Task<T> awaited)
        {
            try
            {
                if (await Task.WhenAny(awaited, running).WaitAsync(cap.Token) == running)
                {
                    await running;
                    Assert.Fail($"the app ended before {what}");
                }

                return await awaited;
            }
            catch (OperationCanceledException) when (cap.IsCancellationRequested)
            {
                var invoker = started.Task.IsCompletedSuccessfully ? started.Task.Result.GetInvoker() as RDCoreRequestInvoker : null;
                throw new AssertFailedException($"{what} did not come in {RealPipeCap}. The server is {state.State.GetType().Name}, and "
                    + (invoker is null ? "is not started." : invoker.IsAtRest ? "handled every message it read." : "is still handling a message."));
            }
        }
    }

    private static object Private(object of, string field)
        => of.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(of)!;
}

/// <summary>
/// What OmniSharp made for a server or a client.
/// </summary>
internal static class OmniSharpParts
{
    /// <summary>
    /// A language server started as <see cref="RDCoreServerApp"/> starts one, with the invoker of an RDCore server: OmniSharp's <c>From</c> keeps its own.
    /// </summary>
    /// <param name="configure">Sets the options of the server.</param>
    /// <param name="token">Cancels the start.</param>
    public static async Task<OmniSharpLanguageServer> StartAsRDCoreAsync(Action<LanguageServerOptions> configure, CancellationToken token)
    {
        var options = new LanguageServerOptions();
        configure(options);
        var server = OmniSharpLanguageServer.Create(options);
        RequestInvokerReplacement.Replace(server, options.DefaultScheduler, NullLogger.Instance);
        Assert.IsInstanceOfType<RDCoreRequestInvoker>(server.GetInvoker());
        await server.Initialize(token);
        return server;
    }

    public static Connection GetConnection(this object connected) => ((IServiceProvider)connected).GetRequiredService<Connection>();

    /// <summary>
    /// The invoker its input is handed to: not the one its container would give, which it does not use.
    /// </summary>
    /// <param name="connected">The server or the client.</param>
    public static object GetInvoker(this object connected)
    {
        var input = typeof(Connection).GetField("_inputHandler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(connected.GetConnection());
        return typeof(InputHandler).GetField("_requestInvoker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(input)!;
    }
}
