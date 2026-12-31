using RDCore.SDK.Client;
using RDCore.SDK.Server.Services;

namespace RDCore.Tests.Server;

/// <summary>
/// When a server gives its unused memory back (<see cref="IdleCollection"/>).
/// </summary>
[TestClass]
public sealed class IdleCollectionTests
{
    // a look at the server for each step: a number is the MB it allocated before it, and "busy" one that finds it running a request, with nothing allocated.
    [TestMethod]
    [DataRow("100 0", 1, DisplayName = "work, then an idle interval")]
    [DataRow("100 0 0 0", 1, DisplayName = "once an idle period")]
    [DataRow("100 5 5 5", 0, DisplayName = "work that no request waits for goes on")]
    [DataRow("100 busy busy", 0, DisplayName = "a request runs, and allocates nothing")]
    [DataRow("100 busy 0", 1, DisplayName = "and is over")]
    [DataRow("10 0", 0, DisplayName = "too little work to be worth it")]
    [DataRow("100 0 10 0", 1, DisplayName = "too little since the last collection")]
    [DataRow("100 0 10 0 30 0", 2, DisplayName = "enough since the last collection, a little at a time")]
    public void AServer_CollectsOnce_WhenItIsIdleAfterItWorked(string steps, int expected)
    {
        var (allocated, busy, collections) = (0L, false, 0);
        var clock = new ManualClock();
        using var idle = new IdleCollection(() => !busy, () => 0, () => allocated, () => collections++, clock);

        foreach (var step in steps.Split(' '))
        {
            busy = step == "busy";
            allocated += busy ? 0 : long.Parse(step, System.Globalization.CultureInfo.InvariantCulture) << 20;
            clock.Advance(IdleCollection.Interval);
        }

        Assert.AreEqual(expected, collections);
    }

    [TestMethod]
    [DataRow(IdleCollection.LargestHeapCollected, 1, DisplayName = "the largest heap collected")]
    [DataRow(IdleCollection.LargestHeapCollected + 1, 0, DisplayName = "a larger one")]
    public void AServer_DoesNotStopToCollectAHeapTooLarge(long heap, int expected)
    {
        var (allocated, collections) = (IdleCollection.WorthCollecting, 0);
        var clock = new ManualClock();
        using var idle = new IdleCollection(() => true, () => heap, () => allocated, () => collections++, clock);

        clock.Advance(IdleCollection.Interval);
        clock.Advance(IdleCollection.Interval);

        Assert.AreEqual(expected, collections);
    }

    [TestMethod]
    public void AServerThatEnded_LooksNoMore()
    {
        var clock = new ManualClock();

        new IdleCollection(() => true, () => 0, () => 0, () => { }, clock).Dispose();

        Assert.AreEqual(0, clock.Pending);
    }

    [TestMethod]
    [DataRow(CoreServerComponent.LanguageServer, true)]
    [DataRow(CoreServerComponent.EnvironmentHost, true)]
    [DataRow(CoreServerComponent.Extension, true)]
    [DataRow(CoreServerComponent.ExternalHost, false)]
    public void EveryServerCollects_ButAnExternalHost(CoreServerComponent component, bool on) => Assert.AreEqual(on, IdleCollection.IsOnFor(component));
}
