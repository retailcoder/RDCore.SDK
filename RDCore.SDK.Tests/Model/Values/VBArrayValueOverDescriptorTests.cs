using RDCore.SDK.Model;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Bindings;
using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Model.Values.Runtime;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Runtime.Shared;
using System.Buffers.Binary;

namespace RDCore.Tests.Model.Values;

/// <summary>
/// An array over a <c>SAFEARRAY</c> descriptor in memory (<see cref="VBArrayValue.TryOverDescriptor"/>) has the bounds the descriptor has at each access, and
/// reads and writes the elements where it says they are, through the address space alone.
/// </summary>
[TestClass]
[TestCategory("RD-VBAL §2.5 Runtime Values")]
public sealed class VBArrayValueOverDescriptorTests
{
    // where things are in the memory: the descriptor, then the bytes 1, 2, 3... of one variable and 128, 129, 130... of another.
    private const int SourceA = 128;
    private const int SourceB = 192;
    private const int MemoryLength = 256;

    // a memory of its own, at addresses no int holds, which reads and writes only what is in it and what it was not told to refuse.
    private sealed class Memory : ISessionAddressSpace
    {
        public static readonly MemoryAddress Start = new(0x7_0000_0000);

        public Memory()
        {
            for (var index = 0; index < SourceB - SourceA; index++)
            {
                Bytes[SourceA + index] = (byte)(1 + index);
                Bytes[SourceB + index] = (byte)(128 + index);
            }
        }

        public byte[] Bytes { get; } = new byte[MemoryLength];

        public Range Unreadable { get; set; } = 0..0;

        public Range Unwritable { get; set; } = 0..0;

        public bool TryReadRange(MemoryAddress address, Span<byte> destination)
        {
            if (!Has(address, destination.Length, Unreadable))
            {
                return false;
            }

            Bytes.AsSpan((int)(address.Value - Start.Value), destination.Length).CopyTo(destination);
            return true;
        }

        public bool TryWriteRange(MemoryAddress address, ReadOnlySpan<byte> source)
        {
            if (!Has(address, source.Length, Unwritable))
            {
                return false;
            }

            source.CopyTo(Bytes.AsSpan((int)(address.Value - Start.Value)));
            return true;
        }

        private static bool Has(MemoryAddress address, int length, Range refused)
        {
            var at = address.Value - Start.Value;
            return at >= 0 && at + length <= MemoryLength && (at >= refused.End.Value || at + length <= refused.Start.Value);
        }

        public string Hex(int start, int length) => Convert.ToHexString(Bytes, start, length);
    }

    private static MemoryAddress At(int offset) => Memory.Start + offset;

    // writes the descriptor of an array whose bounds are given as VBA declares them, the first dimension first.
    private static void Describe(Memory memory, int source, (int Lower, int Count)[] bounds, int elementSize = 1,
        short features = SafeArrayLayout.FadfAuto, int locks = 1)
        => SafeArrayLayout.Write(memory.Bytes, sizeof(long), new SafeArrayHeader((short)bounds.Length, features, elementSize, locks, At(source),
            [.. bounds.Select(bound => (bound.Count, bound.Lower)).Reverse()]));

    private static VBResizableArrayValue Over(Memory memory, VBType type, Func<VBTypedValue>? elementDefault = null)
    {
        Assert.IsTrue(VBArrayValue.TryOverDescriptor(memory, Memory.Start, type, sizeof(long), elementDefault, out var view));
        return view;
    }

    private static (Memory Memory, VBResizableArrayValue View) NewView(VBType type, params (int Lower, int Count)[] bounds)
    {
        var memory = new Memory();
        Describe(memory, SourceA, bounds);
        return (memory, Over(memory, type, DefaultOf(type)));
    }

    private static readonly VBUserDefinedType Block = RecordType("TBlock", ("Item", new VBFixedSizeArrayType(VBLongType.TypeInfo)));

