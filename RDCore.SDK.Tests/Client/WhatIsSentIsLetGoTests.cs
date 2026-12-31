using MediatR;
using Newtonsoft.Json.Linq;
using NSubstitute;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using RDCore.SDK.Client.Connection;
using RDCore.SDK.Extensibility;
using RDCore.SDK.Formatting;

namespace RDCore.Tests.Client;

/// <summary>
/// A request is sent with a token that is over once it is answered (<see cref="SentRequest"/>): OmniSharp keeps what it sends for as long as the token it is given
/// lasts, and the platform's tokens last as long as the process.
/// </summary>
[TestClass]
public sealed class WhatIsSentIsLetGoTests
{
    private const string Sent = "test/sent";

    [Method(Sent)]
    public sealed record class SentParams : IRequest<SentResult>;

    public sealed record class SentResult;

    [TestMethod]
    [DataRow(true, DisplayName = "an extension's requests to the language server")]
    [DataRow(false, DisplayName = "the requests of a platform channel")]
    public async Task ARequest_IsSentWithATokenThatIsOverOnceItIsAnswered(bool extension)
    {
        using var lasting = new CancellationTokenSource();
        var given = CancellationToken.None;
        if (extension)
        {
            var server = Substitute.For<ILanguageServerFacade>();
            server.SendRequest(Arg.Any<IRequest<SentResult>>(), Arg.Do<CancellationToken>(token => given = token)).Returns(new SentResult());

            _ = await new LanguageServerPlatformRequests(server).SendRequestAsync<SentParams, SentResult>(new SentParams(), lasting.Token);
        }
        else
        {
            var client = Substitute.For<ILanguageClient>();
            var sending = Substitute.For<IResponseRouterReturns>();
            client.SendRequest(Sent).Returns(sending);
            sending.Returning<JToken?>(Arg.Do<CancellationToken>(token => given = token)).Returns((JToken?)null);

            _ = await new OmniSharpPlatformChannel(client).SendRequestAsync(Sent, null, lasting.Token);
        }

        AssertIsOver(given);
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

        AssertIsOver(given);
    }

    [TestMethod]
    public async Task ARequest_IsCancelledWithItsToken()
    {
        using var asking = new CancellationTokenSource();
        var answer = new TaskCompletionSource<int>();
        var given = CancellationToken.None;

        var sent = SentRequest.AnsweredAsync(own =>
        {
            given = own;
            return answer.Task;
        }, asking.Token);
        await asking.CancelAsync();

        Assert.IsTrue(given.IsCancellationRequested);
        answer.SetResult(0);
        _ = await sent;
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

    // the source of the token is disposed: nothing is left registered on the one it was linked to.
    private static void AssertIsOver(CancellationToken given)
    {
        Assert.IsTrue(given.CanBeCanceled, "it can be cancelled while it is asked");
        Assert.ThrowsExactly<ObjectDisposedException>(() => given.WaitHandle);
    }
}
