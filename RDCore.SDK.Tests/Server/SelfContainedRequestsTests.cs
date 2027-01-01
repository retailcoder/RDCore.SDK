using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Client;
using OmniSharp.Extensions.LanguageServer.Server;
using RDCore.SDK.Client;
using RDCore.SDK.Server;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text.Json;
using OmniSharpLanguageServer = OmniSharp.Extensions.LanguageServer.Server.LanguageServer;

namespace RDCore.Tests.Server;

/// <summary>
/// A request that needs nothing that came before it (<see cref="IRDCoreLSPHandlerConfigurationBuilder.WithSelfContainedJsonRequest"/>) is answered as it arrives.
/// A change to a document waits for the requests that run, and every other request waits for the change: without this, a designer's picture of a form waits for
/// the diagnostics of another module.
/// </summary>
[TestClass]
public sealed class SelfContainedRequestsTests
{
    private const string Ordinary = "test/ordinary";
    private const string Draw = "test/draw";
    private const string Drop = "test/drop";

    // a cap on a hang, not a budget: each wait is on the answer itself.
    private static readonly TimeSpan SafetyCap = TimeSpan.FromMinutes(2);

    // a server that receives what it is sent as an RDCore server does, and the other end of it, which speaks to it message by message.
    private sealed class Peer : IDisposable
    {
        private readonly Pipe _toServer = new();
        private readonly Pipe _toClient = new();
        private readonly CancellationTokenSource _cap = new(SafetyCap);
        private readonly List<JObject> _received = [];
        private readonly OmniSharpLanguageServer _server;
        private readonly Stream _from;
        private readonly SemaphoreSlim _started = new(0);

        public Peer()
        {
            _from = _toClient.Reader.AsStream();
            var options = new LanguageServerOptions().WithInputAsWritten(_toServer.Reader.AsStream()).WithOutput(_toClient.Writer).WithEveryRequestAnswered();
            _ = ((IRDCoreLSPHandlerConfigurationBuilder)new RDCoreLanguageServerHandlersConfigurationBuilder(options))
                .WithJsonRequest(Ordinary, AnswerAsync)
                .WithSelfContainedJsonRequest(Draw, AnswerAsync)
                .WithSelfContainedJsonRequest(Drop, AnswerAsync)
                .WithJsonNotification("test/change", (_, _) =>
                {
                    Changed = true;
                    return Task.CompletedTask;
                });
            _server = OmniSharpLanguageServer.Create(options);
            Serving = _server.Initialize(_cap.Token);
        }

        public Task Serving { get; }

        // what a request that waits is let go by.
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // what a request that blocks is let go by: it holds the thread it is called on.
        public ManualResetEventSlim Unblock { get; } = new();

        // the requests called, by what they do, each noted as it is about to return its task.
        public ConcurrentQueue<string?> Called { get; } = new();

        // what the requests that meet wait for: three of them, at once.
        private readonly TaskCompletionSource _met = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _meeting;

        public volatile bool Changed;

        // does what the parameters say, and answers whether the change was handled by then.
        private async Task<JsonElement?> AnswerAsync(JsonElement? parameters, CancellationToken token)
        {
            var does = parameters?.GetProperty("does").GetString();
            _ = _started.Release();
            if (does == "blocks")
            {
                Unblock.Wait(_cap.Token);
            }

            Called.Enqueue(does);
            switch (does)
            {
                case "waits":
                    await Release.Task.WaitAsync(token);
                    break;
                case "meets":
                    if (Interlocked.Increment(ref _meeting) == 3)
                    {
                        _met.SetResult();
                    }

                    await _met.Task.WaitAsync(token);
                    break;
                case "refuses":
                    throw new RpcErrorException(-32803, null!, "refused");
                case "fails":
                    throw new InvalidOperationException("failed");
            }

            return JsonSerializer.SerializeToElement(Changed);
        }

        public static async Task<Peer> StartAsync()
        {
            var peer = new Peer();
            await peer.InitializeAsync();
            return peer;
        }

