using RDCore.SDK.Model.AST.Expressions;
using RDCore.SDK.Model.Symbols;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Runtime.Libraries;

namespace RDCore.Tests.Runtime.Libraries;

/// <summary>
/// The pointer width a library's symbols are read for selects the type of <c>LongPtr</c>: <c>LongLong</c> in a 64-bit environment, <c>Long</c> in a 32-bit one,
/// named <c>LongPtr</c> (MS-VBAL §2.2).
/// </summary>
[TestClass]
public sealed class LibraryPointerWidthTests
{
    private static readonly Uri Root = new("file:///c:/ws/");

    private const string Library = """
        {
          "formatVersion": 7,
          "name": "Native",
          "classes": [
            { "name": "Handle", "members": [ { "name": "Value", "kind": "propertyGet", "type": "LongPtr" } ] }
          ],
          "modules": [
            { "name": "Handles", "constants": [ { "name": "InvalidHandle", "type": "LongPtr", "value": "-1" } ] }
          ]
        }
        """;

    private static VBType ValueType(bool is64Bit)
        => new LibrarySymbolReader(Root, is64Bit).Read([LibraryJson.Read(Library)])
            .OfType<VBClassModuleSymbol>().Single(declared => declared.Name == "Handle")
            .Members.OfType<VBPropertyGetMemberSymbol>().Single().ResolvedType;

    private static VBConstantMemberSymbol Constant(bool is64Bit)
        => new LibrarySymbolReader(Root, is64Bit).Read([LibraryJson.Read(Library)]).OfType<VBConstantMemberSymbol>().Single();

    [TestMethod]
    public void ALongPtrMember_ReadFor32Bit_IsALongNamedLongPtr()
        => Assert.AreSame(VBLongType.LongPtr, ValueType(is64Bit: false));

    [TestMethod]
    public void ALongPtrMember_ReadFor64Bit_IsALongLongNamedLongPtr()
        => Assert.AreSame(VBLongLongType.LongPtr, ValueType(is64Bit: true));

    // a constant declared As LongPtr has the declared type, and its value is one of the type the alias stands for.
    [TestMethod]
    public void ALongPtrConstant_IsDeclaredLongPtr_AndHoldsAValueOfThePointersWidth()
    {
        var (narrow, wide) = (Constant(is64Bit: false), Constant(is64Bit: true));

        Assert.AreSame(VBLongType.LongPtr, narrow.ResolvedType);
        Assert.AreEqual(new VBLongValue(-1), ((LiteralExpressionNode)narrow.Value!).StaticValue);
        Assert.AreSame(VBLongLongType.LongPtr, wide.ResolvedType);
        Assert.AreEqual(new VBLongLongValue(-1L), ((LiteralExpressionNode)wide.Value!).StaticValue);
    }
}
