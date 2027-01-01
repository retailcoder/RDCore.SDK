using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.JsonRpc.Server;
using OmniSharp.Extensions.JsonRpc.Server.Messages;
using System.Collections.Concurrent;

namespace RDCore.SDK.Server.Services;

/// <summary>
/// Says that the requests of a method are self-contained (<see cref="IRDCoreLSPHandlerConfigurationBuilder.WithSelfContainedJsonRequest"/>).
/// </summary>
/// <param name="Method">The method.</param>
internal sealed record class SelfContainedRequest(string Method);

/// <summary>
/// Handles the requests marked <see cref="HandledOnArrivalAttribute"/>, and the self-contained ones
/// (<see cref="IRDCoreLSPHandlerConfigurationBuilder.WithSelfContainedJsonRequest"/>), as they arrive, beside the requests OmniSharp is handling in its order.
/// </summary>
/// <remarks>
/// <para>
/// OmniSharp hands every request it receives to a scheduler that handles it once those before it are done, and builds that scheduler itself: a server cannot
/// give it another. What it receives is first read by the server's <see cref="IReceiver"/> (<see cref="RDCoreLifecycleReceiver"/>), and a request the receiver
/// keeps is never scheduled: it is handled here, through the same handlers, and answered as OmniSharp answers a request.
/// </para>
/// <para>
/// Whether a request is marked is a fact of its method, and its parameters are read only when it is: the receiver reads what arrives outside the
/// <c>try</c> in which OmniSharp answers a request whose parameters can't be read, and such a request is left to OmniSharp, which answers it so.
/// </para>
/// <para>
/// The marked requests are handled one after the other, in the order they arrived in, and each is begun as it is read - before the message after it is: a
/// pause sent before a run is not a pause of that run. A <c>$/cancelRequest</c> does not reach them: OmniSharp knows of the requests it schedules.
/// </para>
/// <para>
/// The handlers of the self-contained requests are called in the order the requests arrived, each once the one before it has returned its task, and run side by
/// side from there. They are never called by the loop that reads the messages, which one that blocks before it returns would hold. The <c>$/cancelRequest</c> of
/// one is taken here, from when the request is read until its handler is done.
/// </para>
/// <para>
/// A notification is marked by its handlers' classes, every one of them: the parameters of a notification of the protocol are OmniSharp's. A marked
/// notification is handled in the same order as the marked requests.
/// </para>
/// </remarks>
/// <param name="services">The server's services: its router of requests and notifications, its handlers, and its output.</param>
/// <param name="logger">Logs a request or a notification whose parameters cannot be read, and one whose handler fails.</param>
internal sealed class ArrivalRequests(IServiceProvider services, ILogger<ArrivalRequests> logger)
{
    private readonly Lazy<IRequestRouter<IHandlerDescriptor?>> _router = new(services.GetRequiredService<IRequestRouter<IHandlerDescriptor?>>);
    private readonly Lazy<IHandlersManager> _handlers = new(services.GetRequiredService<IHandlersManager>);
    private readonly Lazy<IOutputHandler> _output = new(services.GetRequiredService<IOutputHandler>);
    private readonly Lazy<HashSet<string>> _selfContained = new(() => [.. services.GetServices<SelfContainedRequest>().Select(request => request.Method)]);

    // the self-contained requests whose handlers are not done, by id. A source with no timer and no link holds nothing to dispose of.
    private readonly ConcurrentDictionary<object, CancellationTokenSource> _running = new();
    private readonly object _gate = new();
    private Task _last = Task.CompletedTask;

    // done once the handler of the last self-contained request read has returned its task. Only the loop that reads the messages sets it.
    private Task _called = Task.CompletedTask;

    /// <summary>
    /// Handles <paramref name="request"/> if it is marked or self-contained, and answers it once its handler is done.
    /// </summary>
    /// <param name="request">A request the server received.</param>
    /// <returns>Whether the request is marked or self-contained, and so is handled here rather than scheduled.</returns>
    public bool TryHandle(Request request)
    {
        var selfContained = _selfContained.Value.Contains(request.Method);
        if (!selfContained && !IsMarked(request.Method))
        {
            return false;
        }

        IRequestDescriptor<IHandlerDescriptor?> descriptor;
        try
        {
            descriptor = _router.Value.GetDescriptors(request);
        }
        catch (Exception exception)
        {
            logger.LogWarning("The parameters of {Method} {RequestId} can't be read ({Reason}); the request is left to be answered so.", request.Method, request.Id, exception.Message);
            return false;
        }

        if (selfContained)
        {
            // known before the next message is read, which can be its cancellation.
            var cancellation = new CancellationTokenSource();
            _ = _running.TryAdd(request.Id, cancellation);
            _called = CallAfterAsync(_called, descriptor, request, cancellation);
            return true;
        }

        lock (_gate)
        {
            _last = AnswerAfterAsync(_last, descriptor, request);
        }

        return true;
    }

