using RDCore.SDK.Runtime.Libraries;

namespace RDCore.Tests.Runtime.Libraries;

/// <summary>
/// The dispatch identifier of a library class's event (<see cref="EventDescription.DispId"/>): read from the file, written back, and refused in a format that
/// does not state it.
/// </summary>
[TestClass]
public sealed class EventDispIdTests
{
    private static string Library(int version) => $$"""
        {
          "formatVersion": {{version}},
          "name": "Host",
          "classes": [
            { "name": "Control", "events": [ { "name": "Enter", "dispId": -2147384830 }, { "name": "Zero", "dispId": 0 }, { "name": "Changed" } ] }
          ]
        }
        """;

    private static int?[] DispIds(LibraryDescription library) => [.. library.Classes.Single().Events.Select(raised => raised.DispId)];

    [TestMethod]
    public void AnEvent_StatesItsIdentifier_OrNone_AndIsReadBackTheSame()
    {
        var written = LibraryJson.Write(LibraryJson.Read(Library(13)));

        CollectionAssert.AreEqual(new int?[] { -2147384830, 0, null }, DispIds(LibraryJson.Read(written)), written);
        Assert.AreEqual(2, written.Split("\"dispId\"").Length - 1, written);
    }

    [TestMethod]
    public void AFileOfAnEarlierFormat_ThatStatesAnIdentifier_IsRefused()
    {
        var refused = Assert.ThrowsExactly<InvalidDataException>(() => LibraryJson.Read(Library(12)));

        StringAssert.Contains(refused.Message, "'Control.Enter'");
    }
}
