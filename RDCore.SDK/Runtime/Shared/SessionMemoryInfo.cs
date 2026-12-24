namespace RDCore.SDK.Runtime.Shared;

/// <summary>
/// The allocation statistics of session memory: of one segment, or of all the segments of a session added up.
/// </summary>
/// <param name="ReservedSegmentBytes">The bytes reserved by the segments.</param>
/// <param name="AllocatedBytes">The bytes handed out to live allocations.</param>
/// <param name="CommittedBytes">The bytes of the segments that were handed out at some point, and have not gone back to their unused memory.</param>
/// <param name="FreeBytes">The committed bytes that are free to be handed out again.</param>
/// <param name="LargestFreeBlock">The size of the largest free block. A block is in one segment, so its size is an <see cref="int"/>.</param>
public record struct SessionMemoryInfo(
    long ReservedSegmentBytes,
    long AllocatedBytes,
    long CommittedBytes,
    long FreeBytes,
    int LargestFreeBlock)
{
    /// <summary>
    /// The reserved bytes that are not allocated.
    /// </summary>
    public readonly long AvailableBytes => ReservedSegmentBytes - AllocatedBytes;

    /// <summary>
    /// The reserved bytes that are not committed.
    /// </summary>
    public readonly long UncommittedBytes => ReservedSegmentBytes - CommittedBytes;

    /// <summary>
    /// Increments the <em>allocated bytes</em> by the specified amount.
    /// </summary>
    /// <param name="bytes">The number of bytes to be <strong>added</strong> to the current value.</param>
    /// <returns>A new <em>memory info</em> data structure representing the new value.</returns>
    public SessionMemoryInfo WithAllocated(int bytes) => this with
    {
        AllocatedBytes = AllocatedBytes + bytes,
    };

    /// <summary>
    /// Increments the <em>free bytes</em> by the specified amount.
    /// </summary>
    /// <param name="bytes">The number of bytes to be <strong>added</strong> to the current value.</param>
    /// <returns>A new <em>memory info</em> data structure representing the new value.</returns>
    public SessionMemoryInfo WithFree(int bytes) => this with
    {
        FreeBytes = FreeBytes + bytes,
    };

    /// <summary>
    /// Increments the <em>committed bytes</em> by the specified amount.
    /// </summary>
    /// <param name="bytes">The number of bytes to be <strong>added</strong> to the current value.</param>
    /// <returns>A new <em>memory info</em> data structure representing the new value.</returns>
    public SessionMemoryInfo WithCommitted(int bytes) => this with
    {
        CommittedBytes = CommittedBytes + bytes,
    };
}