    // Tag is three bytes, and one of padding puts Item at 4: a record is 12 bytes.
    private static readonly VBUserDefinedType Tagged = RecordType("TTagged",
        ("Tag", new VBFixedSizeArrayType(VBByteType.TypeInfo)), ("Item", new VBFixedSizeArrayType(VBLongType.TypeInfo)));

    private static VBUserDefinedType RecordType(string name, params (string Name, VBType Type)[] fields)
    {
        var uri = TestUri.TestModuleUserDefinedTypeUri(name);
        return new VBUserDefinedType(
            new VBUserDefinedTypeMemberSymbol(uri, uri, name, ScopeKind.Module, SourceRange.Empty, SourceRange.Empty, AccessModifier.Public),
            [.. fields.Select(field =>
            {
                var fieldUri = TestUri.TestUserDefinedTypeMemberUri(field.Name, name);
                return new VBUserDefinedTypeFieldSymbol(fieldUri, fieldUri, field.Name, field.Type, SourceRange.Empty, SourceRange.Empty,
                    AccessModifier.Public);
            })]);
    }

    private static VBUserDefinedTypeValue NewRecord(VBUserDefinedType type, params VBTypedValue[] fields)
    {
        var record = new VBUserDefinedTypeValue(type);
        for (var index = 0; index < fields.Length; index++)
        {
            Assert.IsTrue(record.TrySetFieldAt(index, fields[index]));
        }

        return record;
    }

    // Item(0 To 3) As Long
    private static VBUserDefinedTypeValue NewBlock() => NewRecord(Block, new VBFixedSizeArrayValue([(0, 3)], VBLongType.TypeInfo));

    // Tag(0 To 2) As Byte, Item(1 To 2) As Long
    private static VBUserDefinedTypeValue NewTagged()
        => NewRecord(Tagged, new VBFixedSizeArrayValue([(0, 2)], VBByteType.TypeInfo), new VBFixedSizeArrayValue([(1, 2)], VBLongType.TypeInfo));

    private static Func<VBTypedValue>? DefaultOf(VBType type)
        => ReferenceEquals(type, Block) ? NewBlock : ReferenceEquals(type, Tagged) ? NewTagged : null;

    private static VBUserDefinedTypeValue RecordIn(IBindingHandle? cell)
        => ((VBRuntimeValue<VBRuntimeUserDefinedTypeValue>)cell!.Value).StoredValue.UserDefinedType;

    private static VBArrayValue Field(VBUserDefinedTypeValue record, int index) => (VBArrayValue)record.StoredFieldAt(index)!;

    private static string Text(VBArrayValue array) => string.Join(" ", Enumerable.Range(0, array.Length).Select(index => array.ElementAt(index) switch
    {
        VBUserDefinedTypeValue record => $"[{string.Join(" | ", Enumerable.Range(0, record.FieldCount).Select(field => Text(Field(record, field))))}]",
        var value => $"{value!.RuntimeValue.BoxedValue:X}",
    }));

    private static VBRuntimeValue<int> Long(int value) => new(value);

    // observed in Excel: the array is the bytes of the other variable.
    [TestMethod]
    public void AView_ReadsAndWritesTheBytesTheDescriptorPointsTo()
    {
        var (memory, view) = NewView(VBByteType.TypeInfo, (0, 16));

        Assert.IsInstanceOfType<VBResizableByteArrayValue>(view);
        Assert.IsTrue(view.IsDescriptorView);
        Assert.AreEqual("(0 To 15)", view.Bounds);
        Assert.AreEqual("1 2 3 4 5 6 7 8 9 A B C D E F 10", Text(view));

        Assert.IsTrue(view.TryWriteElementAt(view.IndexOf([0]), RecordFieldEncoding.Byte, 0xAA, 0));
        ((IKnowledgeBinding)view.CellAt(15)!).Store(new VBRuntimeValue<byte>(0xBB), isKnown: true);

        Assert.AreEqual("AA02030405060708090A0B0C0D0E0FBB11", memory.Hex(SourceA, 17));
        Assert.IsTrue(view.TryReadElementAt(15, RecordFieldEncoding.Byte, out var last, out _));
        Assert.AreEqual(0xBB, last);
    }

