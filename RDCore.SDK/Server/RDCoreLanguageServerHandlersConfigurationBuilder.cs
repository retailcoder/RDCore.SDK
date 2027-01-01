using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Server;
using RDCore.SDK.Platform;
using RDCore.SDK.Server.Services;
using System.Text.Json;

namespace RDCore.SDK.Server;

/// <summary>
/// A <em>builder</em> that configures LSP handlers for this server app.
/// </summary>
public interface IRDCoreLSPHandlerConfigurationBuilder
{
    /// <summary>
    /// Configures a <strong>LSP 3.17</strong> (OmniSharp) <em>handler</em> for dependency injection in a <c>RDCore.SDK</c> application.
    /// </summary>
    /// <typeparam name="THandler">The specific concrete implementation type of <em>OmniSharp</em> LSP handler class to register.</typeparam>
    IRDCoreLSPHandlerConfigurationBuilder WithHandler<THandler>() where THandler : class, IJsonRpcHandler;

    /// <summary>
    /// Configures the handler of the requests of one method, which reads their parameters and writes its answer as JSON, as they are written
    /// (<see cref="OmniSharpJson"/>): what relays a protocol whose records the app does not have, such as an extension's own
    /// (<see cref="Extensibility.ProvidesClientRequestsAttribute"/>).
    /// </summary>
    /// <remarks>
    /// The requests are answered as they come, beside the app's other requests, and the token is cancelled when the peer cancels the request
    /// (<c>$/cancelRequest</c>). A handler refuses a request by throwing an <see cref="RpcErrorException"/>, whose
    /// code and message the peer is answered with.
    /// </remarks>
    /// <param name="method">The method of the requests.</param>
    /// <param name="handler">
    /// Answers a request: its parameters, as the peer wrote them; the answer, <see langword="null"/> for none. A request the peer sent without parameters
    /// arrives with an empty object.
    /// </param>
    /// <returns>The builder.</returns>
    IRDCoreLSPHandlerConfigurationBuilder WithJsonRequest(string method, Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler);

    /// <summary>
    /// Configures the handler of the requests of one method that need nothing that came before them: everything the answer depends on is in the request's
    /// own parameters. A server answers each of them as it arrives, whatever it is doing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A server handles a change to a document in order: it waits for the requests that run, and every request after it waits for the change. A request
    /// configured with <see cref="WithJsonRequest"/> can wait for a long one that way, such as a diagnostic pull of another document. One configured with this
    /// never does.
    /// </para>
    /// <para>
    /// <strong>The handler gives up its place among the other messages.</strong> A change, a notification or an ordinary request that the peer sent first may
    /// not be handled yet, and one it sent later may be. So the handler reads nothing that such a message can change: not the project, not an open
    /// document, not a setting. A handler that needs any of them is configured with <see cref="WithJsonRequest"/>.
    /// </para>
    /// <para>
    /// <strong>The handlers are called in the order their requests arrived</strong>, whatever their methods: each runs until it returns its task, at the first
    /// <see langword="await"/> that waits, before the next is called. A handler that tells an older request from a newer one takes its number there. What
    /// follows runs side by side, with no limit to how many requests do, and they are answered in the order they end: what the handlers share must be safe to use
    /// at once.
    /// </para>
    /// <para>
    /// A handler does its work after that first <see langword="await"/>. One that computes or blocks before it holds every self-contained request after it. It does
    /// not hold the server, which goes on reading: a cancellation still reaches it. A request cancelled before its turn is answered when its turn
    /// comes, without a call to its handler.
    /// </para>
    /// <para>
    /// As with <see cref="WithJsonRequest"/>, the token is cancelled when the peer cancels the request (<c>$/cancelRequest</c>), a handler refuses a request
    /// by throwing an <see cref="RpcErrorException"/>, and a request that arrives before the server is initialized is answered <c>ServerNotInitialized</c>
    /// (-32002). Unlike there, the token is not cancelled when the connection closes: the handler runs to its end, and its answer is not sent.
    /// </para>
    /// <para>
    /// Only a server answers such requests.
    /// </para>
    /// </remarks>
    /// <param name="method">The method of the requests.</param>
    /// <param name="handler">
    /// Answers a request from its parameters alone, as the peer wrote them; the answer, <see langword="null"/> for none. A request the peer sent without
    /// parameters arrives with an empty object.
    /// </param>
    /// <returns>The builder.</returns>
    /// <exception cref="NotSupportedException">The builder is a client's.</exception>
    IRDCoreLSPHandlerConfigurationBuilder WithSelfContainedJsonRequest(string method, Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler);

    /// <summary>
    /// Configures the handler of the notifications of one method, which reads their parameters as JSON, as they are written (<see cref="OmniSharpJson"/>).
    /// </summary>
    /// <remarks>
    /// The notifications are handled one after the other, in the order the peer sent them.
    /// </remarks>
    /// <param name="method">The method of the notifications.</param>
    /// <param name="handler">Handles a notification: its parameters, as the peer wrote them.</param>
    /// <returns>The builder.</returns>
    IRDCoreLSPHandlerConfigurationBuilder WithJsonNotification(string method, Func<JsonElement?, CancellationToken, Task> handler);
}


/// <summary>
/// A <em>builder</em> that configures LSP handlers for this server app.
/// </summary>
/// <param name="Options">The LSP language server options.</param>
public class RDCoreLanguageServerHandlersConfigurationBuilder(LanguageServerOptions Options) : IRDCoreLSPHandlerConfigurationBuilder
{
    private LanguageServerOptions Options { get; } = Options;

    /// <summary>
    /// Configures a <strong>LSP 3.17</strong> (OmniSharp) <em>handler</em> for dependency injection in a <c>RDCore.SDK</c> application.
    /// </summary>
    /// <typeparam name="THandler">The specific concrete implementation type of <em>OmniSharp</em> LSP handler class to register.</typeparam>
    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithHandler<THandler>()
    {
        // no JsonRpcHandlerOptions: the SDK core handlers register the same way and route fine;
        // RequestProcessType.Parallel here left custom-method request handlers undispatched.
        Options.WithHandler<THandler>();
        return this;
    }

    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithJsonRequest(string method,
        Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler)
    {
        Options.OnJsonRequest(method, JsonHandlers.Answering(handler), JsonHandlers.Parallel);
        return this;
    }

    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithSelfContainedJsonRequest(string method,
        Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler)
    {
        Options.OnJsonRequest(method, JsonHandlers.Answering(handler), JsonHandlers.Parallel);
        Options.Services.AddSingleton(new SelfContainedRequest(method));
        return this;
    }

    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithJsonNotification(string method,
        Func<JsonElement?, CancellationToken, Task> handler)
    {
        Options.OnJsonNotification(method, JsonHandlers.Handling(handler), JsonHandlers.Serial);
        return this;
    }
}

// what both builders register a JSON handler with.
internal static class JsonHandlers
{
    public static readonly JsonRpcHandlerOptions Parallel = new() { RequestProcessType = RequestProcessType.Parallel };

    public static readonly JsonRpcHandlerOptions Serial = new() { RequestProcessType = RequestProcessType.Serial };

    public static Func<JToken, CancellationToken, Task<JToken>> Answering(Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler)
        => async (parameters, token) => await handler(OmniSharpJson.ToElement(parameters), token) is { } answer
            ? OmniSharpJson.ToToken(answer)
            : JValue.CreateNull();

    public static Func<JToken, CancellationToken, Task> Handling(Func<JsonElement?, CancellationToken, Task> handler)
        => (parameters, token) => handler(OmniSharpJson.ToElement(parameters), token);
}
