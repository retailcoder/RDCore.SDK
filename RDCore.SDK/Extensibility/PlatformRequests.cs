using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using RDCore.SDK.Model.AST.Abstract;
using RDCore.SDK.Platform.Components;
using RDCore.SDK.Platform.Protocol;

namespace RDCore.SDK.Extensibility;

/// <summary>
/// What an extension sends the language server: the requests of the platform services it uses (<see cref="PlatformService"/>,
/// <see cref="RDCorePlatformRequests"/>).
/// </summary>
/// <remarks>
/// The server app of an extension (<see cref="Server.RDCoreServerApp"/> as <see cref="Client.CoreServerComponent.Extension"/>) registers its
/// connection to the language server as this service, for its handlers and verbs to be made with.
/// </remarks>
public interface IPlatformRequests
{
    /// <summary>
    /// Sends the language server a request, and gives its answer.
    /// </summary>
    /// <typeparam name="TParams">The type of the request (<see cref="RDCorePlatformRequests"/>).</typeparam>
    /// <typeparam name="TResult">The type of its answer.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="token">Cancels the request.</param>
    /// <returns>The language server's answer.</returns>
    Task<TResult> SendRequestAsync<TParams, TResult>(TParams request, CancellationToken token) where TParams : IRequest<TResult>;
}

/// <summary>
/// The requests an extension sends the language server over the connection of the server app it runs in (<see cref="IPlatformRequests"/>).
/// </summary>
/// <param name="server">The extension's connection to the language server.</param>
internal sealed class LanguageServerPlatformRequests(ILanguageServerFacade server) : IPlatformRequests
{
    public async Task<TResult> SendRequestAsync<TParams, TResult>(TParams request, CancellationToken token) where TParams : IRequest<TResult>
        => await Client.Connection.SentRequest.AnsweredAsync(own => server.SendRequest(request, own), token);
}

/// <summary>
/// A run session of a project (<see cref="RunProcedures.OpenAsync"/>): its procedures run in it one at a time, and its module-level state lasts from
/// one run to the next until a run resets it (<see cref="HostRunSessionExecuteResult.SessionReset"/>). Disposing it closes it.
/// </summary>
public sealed class RunProcedureSession : IAsyncDisposable
{
    private readonly IPlatformRequests _requests;
    private int _closed;

    internal RunProcedureSession(IPlatformRequests requests, string id)
    {
        _requests = requests;
        Id = id;
    }

    internal string Id { get; }

    /// <summary>
    /// Runs one procedure of the session's project (<see cref="RunExecuteParams"/>), unattended.
    /// </summary>
    /// <param name="module">The programmatic name of the module that declares the procedure.</param>
    /// <param name="procedure">The name of the procedure.</param>
    /// <param name="arguments">The arguments, in the procedure's declared parameter order.</param>
    /// <param name="token">Cancels the run, which resets the session.</param>
    /// <returns>
    /// How the run ended, with what the providers of extensions' libraries reported during it (<see cref="HostRunSessionExecuteResult.ReportsOf"/>).
    /// </returns>
    public Task<HostRunSessionExecuteResult> ExecuteAsync(string module, string procedure, IReadOnlyList<RunValue> arguments, CancellationToken token)
        => _requests.SendRequestAsync<RunExecuteParams, HostRunSessionExecuteResult>(
            new RunExecuteParams { SessionId = Id, ModuleName = module, EntryPoint = procedure, Arguments = arguments }, token);

    /// <summary>
    /// The values of constant expressions (<strong>MS-VBAL §5.6.16.1</strong>), such as an annotation's arguments
    /// (<see cref="Annotations.AnnotationArgument.Expression"/>), as the code of a module of the session's project gives them
    /// (<see cref="RunConstantValuesParams"/>).
    /// </summary>
    /// <param name="module">The programmatic name of the module the expressions are written in.</param>
    /// <param name="expressions">The expressions.</param>
    /// <param name="declaredType">
    /// The name of the intrinsic type each value is Let-coerced to, such as <c>Long</c>; <see langword="null"/> for the type of each expression. A name
    /// that is not an intrinsic type's fails the request.
    /// </param>
    /// <param name="token">Cancels the request.</param>
    /// <returns>
    /// One answer for each expression, in their order; none at all when the project does not run, or has no such module: the answer to a run
    /// (<see cref="ExecuteAsync"/>) says why.
    /// </returns>
    public async Task<IReadOnlyList<RunConstantValue>> ConstantValuesAsync(
        string module, IReadOnlyList<ExpressionNode> expressions, string? declaredType, CancellationToken token)
        => (await _requests.SendRequestAsync<RunConstantValuesParams, HostRunSessionConstantValuesResult>(
            new RunConstantValuesParams
            {
                SessionId = Id,
                ModuleName = module,
                Expressions = PlatformJsonEnvelope.Of(expressions),
                DeclaredType = declaredType,
            }, token)).Values;

    /// <summary>
    /// Closes the session (<see cref="RunCloseParams"/>), once, whatever its last run's outcome: the close is not cancelled with a cancelled run.
    /// </summary>
    /// <returns>Completes when the language server has answered the close.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            await _requests.SendRequestAsync<RunCloseParams, HostRunSessionCloseResult>(new RunCloseParams { SessionId = Id }, CancellationToken.None);
        }
    }
}