    // observed in Excel: pvData, then cElements, written in the descriptor.
    [TestMethod]
    public void AWriteToTheDescriptor_IsSeenByTheNextAccess()
    {
        var (memory, view) = NewView(VBByteType.TypeInfo, (0, 4));
        Assert.AreEqual("1 2 3 4", Text(view));

        Describe(memory, SourceB, [(0, 4)]);
        Assert.AreEqual("80 81 82 83", Text(view));

        Describe(memory, SourceB, [(0, 8)]);
        Assert.AreEqual("(0 To 7)", view.Bounds);
        Assert.AreEqual(0x87, (int)(byte)view[7]!.RuntimeValue.BoxedValue!);
        Assert.AreEqual(-1, view.IndexOf([8]));
    }

    // observed in Excel: the Byte view with cbElements 4, and where the write to the Long view with cbElements 1 lands. What that Long view reads is RD-VBA's
    // own choice, the element the write goes to: given to Hex$, its second element is 5040302 in Excel, one byte after the first.
    [TestMethod]
    public void AnElement_IsAsWideAsItsDeclaredType_WhateverTheDescriptorSays()
    {
        var memory = new Memory();
        Describe(memory, SourceA, [(0, 4)], elementSize: 4);
        Assert.AreEqual("1 2 3 4", Text(Over(memory, VBByteType.TypeInfo)));

        Describe(memory, SourceA, [(0, 2)], elementSize: 1);
        var longs = Over(memory, VBLongType.TypeInfo);
        Assert.AreEqual("4030201 8070605", Text(longs));

        Assert.IsTrue(longs.TrySetElementAt(1, new ValueBindingHandle(Long(0x11223344))));
        Assert.AreEqual("010203044433221109", memory.Hex(SourceA, 9));
    }

    // observed in Excel: 4, 9 and 0 are error 9.
    [TestMethod]
    public void TheLowerBound_IsTheDescriptors()
    {
        var (_, view) = NewView(VBByteType.TypeInfo, (5, 4));

        Assert.AreEqual("(5 To 8)", view.Bounds);
        CollectionAssert.AreEqual(new[] { 0, 3, -1, -1, -1 }, new[] { 5, 8, 4, 9, 0 }.Select(at => view.IndexOf([at])).ToArray());
        Assert.IsNull(view[4]);
    }

