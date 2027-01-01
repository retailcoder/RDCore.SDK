using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Client;
using RDCore.SDK.Server;
using System.Text.Json;

namespace RDCore.SDK.Client;

/// <summary>
/// A <em>builder</em> that configures LSP handlers for this client app.
/// </summary>
/// <param name="Options">The LSP language client options.</param>
public class RDCoreLanguageClientHandlersConfigurationBuilder(LanguageClientOptions Options) : IRDCoreLSPHandlerConfigurationBuilder
{
    private LanguageClientOptions Options { get; } = Options;

    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithHandler<THandler>()
    {
        Options.WithHandler<THandler>(new() { RequestProcessType = RequestProcessType.Parallel });
        return this;
    }

    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithJsonRequest(string method,
        Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler)
    {
        Options.OnJsonRequest(method, JsonHandlers.Answering(handler), JsonHandlers.Parallel);
        return this;
    }

    // a client schedules every request it receives: the promise can't be kept, so it isn't made.
    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithSelfContainedJsonRequest(string method,
        Func<JsonElement?, CancellationToken, Task<JsonElement?>> handler)
        => throw new NotSupportedException($"A client does not answer self-contained requests ({method}).");

    IRDCoreLSPHandlerConfigurationBuilder IRDCoreLSPHandlerConfigurationBuilder.WithJsonNotification(string method,
        Func<JsonElement?, CancellationToken, Task> handler)
    {
        Options.OnJsonNotification(method, JsonHandlers.Handling(handler), JsonHandlers.Serial);
        return this;
    }
}
