using RDCore.SDK.Platform.Protocol;
using RDCore.SDK.Runtime.Shared;

namespace RDCore.Tests.Runtime;

/// <summary>
/// The totals of a session's segments, which add up to more bytes than an <see cref="int"/> holds, and their projection onto the wire.
/// </summary>
[TestClass]
public sealed class SessionMemoryInfoTests
{
    [TestMethod]
    public void TotalsPastAnInt_AreKept()
    {
        var info = new SessionMemoryInfo(6_000_000_000L, 2_500_000_000L, 2_800_000_000L, 2_200_000_000L, 0);

        Assert.AreEqual((3_500_000_000L, 3_200_000_000L), (info.AvailableBytes, info.UncommittedBytes));
        Assert.AreEqual(4_500_000_000L, info.WithAllocated(2_000_000_000).AllocatedBytes);
        Assert.AreEqual(4_800_000_000L, info.WithCommitted(2_000_000_000).CommittedBytes);
        Assert.AreEqual(4_200_000_000L, info.WithFree(2_000_000_000).FreeBytes);
    }

    [TestMethod]
    public void AStatus_HasTheLargestInt_ForATotalPastIt()
    {
        var status = new SessionMemoryInfo(9_000_000_000L, 3_000_000_000L, 4_000_000_000L, 5_000_000_000L, 8).ToStatus();

        Assert.AreEqual((int.MaxValue, int.MaxValue, int.MaxValue), (status.ReservedBytes, status.AvailableBytes, status.AllocatedBytes));
        Assert.AreEqual((int.MaxValue, int.MaxValue, 8), (status.CommittedBytes, status.FreeBytes, status.LargestFreeBlock));
    }

    [TestMethod]
    public void AStatus_HasTheTotals_ThatAnIntHolds()
    {
        var status = new SessionMemoryInfo(100, 30, 40, 10, 8).ToStatus();

        Assert.AreEqual((100, 70, 30), (status.ReservedBytes, status.AvailableBytes, status.AllocatedBytes));
        Assert.AreEqual((40, 10, 8), (status.CommittedBytes, status.FreeBytes, status.LargestFreeBlock));
    }
}
