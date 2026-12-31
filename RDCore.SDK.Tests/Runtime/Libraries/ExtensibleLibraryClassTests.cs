using RDCore.SDK.Model.Symbols;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Runtime.Libraries;

namespace RDCore.Tests.Runtime.Libraries;

/// <summary>
/// Whether a library's class is extensible (<see cref="ClassDescription.IsExtensible"/>): read from the file, written back, refused in a format that does not
/// state it, and read as the class symbol's <see cref="SymbolProperties.Extensible"/>.
/// </summary>
[TestClass]
public sealed class ExtensibleLibraryClassTests
{
    private static readonly Uri Root = new("file:///c:/ws/");

    private const string Library = """
        {
          "formatVersion": 12,
          "name": "Host",
          "classes": [
            { "name": "Worksheet", "defaultInterface": "_Worksheet", "isExtensible": false },
            { "name": "Application", "defaultInterface": "_Application", "isExtensible": true },
            { "name": "Printer", "defaultInterface": "_Printer" }
          ]
        }
        """;

    private static bool IsExtensible(LibraryDescription library, string name)
        => new LibrarySymbolReader(Root, true).Read([library]).OfType<VBClassModuleSymbol>().Single(symbol => symbol.Name == name)
            .GetProperty(SymbolProperties.Extensible);

    [TestMethod]
    [DataRow("Worksheet", false)]
    [DataRow("_Worksheet", false)]
    [DataRow("Application", true)]
    [DataRow("_Application", true)]
    [DataRow("Printer", true, DisplayName = "a class that does not say")]
    [DataRow("_Printer", true, DisplayName = "the default interface of a class that does not say")]
    public void AClassSymbol_AndItsDefaultInterface_AreExtensible_UnlessTheLibrarySaysNot(string name, bool expected)
        => Assert.AreEqual(expected, IsExtensible(LibraryJson.Read(Library), name));

    [TestMethod]
    public void AFile_StatesItForEveryClass_ExtensibleOrNot_AndIsReadBackTheSame()
    {
        var written = LibraryJson.Write(LibraryJson.Read(Library));

        Assert.AreEqual(1, written.Split("\"isExtensible\": false").Length - 1, written);
        Assert.AreEqual(2, written.Split("\"isExtensible\": true").Length - 1, written);
        CollectionAssert.AreEqual(new[] { "Worksheet" },
            LibraryJson.Read(written).Classes.Where(declared => !declared.IsExtensible).Select(declared => declared.Name).ToArray());
    }

    [TestMethod]
    [DataRow(LibraryJson.OldestFormatVersion)]
    [DataRow(11)]
    public void AFileOfAnEarlierFormat_HasExtensibleClasses(int version)
        => Assert.IsTrue(IsExtensible(
            LibraryJson.Read($$"""{ "formatVersion": {{version}}, "name": "Old", "classes": [ { "name": "Recordset" } ] }"""), "Recordset"));

    [TestMethod]
    [DataRow(LibraryJson.OldestFormatVersion)]
    [DataRow(11)]
    public void AFileOfAnEarlierFormat_ThatStatesAClassIsNotExtensible_IsRefused(int version)
    {
        var refused = Assert.ThrowsExactly<InvalidDataException>(() => LibraryJson.Read(
            $$"""{ "formatVersion": {{version}}, "name": "Old", "classes": [ { "name": "Recordset", "isExtensible": false } ] }"""));

        StringAssert.Contains(refused.Message, "'Recordset'");
    }
}
