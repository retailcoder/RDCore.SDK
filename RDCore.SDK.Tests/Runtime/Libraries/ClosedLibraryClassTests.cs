using RDCore.SDK.Model.Symbols;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Runtime.Libraries;

namespace RDCore.Tests.Runtime.Libraries;

/// <summary>
/// A class a library's file states is closed (<see cref="ClassDescription.IsClosed"/>): read from the file, written back, refused in a format that states
/// none, kept by an export that replaces the file, and read as a class symbol that is not extensible (<see cref="SymbolProperties.Extensible"/>).
/// </summary>
[TestClass]
public sealed class ClosedLibraryClassTests
{
    private static readonly Uri Root = new("file:///c:/ws/");

    // a control that is closed, a form that says it is not, and a printer that says nothing; each has a default interface of its own. _Shared is the
    // interface of a closed class and of one that is open.
    private const string Library = """
        {
          "formatVersion": 12,
          "name": "Host",
          "classes": [
            { "name": "TextBox", "defaultInterface": "_TextBox", "isClosed": true, "members": [ { "name": "Text", "kind": "propertyGet", "type": "String" } ] },
            { "name": "Form", "defaultInterface": "_Form", "isClosed": false },
            { "name": "Printer", "defaultInterface": "_Printer" },
            { "name": "Engine", "defaultInterface": "_Shared", "isClosed": true },
            { "name": "PrivateEngine", "defaultInterface": "_Shared" }
          ]
        }
        """;

    private static ClassDescription Class(LibraryDescription library, string name) => library.Classes.Single(declared => declared.Name == name);

    private static bool IsExtensible(LibraryDescription library, string name)
        => new LibrarySymbolReader(Root, true).Read([library]).OfType<VBClassModuleSymbol>().Single(symbol => symbol.Name == name)
            .GetProperty(SymbolProperties.Extensible);

    [TestMethod]
    [DataRow("TextBox", false, DisplayName = "closed")]
    [DataRow("Form", true, DisplayName = "stated open")]
    [DataRow("Printer", true, DisplayName = "unstated")]
    [DataRow("_TextBox", false, DisplayName = "the default interface of a closed class")]
    [DataRow("_Form", true, DisplayName = "the default interface of a class stated open")]
    [DataRow("_Printer", true, DisplayName = "the default interface of a class that says nothing")]
    [DataRow("_Shared", true, DisplayName = "the default interface of a closed class and of an open one")]
    public void AClassSymbol_IsExtensible_UnlessTheLibrarySaysTheClassIsClosed(string name, bool expected)
        => Assert.AreEqual(expected, IsExtensible(LibraryJson.Read(Library), name));

    [TestMethod]
    public void TheStatement_IsWrittenWhereItIsTrue_AndReadBackTheSame()
    {
        var written = LibraryJson.Write(LibraryJson.Read(Library));

        Assert.AreEqual(2, written.Split("isClosed").Length - 1, written);
        CollectionAssert.AreEqual(new[] { "TextBox", "Engine" },
            LibraryJson.Read(written).Classes.Where(declared => declared.IsClosed).Select(declared => declared.Name).ToArray());
    }

    [TestMethod]
    [DataRow(LibraryJson.OldestFormatVersion)]
    [DataRow(11)]
    public void AFileOfAnEarlierFormat_ThatStatesNone_HasOpenClasses(int version)
    {
        var library = LibraryJson.Read($$"""{ "formatVersion": {{version}}, "name": "Old", "classes": [ { "name": "Recordset" } ] }""");

        Assert.IsFalse(Class(library, "Recordset").IsClosed);
        Assert.IsTrue(IsExtensible(library, "Recordset"));
    }

    [TestMethod]
    [DataRow(LibraryJson.OldestFormatVersion)]
    [DataRow(11)]
    public void AFileOfAnEarlierFormat_ThatStatesAClosedClass_IsRefused(int version)
    {
        var refused = Assert.ThrowsExactly<InvalidDataException>(() => LibraryJson.Read(
            $$"""{ "formatVersion": {{version}}, "name": "Old", "classes": [ { "name": "Recordset", "isClosed": true } ] }"""));

        StringAssert.Contains(refused.Message, "'Recordset'");
    }

    // a type library's export: the classes it declares, with no statement.
    private static LibraryDescription Exported(params string[] classes)
        => new() { Name = "Host", Classes = [.. classes.Select(name => new ClassDescription { Name = name })] };

    [TestMethod]
    public void AnExport_KeepsTheStatement_FromTheDescriptionItReplaces()
    {
        var kept = Exported("TextBox", "Printer", "Engine").KeepingWhatTypeLibrariesCannotState(LibraryJson.Read(Library), out var lost);

        Assert.IsTrue(Class(kept, "TextBox").IsClosed);
        Assert.IsFalse(Class(kept, "Printer").IsClosed);
        Assert.IsEmpty(lost);
    }

    [TestMethod]
    public void AnExport_NamesTheClosedClass_ItNoLongerDeclares()
    {
        _ = Exported("TextBox").KeepingWhatTypeLibrariesCannotState(LibraryJson.Read(Library), out var lost);

        CollectionAssert.AreEqual(new[] { "Engine" }, lost.ToArray());
    }
}
