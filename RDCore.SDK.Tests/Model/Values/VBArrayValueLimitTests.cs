using RDCore.SDK.Model;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Intrinsic;

namespace RDCore.Tests.Model.Values;

/// <summary>
/// How many elements an array holds: as many as the offsets of their bytes, which are an <see cref="int"/>, let one block hold. No test here makes the block
/// of a large array.
/// </summary>
[TestClass]
[TestCategory("MS-VBAL 5.4.3.3 ReDim Statement")]
public sealed class VBArrayValueLimitTests
{
    // a record of so many Doubles, each 8 bytes of it.
    private static VBUserDefinedType RecordOfDoubles(int count)
    {
        const string name = "TWide";
        var uri = TestUri.TestModuleUserDefinedTypeUri(name);
        var symbol = new VBUserDefinedTypeMemberSymbol(uri, uri, name, ScopeKind.Module, SourceRange.Empty, SourceRange.Empty, AccessModifier.Public);
        return new VBUserDefinedType(symbol, [.. Enumerable.Range(1, count).Select(number => Field(name, $"F{number}", VBDoubleType.TypeInfo))]);
    }

    private static VBUserDefinedTypeFieldSymbol Field(string typeName, string name, VBType type)
    {
        var uri = TestUri.TestUserDefinedTypeMemberUri(name, typeName);
        return new VBUserDefinedTypeFieldSymbol(uri, uri, name, type, SourceRange.Empty, SourceRange.Empty, AccessModifier.Public);
    }

    [TestMethod]
    [DataRow(1, 16_777_216L, DisplayName = "of 8 bytes: the most of any record")]
    [DataRow(16, 16_777_215L, DisplayName = "of 128 bytes: 2^24 of them are 2^31 bytes")]
    [DataRow(33, 8_134_407L, DisplayName = "of 264 bytes: 2^24 of them are more than 2^32 bytes")]
    public void AnArrayOfRecords_HoldsAsManyAsTheirBytesLetOneBlockHold(int doubles, long expected)
    {
        var record = RecordOfDoubles(doubles);

        Assert.AreEqual(expected, VBArrayValue.MaximumLengthOf(record));
        Assert.IsLessThanOrEqualTo(Array.MaxLength, expected * RecordShape.Of(record).ByteSize);
    }

    // counted in 32 bits, the bytes of 2^24 records of 264 bytes are 134,217,728, a block in which two elements would share bytes.
    [TestMethod]
    [DataRow(16, DisplayName = "2^31 bytes")]
    [DataRow(33, DisplayName = "more than 2^32 bytes")]
    public void TheBlockOfMoreRecordsThanItsBytesCanCount_IsNotMade(int doubles)
    {
        var array = new VBResizableArrayValue([(1, 1 << 24)], RecordOfDoubles(doubles));

        Assert.ThrowsExactly<OverflowException>(() => array.TryGetRecordField(0, 0, RecordFieldEncoding.Double, out _));
    }

    [TestMethod]
    public void TheSizeOfAnArray_IsNeverLessThanItsBytes()
        => Assert.AreEqual(int.MaxValue, new VBResizableArrayValue([(1, 1 << 24)], RecordOfDoubles(33)).Size);

    [TestMethod]
    public void AnArrayOfMoreElementsThanAnyHolds_IsNotMadeWithAnotherLength()
    {
        Assert.ThrowsExactly<InsufficientMemoryException>(() => new VBResizableArrayValue([(0, int.MaxValue)], VBByteType.TypeInfo));
        Assert.ThrowsExactly<InsufficientMemoryException>(() => new VBResizableArrayValue([(0, 65535), (0, 65535)], VBByteType.TypeInfo));
        Assert.ThrowsExactly<InsufficientMemoryException>(() => new VBResizableArrayValue([(0, 65535), (0, 65536)], VBByteType.TypeInfo));
        Assert.AreEqual(0, new VBResizableArrayValue([(0, int.MaxValue), (5, 4)], VBByteType.TypeInfo).Length);
    }

    [TestMethod]
    public void TheLengthOfBounds_IsCountedPastWhatAnyArrayHolds()
    {
        Assert.AreEqual(100_000_001L, VBArrayValue.LengthOf([(0, 100_000_000)]));
        Assert.AreEqual(int.MaxValue + 1L, VBArrayValue.LengthOf([(0, int.MaxValue)]));
        Assert.AreEqual(int.MaxValue + 1L, VBArrayValue.LengthOf([(int.MinValue, int.MaxValue), (int.MinValue, int.MaxValue), (int.MinValue, int.MaxValue)]));
        Assert.AreEqual(0L, VBArrayValue.LengthOf([(0, int.MaxValue), (0, int.MaxValue), (5, 4)]));
    }
}