    /// <summary>
    /// Handles <paramref name="notification"/> if every handler of it is marked (<see cref="HandledOnArrivalAttribute"/> on the handler's class), or if it
    /// cancels a self-contained request that is being handled.
    /// </summary>
    /// <param name="notification">A notification the server received.</param>
    /// <returns>Whether the notification is handled here, rather than left to OmniSharp.</returns>
    public bool TryHandle(Notification notification)
    {
        if (notification.Method == JsonRpcNames.CancelRequest)
        {
            return TryCancel(notification.Params);
        }

        // a notification of the protocol has parameters OmniSharp declares: its handler is what is marked.
        var handlers = _handlers.Value.Descriptors.Where(handler => handler.Method == notification.Method).ToList();
        if (handlers.Count == 0 || !handlers.All(handler => handler.ImplementationType.IsDefined(typeof(HandledOnArrivalAttribute), inherit: true)))
        {
            return false;
        }

        IRequestDescriptor<IHandlerDescriptor?> descriptor;
        try
        {
            descriptor = _router.Value.GetDescriptors(notification);
        }
        catch (Exception exception)
        {
            logger.LogWarning("The parameters of {Method} can't be read ({Reason}); the notification is left to OmniSharp.", notification.Method, exception.Message);
            return false;
        }

        lock (_gate)
        {
            _last = HandleAfterAsync(_last, descriptor, notification);
        }

        return true;
    }

    // the cancellation of any other request is OmniSharp's.
    private bool TryCancel(JToken? parameters)
    {
        if (parameters is not JObject named || named["id"] is not JValue { Value: { } id } || !_running.TryGetValue(id, out var cancellation))
        {
            return false;
        }

        // what a handler registered on the token neither holds the loop that reads the messages nor throws into it.
        _ = cancellation.CancelAsync();
        return true;
    }

    // a delegating handler's parameters are the request it delegates, which is the one that is marked.
    private bool IsMarked(string method)
        => _handlers.Value.Descriptors.FirstOrDefault(handler => handler.Method == method) is { Params: { } parameters } handler
            && (handler.IsDelegatingHandler ? parameters.GetGenericArguments().FirstOrDefault() ?? parameters : parameters)
                .IsDefined(typeof(HandledOnArrivalAttribute), inherit: true);

    private async Task AnswerAfterAsync(Task previous, IRequestDescriptor<IHandlerDescriptor?> descriptor, Request request)
    {
        await previous;
        Send(await AnswerOfAsync(descriptor, request, CancellationToken.None), request);
    }

    // ends as the handler returns its task, not once the request is answered.
    private async Task CallAfterAsync(Task previous, IRequestDescriptor<IHandlerDescriptor?> descriptor, Request request, CancellationTokenSource cancellation)
    {
        // always goes on in the thread pool, never in the loop that reads the messages. Requests that waited are called on one stack, each from the end of
        // the call before it, for as long as the stack has room.
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        _ = AnswerBesideAsync(descriptor, request, cancellation);
    }

    // let go of before its answer is sent: nothing of an answered request is kept.
    private async Task AnswerBesideAsync(IRequestDescriptor<IHandlerDescriptor?> descriptor, Request request, CancellationTokenSource cancellation)
    {
        var answer = await AnswerOfAsync(descriptor, request, cancellation.Token);
        _ = _running.TryRemove(KeyValuePair.Create(request.Id, cancellation));
        Send(answer, request);
    }

    // a notification is answered nothing; one whose handler fails is logged, and never faults, so that what arrived after it is handled.
    private async Task HandleAfterAsync(Task previous, IRequestDescriptor<IHandlerDescriptor?> descriptor, Notification notification)
    {
        await previous;
        try
        {
            await _router.Value.RouteNotification(descriptor, notification, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "❌ The notification {Method} failed.", notification.Method);
        }
    }

    // answered as OmniSharp answers a request it schedules; never faults, so that the requests after it are handled.
    private async Task<ErrorResponse> AnswerOfAsync(IRequestDescriptor<IHandlerDescriptor?> descriptor, Request request, CancellationToken token)
    {
        try
        {
            return await _router.Value.RouteRequest(descriptor, request, token);
        }
        catch (OperationCanceledException)
        {
            return new RequestCancelled(request.Id, request.Method);
        }
        catch (RpcErrorException exception)
        {
            return new RpcError(request.Id, request.Method, new ErrorMessage(exception.Code, exception.Message, exception.Error));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "❌ The request {Method} {RequestId} failed.", request.Method, request.Id);
            return new InternalError(request.Id, request.Method, ServerErrorAnswers.OneLineOf(exception));
        }
    }

    private void Send(ErrorResponse response, Request request)
    {
        try
        {
            _output.Value.Send(response.Value);
        }
        catch (Exception exception)
        {
            logger.LogWarning("The answer to {Method} {RequestId} was not sent ({Reason}).", request.Method, request.Id, exception.Message);
        }
    }
}