    // a descriptor lists the last dimension first. The second row's is more bytes than are read on the stack.
    [TestMethod]
    public void TheFirstSubscript_VariesFastest()
    {
        var (_, two) = NewView(VBByteType.TypeInfo, (1, 2), (5, 3));
        var (_, five) = NewView(VBByteType.TypeInfo, (1, 2), (0, 1), (0, 1), (0, 1), (5, 3));

        Assert.AreEqual("(1 To 2, 5 To 7)", two.Bounds);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 5, -1, -1, -1 },
            new int[][] { [1, 5], [2, 5], [1, 6], [2, 7], [3, 5], [1, 8], [1] }.Select(at => two.IndexOf(at)).ToArray());
        Assert.AreEqual("(1 To 2, 0 To 0, 0 To 0, 0 To 0, 5 To 7)", five.Bounds);
        Assert.AreEqual((6, 3), (five.Length, five.IndexOf([2, 0, 0, 0, 6])));
    }

    [TestMethod]
    [DataRow("pvData is 0", "()")]
    [DataRow("cDims is 0", "()")]
    [DataRow("cElements is negative", "()")]
    [DataRow("the descriptor cannot be read", "()")]
    [DataRow("cElements is 0", "(0 To -1)")]
    public void AView_HasNoElement_WhileItsDescriptorGivesNone(string why, string bounds)
    {
        var (memory, view) = NewView(VBLongType.TypeInfo, (0, 4));
        var descriptor = memory.Bytes.AsSpan(0, SafeArrayLayout.SizeFor(1, sizeof(long)));
        switch (why)
        {
            case "pvData is 0":
                descriptor[SafeArrayLayout.DataOffset(sizeof(long))..SafeArrayLayout.BoundsOffset(sizeof(long))].Clear();
                break;
            case "cDims is 0":
                descriptor[..2].Clear();
                break;
            case "the descriptor cannot be read":
                memory.Unreadable = 0..1;
                break;
            default:
                BinaryPrimitives.WriteInt32LittleEndian(descriptor[SafeArrayLayout.BoundsOffset(sizeof(long))..], why == "cElements is 0" ? 0 : -1);
                break;
        }

        Assert.AreEqual((0, bounds), (view.Length, view.Bounds));
        Assert.AreEqual(-1, view.IndexOf([0]));
        Assert.IsNull(view.CellAt(0));
        Assert.IsFalse(view.TryReadElementAt(0, RecordFieldEncoding.Int32, out _, out _));
        Assert.IsFalse(view.TryWriteElementAt(0, RecordFieldEncoding.Int32, 1, 0));
        Assert.IsFalse(view.TryGetElementAddress(0, out _));

        memory.Unreadable = 0..0;
        Describe(memory, SourceA, [(0, 4)]);
        Assert.AreEqual((4, 3), (view.Length, view.IndexOf([3])), "the descriptor is read again");
    }

    // a program can write any count, and the elements past the memory there is are not read.
    [TestMethod]
    public void ACountOfMoreElementsThanThereIsMemoryFor_IsTheArraysLength()
    {
        var (_, bytes) = NewView(VBByteType.TypeInfo, (0, int.MaxValue), (0, int.MaxValue));
        var (_, longs) = NewView(VBLongType.TypeInfo, (0, 1 << 30));

        Assert.AreEqual(int.MaxValue, bytes.Length);
        Assert.AreEqual((3, -1, -1), (bytes.IndexOf([3, 0]), bytes.IndexOf([0, 1]), bytes.IndexOf([int.MaxValue - 1, int.MaxValue - 1])));
        Assert.IsTrue(longs.TryGetElementAddress((1 << 30) - 1, out var last));
        Assert.AreEqual(At(SourceA) + (4L << 30) - 4L, last);
        Assert.IsFalse(longs.TryReadElementAt((1 << 30) - 1, RecordFieldEncoding.Int32, out _, out _));
        Assert.IsFalse(longs.TryDataCopy(out _));
        Assert.ThrowsExactly<InsufficientMemoryException>(() => longs.TryLetFrom(NewView(VBLongType.TypeInfo, (0, 1 << 30)).View));
    }

    // 16 bytes a record: the third Long of the second one is at byte 24.
    [TestMethod]
    public void AFieldOfARecordElement_IsReadAndWrittenWhereTheRecordIs()
    {
        var (memory, view) = NewView(Block, (0, 2));
        Assert.AreEqual("[4030201 8070605 C0B0A09 100F0E0D] [14131211 18171615 1C1B1A19 201F1E1D]", Text(view));

        Assert.IsTrue(Field(RecordIn(view.CellAt(view.IndexOf([1]))), 0).TryWriteElementAt(2, RecordFieldEncoding.Int32, 0x55667788, 0));

        Assert.AreEqual("1718" + "88776655" + "1D", memory.Hex(SourceA + 22, 7));
        Assert.AreEqual(0x55667788, (int)Field((VBUserDefinedTypeValue)view.ElementAt(1)!, 0)[2]!.RuntimeValue.BoxedValue!);
    }

    [TestMethod]
    public void ARecordElement_IsLaidOutAsVbaDoes_WithItsPadding()
    {
        var (memory, view) = NewView(Tagged, (0, 2));
        Assert.AreEqual("[1 2 3 | 8070605 C0B0A09] [D E F | 14131211 18171615]", Text(view));

        var second = RecordIn(view.CellAt(1));
        Assert.AreEqual("(1 To 2)", Field(second, 1).Bounds);
        Assert.IsTrue(Field(second, 1).TryGetElementAddress(1, out var address));
        Assert.AreEqual(At(SourceA + 12 + 4 + 4), address);
        Assert.IsFalse(Field(second, 1).IsDescriptorView);

        view.ResetElements();
        Assert.AreEqual("000000" + "04" + "0000000000000000" + "000000" + "10" + "0000000000000000" + "19", memory.Hex(SourceA, 25));
    }

    [TestMethod]
    public void AWholeRecord_IsLetInAndOut_AndTheCopySharesNothing()
    {
        var (memory, view) = NewView(Tagged, (0, 2));
        var record = NewTagged();
        Assert.IsTrue(record.TryLetFrom(RecordIn(view.CellAt(1))));
        Assert.AreEqual("D E F", Text(Field(record, 0)));

        Assert.IsTrue(RecordIn(view.CellAt(0)).TryLetFrom(record));
        Assert.AreEqual("0D0E0F" + "04" + "1112131415161718", memory.Hex(SourceA, 12));

        var copy = view.DataCopy();
        view.ResetElements();
        Assert.IsFalse(copy.IsDescriptorView);
        Assert.AreEqual("[D E F | 14131211 18171615] [D E F | 14131211 18171615]", Text(copy));
        Assert.IsTrue(view.TryLetFrom(copy));
        Assert.AreEqual(Text(copy), Text(view));
    }

    // String and Variant elements, and records with a field that is not a fixed-size array of numbers or whose arrays have no bounds.
    [TestMethod]
    public void AnElementTypeAViewCannotHold_IsRefused()
    {
        var longs = new VBFixedSizeArrayType(VBLongType.TypeInfo);
        var mixed = RecordType("TMixed", ("Item", longs), ("Count", VBLongType.TypeInfo));
        var texts = RecordType("TTexts", ("Text", new VBFixedSizeArrayType(VBStringType.TypeInfo)));
        (VBType Type, Func<VBTypedValue>? Default)[] refused =
        [
            (VBStringType.TypeInfo, null),
            (VBVariantType.TypeInfo, null),
            (mixed, () => NewRecord(mixed, new VBFixedSizeArrayValue([(0, 3)], VBLongType.TypeInfo))),
            (texts, () => NewRecord(texts, new VBFixedSizeArrayValue([(0, 3)], VBStringType.TypeInfo))),
            (Block, null),
            (Block, () => new VBUserDefinedTypeValue(Block)),
        ];

        foreach (var (type, start) in refused)
        {
            Assert.IsFalse(VBArrayValue.TryOverDescriptor(new Memory(), Memory.Start, type, sizeof(long), start, out var view), $"{type}");
            Assert.IsNull(view);
        }

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => VBArrayValue.TryOverDescriptor(new Memory(), Memory.Start, VBByteType.TypeInfo, 5, null, out _));
    }

    [TestMethod]
    public void With4BytePointers_TheDescriptorIsTheOneOfA32BitProgram()
    {
        var space = new LowMemory();
        SafeArrayLayout.Write(space.Bytes, sizeof(int), new SafeArrayHeader(1, 0, 4, 0, new MemoryAddress(0xF000_0020), [(2, 3)]));
        space.Bytes[0x24] = 7;

        Assert.IsTrue(VBArrayValue.TryOverDescriptor(space, new MemoryAddress(0xF000_0000), VBLongType.TypeInfo, sizeof(int), null, out var view));

        Assert.AreEqual(("(3 To 4)", "0 7"), (view.Bounds, Text(view)));
    }

    // memory above the addresses an int holds, which a 4-byte pointer gives as an unsigned number.
    private sealed class LowMemory : ISessionAddressSpace
    {
        public byte[] Bytes { get; } = new byte[64];

        public bool TryReadRange(MemoryAddress address, Span<byte> destination)
            => Bytes.AsSpan((int)(address.Value - 0xF000_0000), destination.Length).TryCopyTo(destination);

        public bool TryWriteRange(MemoryAddress address, ReadOnlySpan<byte> source) => throw new NotSupportedException();
    }

    public static IEnumerable<object[]> ElementTypes => [["Long"], ["TBlock"]];

    private static VBType TypeOf(string name) => name == "Long" ? VBLongType.TypeInfo : Block;

    // the second element is refused: nothing answers with zeros, and no member says that it did what it did not do.
    [TestMethod]
    [DynamicData(nameof(ElementTypes))]
    public void ElementsThatCannotBeRead_AreAnError(string elementType)
    {
        var type = TypeOf(elementType);
        var (memory, view) = NewView(type, (0, 2));
        var second = type is VBUserDefinedType ? 16 : 4;
        var other = view.DataCopy();
        memory.Unreadable = (SourceA + second)..(SourceA + second + 1);

        Assert.ThrowsExactly<AccessViolationException>(() => Text(view));
        Assert.ThrowsExactly<AccessViolationException>(() => view.DataCopy());
        Assert.ThrowsExactly<AccessViolationException>(() => view.TryDataCopy(out _));
        Assert.ThrowsExactly<AccessViolationException>(() => other.TryLetFrom(view));
        Assert.ThrowsExactly<AccessViolationException>(() => new VBResizableArrayValue([(0, 3)], type, DefaultOf(type)).TryPreserveFrom(view));
        if (type is not VBUserDefinedType)
        {
            Assert.IsTrue(view.TryReadElementAt(0, RecordFieldEncoding.Int32, out _, out _));
            Assert.IsFalse(view.TryReadElementAt(1, RecordFieldEncoding.Int32, out _, out _));
            Assert.IsFalse(view.TryCopyElementBytesTo(new byte[8]));
        }

        // a ReDim Preserve reads the elements it keeps, and no other.
        var kept = new VBResizableArrayValue([(0, 0)], type, DefaultOf(type));
        Assert.IsTrue(kept.TryPreserveFrom(view));
        Assert.AreEqual(Text(other).Split(type is VBUserDefinedType ? "] " : " ")[0].TrimEnd(']'), Text(kept).TrimEnd(']'));
    }

    [TestMethod]
    [DynamicData(nameof(ElementTypes))]
    public void ElementsThatCannotBeWritten_AreAnError(string elementType)
    {
        var type = TypeOf(elementType);
        var (memory, view) = NewView(type, (0, 2));
        var second = type is VBUserDefinedType ? 16 : 4;
        var ordinary = view.DataCopy();
        memory.Unwritable = (SourceA + second)..(SourceA + second + 1);

        Assert.ThrowsExactly<AccessViolationException>(() => view.TrySetElementAt(1, ordinary.CellAt(0)!));
        Assert.ThrowsExactly<AccessViolationException>(() => view.TryLetElementAt(1, ordinary.ElementAt(0)! with { Handle = ordinary.CellAt(0)! }));
        Assert.ThrowsExactly<AccessViolationException>(() => view.TryLetFrom(ordinary));
        Assert.ThrowsExactly<AccessViolationException>(() => view.ResetElements());
        if (type is not VBUserDefinedType)
        {
            Assert.IsFalse(view.TryWriteElementAt(1, RecordFieldEncoding.Int32, 1, 0));
            Assert.IsFalse(view.TryLetElementBytesFrom(new byte[8]));
            Assert.ThrowsExactly<AccessViolationException>(() => ((IKnowledgeBinding)view.CellAt(1)!).Store(Long(1), isKnown: true));
        }

        Assert.AreEqual(Text(ordinary).Split(' ')[^1], Text(view).Split(' ')[^1]);
    }

    // a ByRef parameter given an element is bound to its cell.
    [TestMethod]
    [DynamicData(nameof(ElementTypes))]
    public void ACell_StaysAtTheAddressItsElementHad_AndIsTheArraysWhileItIsThere(string elementType)
    {
        var type = TypeOf(elementType);
        var (memory, view) = NewView(type, (0, 2));
        var cell = view.CellAt(1)!;
        string Held() => cell is AddressSpaceCell scalar ? $"{scalar.Value.BoxedValue:X}" : Text(Field(RecordIn(cell), 0)).Split(' ')[0];
        var expected = type is VBUserDefinedType ? "14131211" : "8070605";
        Assert.AreEqual(expected, Held());
        Assert.IsTrue(view.IsCellOfAnElement(cell));
        Assert.IsTrue(view.IsCellOfAnElement(view.CellAt(0)!));

        Describe(memory, SourceA, [(0, 1)]);
        Assert.IsFalse(view.IsCellOfAnElement(cell), "past the last element");

        Describe(memory, SourceA + 1, [(0, 2)]);
        Assert.IsFalse(view.IsCellOfAnElement(cell), "between two elements");

        Describe(memory, SourceB, [(0, 2)]);
        Assert.IsFalse(view.IsCellOfAnElement(cell), "before the first element");
        Assert.AreEqual(expected, Held());
    }

    [TestMethod]
    public void ACellOfSomethingElse_IsNotTheArrays()
    {
        var (memory, blocks) = NewView(Block, (0, 2));
        var longs = Over(memory, VBLongType.TypeInfo);
        var item = Field(RecordIn(blocks.CellAt(0)), 0).CellAt(0)!;

        Assert.IsTrue(longs.IsCellOfAnElement(item), "a Long at the address of the first element");
        Assert.IsFalse(blocks.IsCellOfAnElement(item));
        Assert.IsFalse(longs.IsCellOfAnElement(blocks.CellAt(0)!));
        Assert.IsFalse(longs.IsCellOfAnElement(NewView(VBLongType.TypeInfo, (0, 2)).View.CellAt(0)!), "the same address of another memory");
        Assert.IsFalse(blocks.IsCellOfAnElement(NewView(Block, (0, 2)).View.CellAt(0)!), "the same address of another memory");
        Assert.IsFalse(blocks.IsCellOfAnElement(blocks.DataCopy().CellAt(0)!));
    }

    [TestMethod]
    public void TheDescriptor_IsReadAsItIsNow()
    {
        var (memory, view) = NewView(VBLongType.TypeInfo, (0, 2));
        Describe(memory, SourceB, [(1, 2), (5, 3)], elementSize: 9, features: SafeArrayLayout.FadfFixedSize, locks: 3);

        Assert.IsTrue((view with { }).TryGetDescriptor(out var address, out var header));

        Assert.AreEqual((Memory.Start, 2, SafeArrayLayout.FadfFixedSize, 9, 3, At(SourceB)),
            (address, (int)header.Dims, header.Features, header.ElementSize, header.Locks, header.Data));
        CollectionAssert.AreEqual(new[] { (3, 5), (2, 1) }, header.Bounds.ToArray());

        memory.Unreadable = 0..1;
        Assert.IsFalse(view.TryGetDescriptor(out address, out _));
        Assert.AreEqual(Memory.Start, address, "where the descriptor would be is still known");
    }

    [TestMethod]
    public void AnArrayThatHoldsItsElements_HasNoDescriptorAndNoAddress()
    {
        var array = new VBResizableArrayValue([(0, 3)], VBLongType.TypeInfo);

        Assert.IsFalse(array.IsDescriptorView);
        Assert.IsFalse(array.TryGetDescriptor(out var descriptor, out _));
        Assert.IsFalse(array.TryGetElementAddress(0, out var element));
        Assert.AreEqual((MemoryAddress.Zero, MemoryAddress.Zero), (descriptor, element));
    }

    [TestMethod]
    public void AnElementOfOneDimension_IsReadAndWritten_WithNothingAllocated()
    {
        var (_, view) = NewView(VBLongType.TypeInfo, (0, 4));
        void Increment()
        {
            var index = view.IndexOf([2]);
            _ = view.TryReadElementAt(index, RecordFieldEncoding.Int32, out var value, out _);
            _ = view.TryWriteElementAt(index, RecordFieldEncoding.Int32, value + 1, 0);
        }

        Increment();
        var start = GC.GetAllocatedBytesForCurrentThread();
        Increment();

        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - start);
        Assert.AreEqual(0x0C0B0A0B, (int)view[2]!.RuntimeValue.BoxedValue!);
    }
}