        public async Task InitializeAsync()
        {
            await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"processId":null,"rootUri":null,"capabilities":{}}}""");
            _ = await AnswerToAsync(1);
            await SendAsync("""{"jsonrpc":"2.0","method":"initialized","params":{}}""");
            await Serving.WaitAsync(_cap.Token);
        }

        public Task StartedAsync() => _started.WaitAsync(_cap.Token);

        public Task SendAsync(string message) => RawMessages.SendAsync(_toServer.Writer, message, _cap.Token);

        public Task RequestAsync(int id, string method, string does)
            => SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{"does":"{{{does}}}"}}""");

        public Task ChangeAsync() => SendAsync("""{"jsonrpc":"2.0","method":"test/change","params":{}}""");

        public Task CancelAsync(int id) => SendAsync($$$"""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":{{{id}}}}}""");

        // the next answer the server sends, whatever it answers.
        public async Task<JObject> NextAnswerAsync()
        {
            while (true)
            {
                var message = await RawMessages.ReceiveAsync(_from, _cap.Token);
                if (message["method"] is null)
                {
                    return message;
                }
            }
        }

        // the answer to one request; the others are kept for whoever asks for them.
        public async Task<JObject> AnswerToAsync(int id)
        {
            while (true)
            {
                if (_received.Find(answer => (int?)answer["id"] == id) is { } answered)
                {
                    _ = _received.Remove(answered);
                    return answered;
                }

                _received.Add(await NextAnswerAsync());
            }
        }

        // a method nobody handles is answered as it is read: what was sent before it is read by then.
        public async Task AllIsReadAsync()
        {
            await SendAsync("""{"jsonrpc":"2.0","id":99,"method":"test/none","params":{}}""");
            _ = await AnswerToAsync(99);
        }

        public async Task<int?> ErrorOfAsync(int id) => (int?)(await AnswerToAsync(id))["error"]?["code"];

        public void Dispose()
        {
            Unblock.Set();
            _ = Release.TrySetResult();
            _server.Dispose();
            _cap.Dispose();
        }
    }

    // the request that is not self-contained was sent first. It comes after the change, which comes after the request that runs.
    [TestMethod]
    public async Task ASelfContainedRequest_IsAnswered_WhileAChangeWaitsForARequestThatRuns_AndAnotherRequestWaitsForTheChange()
    {
        using var peer = await Peer.StartAsync();

        await peer.RequestAsync(10, Ordinary, "waits");
        await peer.StartedAsync();
        await peer.ChangeAsync();
        await peer.RequestAsync(11, Ordinary, "answers");
        await peer.RequestAsync(12, Draw, "answers");
        var first = await peer.NextAnswerAsync();
        peer.Release.SetResult();

        Assert.AreEqual(12, (int?)first["id"], "the first request answered");
        Assert.IsFalse((bool?)first["result"], "the change sent before it was not handled");
        Assert.IsTrue((bool?)(await peer.AnswerToAsync(11))["result"], "a request that is not self-contained is handled after the change sent before it");
    }

    // none is done until all three run.
    [TestMethod]
    public async Task SelfContainedRequests_AreHandledSideBySide_OfOneMethodAndOfSeveral()
    {
        using var peer = await Peer.StartAsync();

        await peer.RequestAsync(10, Draw, "meets");
        await peer.RequestAsync(11, Draw, "meets");
        await peer.RequestAsync(12, Drop, "meets");

        foreach (var id in new[] { 10, 11, 12 })
        {
            Assert.IsNotNull((await peer.AnswerToAsync(id))["result"], $"request {id}");
        }
    }

    // the first handler blocks before it returns its task. The server reads what comes next, its cancellation included, and calls no other handler until it does.
    [TestMethod]
    public async Task HandlersOfSelfContainedRequests_AreCalledInTheOrderTheRequestsArrived_AndOneThatBlocksDoesNotStopTheReading()
    {
        using var peer = await Peer.StartAsync();

        await peer.RequestAsync(10, Draw, "blocks");
        await peer.StartedAsync();
        await peer.RequestAsync(11, Draw, "meets");
        await peer.RequestAsync(12, Drop, "waits");
        await peer.RequestAsync(13, Draw, "answers");
        await peer.CancelAsync(10);
        await peer.AllIsReadAsync();
        peer.Unblock.Set();

        Assert.IsNotNull((await peer.AnswerToAsync(13))["result"]);
        CollectionAssert.AreEqual(new[] { "blocks", "meets", "waits", "answers" }, peer.Called.ToArray());
        Assert.AreEqual(-32800, await peer.ErrorOfAsync(10), "the cancellation read while its handler blocked");
    }

    // RequestCancelled, and the other one runs on. A cancellation sent right behind its request can be read before the handler starts.
    [TestMethod]
    [DataRow(Draw, true, DisplayName = "a self-contained request that runs")]
    [DataRow(Draw, false, DisplayName = "a self-contained request that may not have started")]
    [DataRow(Ordinary, true, DisplayName = "a request that is not self-contained")]
    public async Task ACancellation_EndsTheRequestItNames_AndNoOther(string method, bool started)
    {
        using var peer = await Peer.StartAsync();
        await peer.RequestAsync(10, Draw, "waits");
        await peer.StartedAsync();

        await peer.RequestAsync(11, method, "waits");
        if (started)
        {
            await peer.StartedAsync();
        }

        await peer.CancelAsync(11);

        Assert.AreEqual(-32800, await peer.ErrorOfAsync(11));
        peer.Release.SetResult();
        Assert.IsNotNull((await peer.AnswerToAsync(10))["result"]);
    }

    // a request that is still kept would be the one that the cancellation reaches.
    [TestMethod]
    [DataRow("answers", null)]
    [DataRow("refuses", -32803)]
    [DataRow("fails", -32603)]
    public async Task ASelfContainedRequest_IsAnsweredWhatItsHandlerSays_AndIsNotKeptOnceAnswered(string does, int? error)
    {
        using var peer = await Peer.StartAsync();

        await peer.RequestAsync(10, Draw, does);
        Assert.AreEqual(error, await peer.ErrorOfAsync(10));

        await peer.RequestAsync(10, Draw, "waits");
        await peer.CancelAsync(10);
        Assert.AreEqual(-32800, await peer.ErrorOfAsync(10));
    }

    [TestMethod]
    public void AClient_RefusesAHandlerOfSelfContainedRequests()
    {
        IRDCoreLSPHandlerConfigurationBuilder builder = new RDCoreLanguageClientHandlersConfigurationBuilder(new LanguageClientOptions());

        _ = Assert.ThrowsExactly<NotSupportedException>(() => builder.WithSelfContainedJsonRequest(Draw, (_, _) => Task.FromResult<JsonElement?>(null)));
    }

    // the answer is sent once the server has started, as all it sends.
    [TestMethod]
    public async Task ASelfContainedRequest_BeforeInitialize_IsAnsweredThatTheServerIsNotInitialized()
    {
        using var peer = new Peer();

        await peer.RequestAsync(10, Draw, "answers");
        await peer.InitializeAsync();
        Assert.AreEqual(-32002, await peer.ErrorOfAsync(10));

        await peer.RequestAsync(11, Draw, "answers");
        Assert.IsNotNull((await peer.AnswerToAsync(11))["result"]);
    }
}
