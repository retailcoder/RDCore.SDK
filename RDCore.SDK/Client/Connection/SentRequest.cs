namespace RDCore.SDK.Client.Connection;

/// <summary>
/// Sends a request with a token of its own, so that nothing of it is kept once it is answered.
/// </summary>
/// <remarks>
/// OmniSharp 0.19.9 registers each request it sends on the token it is given, and never removes the registration, which holds the parameters and the answer.
/// A token that lasts as long as the process then keeps every request sent with it.
/// </remarks>
internal static class SentRequest
{
    /// <summary>
    /// The answer to a request.
    /// </summary>
    /// <typeparam name="T">The type of the answer.</typeparam>
    /// <param name="send">Sends the request with the token it is given.</param>
    /// <param name="token">Cancels the request.</param>
    public static async Task<T> AnsweredAsync<T>(Func<CancellationToken, Task<T>> send, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var own = CancellationTokenSource.CreateLinkedTokenSource(token);
        return await send(own.Token);
    }
}
