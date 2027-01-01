using MediatR;
using OmniSharp.Extensions.JsonRpc;
using RDCore.SDK.Platform.Components;
using RDCore.SDK.Platform.Protocol;

namespace RDCore.SDK.Extensibility;

/// <summary>
/// The names of the methods of the RDCore platform's own protocol (<c>rdcore/*</c>) that an extension sends the language server: the services of the platform
/// an extension uses (<see cref="PlatformService"/>).
/// </summary>
/// <remarks>
/// The language server answers a request only from an extension that declares the service (<see cref="UsesPlatformServiceAttribute{TService}"/>), and
/// refuses it otherwise.
/// </remarks>
public static class RDCorePlatformRequests
{
    /// <summary>
    /// Opens a run session of a project of the workspace (<see cref="RunProcedures"/>).
    /// </summary>
    public const string RunOpen = "rdcore/run/open";

    /// <summary>
    /// Runs one procedure in a run session (<see cref="RunProcedures"/>).
    /// </summary>
    public const string RunExecute = "rdcore/run/execute";

    /// <summary>
    /// Closes a run session (<see cref="RunProcedures"/>).
    /// </summary>
    public const string RunClose = "rdcore/run/close";

    /// <summary>
    /// Asks for the values of constant expressions in a run session (<see cref="RunProcedures"/>).
    /// </summary>
    public const string RunConstantValues = "rdcore/run/constantValues";
}

/// <summary>
/// Request for <c>rdcore/run/open</c>: opens a run session of a project of the workspace, in which its procedures are run one request at a time and its
/// module-level state lasts from one to the next.
/// </summary>
/// <remarks>
/// The language server opens it on the environment host (<see cref="HostRunSessionOpenParams"/>), and the answer names it for the extension. The session
/// lasts until the extension closes it, the project is reloaded, or the extension exits.
/// </remarks>
[Method(RDCorePlatformRequests.RunOpen, Direction.ServerToClient)]
public record class RunOpenParams : IRequest<HostRunSessionOpenResult>
{
    /// <summary>
    /// The project file (<c>.rdproj</c>) of the project to run: a workspace can hold several.
    /// </summary>
    public Uri ProjectUri { get; init; } = default!;
}

/// <summary>
/// Request for <c>rdcore/run/execute</c>: runs one procedure of a run session's project, with the arguments of a data row, unattended.
/// </summary>
/// <remarks>
/// The run is the one <see cref="HostRunSessionExecuteParams"/> describes: an unhandled error ends only the procedure, and an <c>End</c> statement or a
/// cancelled request resets the session (<see cref="HostRunSessionExecuteResult.SessionReset"/>). The answer carries what the providers of extensions'
/// libraries reported (<see cref="HostRunSessionExecuteResult.Reports"/>).
/// </remarks>
[Method(RDCorePlatformRequests.RunExecute, Direction.ServerToClient)]
public record class RunExecuteParams : IRequest<HostRunSessionExecuteResult>
{
    /// <summary>
    /// The run session, as the answer to <see cref="RunOpenParams"/> named it.
    /// </summary>
    public string SessionId { get; init; } = string.Empty;

    /// <summary>
    /// The programmatic name of the module of the project that declares <see cref="EntryPoint"/>.
    /// </summary>
    public string ModuleName { get; init; } = string.Empty;

    /// <summary>
    /// The name of the procedure to run.
    /// </summary>
    public string EntryPoint { get; init; } = string.Empty;

    /// <summary>
    /// The arguments, in the procedure's declared parameter order, each Let-coerced to its parameter's declared type (<strong>MS-VBAL §5.5.1.2</strong>).
    /// </summary>
    public IReadOnlyList<RunValue> Arguments { get; init; } = [];

    /// <summary>
    /// The fakes the run starts with, which replace the session's; <see langword="null"/> keeps the session's table.
    /// </summary>
    public FakesTable? Fakes { get; init; }
}

/// <summary>
/// Request for <c>rdcore/run/close</c>: closes a run session. A session that is closed or was never opened is ignored, and the answer says so
/// (<see cref="HostRunSessionCloseResult.Closed"/>).
/// </summary>
[Method(RDCorePlatformRequests.RunClose, Direction.ServerToClient)]
public record class RunCloseParams : IRequest<HostRunSessionCloseResult>
{
    /// <summary>
    /// The run session, as the answer to <see cref="RunOpenParams"/> named it.
    /// </summary>
    public string SessionId { get; init; } = string.Empty;
}

/// <summary>
/// Request for <c>rdcore/run/constantValues</c>: the values of constant expressions (<strong>MS-VBAL §5.6.16.1</strong>), as the code of a module of a run
/// session's project gives them.
/// </summary>
/// <remarks>
/// The environment host evaluates them (<see cref="HostRunSessionConstantValuesParams"/>), and calls no procedure of the project to do so. An extension asks
/// with <see cref="RunProcedureSession.ConstantValuesAsync"/>.
/// </remarks>
[Method(RDCorePlatformRequests.RunConstantValues, Direction.ServerToClient)]
public record class RunConstantValuesParams : IRequest<HostRunSessionConstantValuesResult>
{
    /// <summary>
    /// The run session, as the answer to <see cref="RunOpenParams"/> named it.
    /// </summary>
    public string SessionId { get; init; } = string.Empty;

    /// <summary>
    /// The programmatic name of the module of the project that the expressions are written in: their names mean what they mean in its declarations section.
    /// </summary>
    public string ModuleName { get; init; } = string.Empty;

    /// <summary>
    /// The expressions: a list of <see cref="Model.AST.Abstract.ExpressionNode"/>.
    /// </summary>
    public PlatformJsonEnvelope Expressions { get; init; } = new();

    /// <summary>
    /// The name of the intrinsic type each value is Let-coerced to (<strong>MS-VBAL §5.5.1.2</strong>), such as <c>Long</c>; <see langword="null"/> gives
    /// each value the type of its expression. A name that is not an intrinsic type's fails the request.
    /// </summary>
    public string? DeclaredType { get; init; }
}
