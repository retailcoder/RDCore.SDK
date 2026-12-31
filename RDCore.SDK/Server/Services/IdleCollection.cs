using RDCore.SDK.Client;

namespace RDCore.SDK.Server.Services;

/// <summary>
/// Gives a server's unused memory back to the system once the server is idle: .NET keeps it otherwise, for as long as nothing more is allocated.
/// </summary>
/// <remarks>
/// <para>
/// It looks every <see cref="Interval"/>. The server is idle when no request is running and it allocated less than <see cref="AllocatedAtRest"/> since the
/// last look: work that no request waits for allocates. It collects once, and again only after it allocated <see cref="WorthCollecting"/> more, which one
/// edit in a large project can do.
/// </para>
/// <para>
/// A server that ran a program never collects this way again, since a program can wait in the debugger, or have a form open, with no request running
/// (<see cref="RDCoreRequestInvoker.IsAtRest"/>). An external host never does, since it can't tell whether the program it serves is running.
/// </para>
/// </remarks>
internal sealed class IdleCollection : IDisposable
{
    /// <summary>
    /// The environment variable that turns this off, for a server and the servers it starts, when it is <c>0</c>.
    /// </summary>
    public const string Variable = "RDCORE_IDLE_COLLECTION";

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    public const long AllocatedAtRest = 1L << 20;
    public const long WorthCollecting = 32L << 20;

    private readonly Func<bool> _isAtRest;
    private readonly Func<long> _allocated;
    private readonly Action _collect;
    private readonly ITimer _timer;
    private long _lastSeen;
    private long _lastCollected;

    /// <summary>
    /// Watches a server from now on.
    /// </summary>
    /// <param name="isAtRest">Whether the server runs no request, and never ran a program.</param>
    /// <param name="allocated">The bytes the process allocated since it started.</param>
    /// <param name="collect">Collects.</param>
    /// <param name="clock">Times the interval.</param>
    public IdleCollection(Func<bool> isAtRest, Func<long> allocated, Action collect, TimeProvider clock)
    {
        (_isAtRest, _allocated, _collect) = (isAtRest, allocated, collect);
        _timer = clock.CreateTimer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(Interval, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Whether a server collects when it is idle.
    /// </summary>
    /// <param name="component">What the server is.</param>
    /// <param name="variable">The value of <see cref="Variable"/>.</param>
    public static bool IsOnFor(CoreServerComponent component, string? variable) => component is not CoreServerComponent.ExternalHost && variable != "0";

    /// <summary>
    /// Compacts the heap and gives what is free back to the system. Everything in the process waits meanwhile.
    /// </summary>
    public static void Collect() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    private void Look()
    {
        var allocated = _allocated();
        if (_isAtRest() && allocated - _lastSeen < AllocatedAtRest && allocated - _lastCollected >= WorthCollecting)
        {
            _collect();
            _lastCollected = allocated;
        }

        _lastSeen = allocated;
        _timer.Change(Interval, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => _timer.Dispose();
}
