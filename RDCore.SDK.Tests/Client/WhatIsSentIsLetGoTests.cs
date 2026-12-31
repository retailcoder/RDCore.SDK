using MediatR;
using Newtonsoft.Json.Linq;
using NSubstitute;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using RDCore.SDK.Client.Connection;
using RDCore.SDK.Extensibility;
using RDCore.SDK.Formatting;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OmniSharpLanguageServer = OmniSharp.Extensions.LanguageServer.Server.LanguageServer;

namespace RDCore.Tests.Client;

/// <summary>
/// What is sent to another process is let go of once it is answered, whatever token it is sent with (<see cref="SentRequest"/>): OmniSharp keeps it for as long
/// as the token it is given lasts, and the platform's tokens last as long as the process.
/// </summary>
[TestClass]
public sealed class WhatIsSentIsLetGoTests
{
    // a cap on a hang, not a budget: each wait is on the answer itself.
    private static readonly TimeSpan SafetyCap = TimeSpan.FromMinutes(5);

    private const int Requests = 5;

    private const string Sent = "test/sent";

    [Method(Sent)]
    public sealed record class SentParams : IRequest<SentResult>;

    public sealed record class SentResult;

    [TestMethod]
    [DataRow(true, DisplayName = "an extension's requests to the language server")]
    [DataRow(false, DisplayName = "the requests of a platform channel")]
    public async Task ARequestAnswered_IsLetGo_WhileItsTokenLasts(bool extension)
    {
        using var cap = new CancellationTokenSource(SafetyCap);
        using var lasting = new CancellationTokenSource();
        var (toServer, toClient) = (new Pipe(), new Pipe());
        var serving = OmniSharpLanguageServer.From(options => options.WithInput(toServer.Reader).WithOutput(toClient.Writer)
            .OnJsonRequest(Sent, (_, _) => Task.FromResult<JToken>(new JObject())), cap.Token);
        var connecting = LanguageClient.From(options => options.WithInput(toClient.Reader).WithOutput(toServer.Writer)
            .OnJsonRequest(Sent, (_, _) => Task.FromResult<JToken>(new JObject())), cap.Token);
        await Task.WhenAll(serving, connecting);
        using var server = await serving;
        using var client = await connecting;
        var requests = new LanguageServerPlatformRequests(server);
        var channel = new OmniSharpPlatformChannel(client);

        var held = new List<WeakReference>();
        for (var sent = 0; sent < Requests; sent++)
        {
            held.Add(await SendAsync());
        }

        // the last message sent may still be held by what wrote it: another takes its place.
        _ = await SendAsync();

        Assert.AreEqual(0, StillHeld(held));
        GC.KeepAlive(lasting);

        // the request's own parameters, or its method, which is what a channel hands on as it is given.
        [MethodImpl(MethodImplOptions.NoInlining)]
        async Task<WeakReference> SendAsync()
        {
            if (extension)
            {
                var parameters = new SentParams();
                _ = await requests.SendRequestAsync<SentParams, SentResult>(parameters, lasting.Token).WaitAsync(cap.Token);
                return new WeakReference(parameters);
            }

            var method = new string(Sent.AsSpan());
            _ = await channel.SendRequestAsync(method, JsonDocument.Parse("{}").RootElement, lasting.Token).WaitAsync(cap.Token);
            return new WeakReference(method);
        }
    }

    // the parameters are made where they are sent: what is seen is that the token they are sent with is over, and not the one that lasts.
    [TestMethod]
    public async Task TheEditorsTabSize_IsAskedWithATokenThatIsOverOnceItIsAnswered()
    {
        using var lasting = new CancellationTokenSource();
        var given = CancellationToken.None;
        var server = Substitute.For<ILanguageServerFacade>();
        server.ClientSettings.Returns(new InitializeParams
        {
            Capabilities = new ClientCapabilities { Workspace = new WorkspaceClientCapabilities { Configuration = true } },
        });
        server.Workspace.SendRequest(Arg.Any<ConfigurationParams>(), Arg.Do<CancellationToken>(token => given = token))
            .Returns(new Container<JToken>(new JValue(2)));

        Assert.AreEqual(2, await FormattingTabSize.RequestEditorTabSizeAsync(server, lasting.Token));

        Assert.IsTrue(given.CanBeCanceled, "it can be cancelled while it is asked");
        Assert.ThrowsExactly<ObjectDisposedException>(() => given.WaitHandle);
    }

    [TestMethod]
    public async Task ARequest_IsCancelledWithItsToken()
    {
        using var asking = new CancellationTokenSource();
        var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sent = SentRequest.AnsweredAsync(own => answer.Task.WaitAsync(own), asking.Token);
        await asking.CancelAsync();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => sent);
    }

    // OmniSharp would keep a request whose token is cancelled before it is sent in its table of those not answered.
    [TestMethod]
    public async Task ARequestCancelledBeforeItIsSent_IsNotSent()
    {
        var sent = false;

        _ = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SentRequest.AnsweredAsync(_ =>
        {
            sent = true;
            return Task.FromResult(0);
        }, new CancellationToken(canceled: true)));

        Assert.IsFalse(sent);
    }

    /// <summary>
    /// How many of what was noted are still held.
    /// </summary>
    /// <param name="noted">What was sent.</param>
    internal static int StillHeld(List<WeakReference> noted)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return noted.Count(reference => reference.IsAlive);
    }
}
