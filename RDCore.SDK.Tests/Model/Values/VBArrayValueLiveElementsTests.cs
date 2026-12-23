using NSubstitute;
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
using System.Collections.Immutable;

namespace RDCore.Tests.Model.Values;

/// <summary>
/// An array whose bounds and elements are elsewhere (<see cref="LiveElements"/>) answers as an ordinary array of the same bounds and data does, reads and
/// writes the elements where they are, and has the bounds they have at each access.
/// </summary>
[TestClass]
[TestCategory("RD-VBAL §2.5 Runtime Values")]
public sealed class VBArrayValueLiveElementsTests
{
    private const int Before = 2;
    private const int MemoryLength = 12;

    // the bounds of the arrays compared: six elements, in two dimensions with a lower bound that is not 0.
    private static readonly (int, int)[] Bounds = [(1, 2), (5, 7)];

    // Type TBlock: Item(0 To 3) As Long: a record of a fixed-size array alone.
    private static readonly VBUserDefinedType Block = BlockType();

    private static VBUserDefinedType BlockType()
    {
        const string name = "TBlock";
        var uri = TestUri.TestModuleUserDefinedTypeUri(name);
        var field = TestUri.TestUserDefinedTypeMemberUri("Item", name);
        return new VBUserDefinedType(
            new VBUserDefinedTypeMemberSymbol(uri, uri, name, ScopeKind.Module, SourceRange.Empty, SourceRange.Empty, AccessModifier.Public),
            [new VBUserDefinedTypeFieldSymbol(field, field, "Item", new VBFixedSizeArrayType(VBLongType.TypeInfo), SourceRange.Empty, SourceRange.Empty,
                AccessModifier.Public)]);
    }

    private static VBUserDefinedTypeValue NewBlock()
    {
        var block = new VBUserDefinedTypeValue(Block);
        Assert.IsTrue(block.TrySetFieldAt(0, new VBFixedSizeArrayValue([(0, 3)], VBLongType.TypeInfo)));
        return block;
    }

    public static IEnumerable<object[]> ItemTypes => [["Byte"], ["Long"], ["Double"], ["Boolean"], ["TBlock"]];

    public static IEnumerable<object[]> FixedWidthTypes => ItemTypes.SkipLast(1);

    private static VBType TypeOf(string name) => name switch
    {
        "Byte" => VBByteType.TypeInfo,
        "Long" => VBLongType.TypeInfo,
        "Double" => VBDoubleType.TypeInfo,
        "Boolean" => VBBooleanType.TypeInfo,
        _ => Block,
    };

    private static Func<VBTypedValue>? DefaultOf(VBType type) => type is VBUserDefinedType ? NewBlock : null;

    // the elements of an array of its own, from the third one on, as those of a SAFEARRAY are some of the bytes of a variable.
    private sealed class Elsewhere(VBType type) : LiveElements
    {
        public VBFixedSizeArrayValue Memory { get; } = Filled(new VBFixedSizeArrayValue([(0, MemoryLength - 1)], type, DefaultOf(type)), 1);

        public (int Lower, int Upper)[] Now { get; set; } = Bounds;

        public override ImmutableArray<VBArrayValue.VBArrayDimension> Dimensions => [.. Now.Select(of => new VBArrayValue.VBArrayDimension(of.Lower, of.Upper))];

        public override int Length => Now.Length == 0 ? 0 : Now.Aggregate(1, (total, of) => total * (of.Upper - of.Lower + 1));

        public override Func<VBTypedValue>? ElementDefault => DefaultOf(type);

        public override int IndexOf(ReadOnlySpan<int> subscripts) => new VBFixedSizeArrayValue(Now, VBByteType.TypeInfo).IndexOf(subscripts);

        public override bool TryReadBytes(int flatIndex, Span<byte> destination)
        {
            Bytes().AsSpan(At(flatIndex, destination.Length), destination.Length).CopyTo(destination);
            return true;
        }

        public override bool TryWriteBytes(int flatIndex, ReadOnlySpan<byte> source)
        {
            var bytes = Bytes();
            source.CopyTo(bytes.AsSpan(At(flatIndex, source.Length)));
            return Memory.TryLetElementBytesFrom(bytes);
        }

        public override IBindingHandle? CellAt(int flatIndex) => (uint)flatIndex < (uint)Length ? Memory.CellAt(Before + flatIndex) : null;

        public override bool IsCellOf(IBindingHandle handle) => Memory.IsCellOfAnElement(handle);

        private int Width => RecordShape.WidthOf(Memory.ElementEncoding);

        // an array asks for elements it has, and no others.
        private int At(int flatIndex, int bytes)
        {
            Assert.IsTrue(flatIndex >= 0 && bytes % Width == 0 && flatIndex + bytes / Width <= Length, $"{bytes} bytes from element {flatIndex}");
            return (Before + flatIndex) * Width;
        }

        private byte[] Bytes()
        {
            var bytes = new byte[MemoryLength * Width];
            Assert.IsTrue(Memory.TryCopyElementBytesTo(bytes));
            return bytes;
        }
    }

    private sealed record class LiveArray : VBArrayValue
    {
        public LiveArray(LiveElements live, VBType itemType) : base(live, itemType) { }
    }

    private static (Elsewhere Elements, LiveArray Live) NewLive(VBType type)
    {
        var elements = new Elsewhere(type);
        return (elements, new LiveArray(elements, type));
    }

    // an ordinary array that holds what a live one of the same type does.
    private static VBFixedSizeArrayValue NewOrdinary(VBType type) => Filled(new VBFixedSizeArrayValue(Bounds, type, DefaultOf(type)), 1 + Before);

    private static T Filled<T>(T array, int first) where T : VBArrayValue
    {
        for (var index = 0; index < array.Length; index++)
        {
            Assert.IsTrue(array.TrySetElementAt(index, Holding(array.ItemType, first + index)));
        }

        return array;
    }

    // a cell that holds the nth value of a type, each different from the one before.
    private static ValueBindingHandle Holding(VBType type, int n) => new(type switch
    {
        VBByteType => new VBByteValue((byte)n).RuntimeValue,
        VBLongType => new VBLongValue(n * -70000).RuntimeValue,
        VBDoubleType => new VBDoubleValue(n + 0.25).RuntimeValue,
        VBBooleanType => new VBBooleanValue(n % 2 == 1).RuntimeValue,
        _ => new VBRuntimeValue<VBRuntimeUserDefinedTypeValue>(new VBRuntimeUserDefinedTypeValue(BlockOf(n))),
    });

    private static VBUserDefinedTypeValue BlockOf(int n)
    {
        var block = NewBlock();
        for (var item = 0; item < 4; item++)
        {
            Assert.IsTrue(((VBArrayValue)block.StoredFieldAt(0)!).TryWriteElementAt(item, RecordFieldEncoding.Int32, n * 100 + item, 0));
        }

        return block;
    }

    private static string Text(VBTypedValue? value) => value switch
    {
        null => "none",
        VBUserDefinedTypeValue record => Contents((VBArrayValue)record.FieldAt(0)!),
        _ => $"{value.RuntimeValue.BoxedValue}",
    };

    private static string Text(IBindingHandle? cell) => cell switch
    {
        null => "none",
        { Value: VBRuntimeValue<VBRuntimeUserDefinedTypeValue> record } => Text(record.StoredValue.UserDefinedType),
        _ => $"{cell.Value.BoxedValue}",
    };

    private static string Contents(VBArrayValue array) => $"[{string.Join("; ", Enumerable.Range(0, array.Length).Select(index => Text(array.ElementAt(index))))}]";

    private static byte[]? Bytes(VBArrayValue array, int count)
    {
        var bytes = new byte[count];
        return array.TryCopyElementBytesTo(bytes) ? bytes : null;
    }

    // what every member that reads the array answers, a line each.
    private static IEnumerable<string> Answers(VBArrayValue array)
    {
        yield return $"Length {array.Length}, Rank {array.Rank}, IsInitialized {array.IsInitialized}, Size {array.Size}, {array.ElementEncoding}";
        yield return $"Bounds {array.Bounds} {string.Join(",", array.Dimensions)}";
        yield return $"Subscripts {string.Join(" ", array.Subscripts().Select(at => string.Join(",", at)))}";
        foreach (int[] at in (int[][])[[1, 5], [2, 5], [1, 7], [2, 7], [0, 5], [3, 5], [1, 4], [1, 8], [1], [1, 5, 1], []])
        {
            yield return $"at {string.Join(",", at)}: {array.IndexOf(at)} {Text(array[at])} {Text(array.GetElementHandle(at))}";
        }

        for (var index = -1; index <= 6; index++)
        {
            var isRead = array.TryReadElementAt(index, array.ElementEncoding, out var integral, out var floating);
            var isReadAsAnother = array.TryReadElementAt(index, RecordFieldEncoding.Currency, out var other, out _);
            yield return $"at {index}: {Text(array.ElementAt(index))} {Text(array.CellAt(index))} {isRead} {integral} {floating} {isReadAsAnother} {other}";
        }

        var width = array.ElementEncoding == RecordFieldEncoding.None ? 1 : RecordShape.WidthOf(array.ElementEncoding);
        foreach (var count in (int[])[0, 5 * width, 6 * width, 7 * width])
        {
            yield return $"{count} bytes: {(Bytes(array, count) is { } bytes ? Convert.ToHexString(bytes) : "refused")}";
        }
    }

    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void EveryMemberThatReads_AnswersAsAnOrdinaryArrayDoes(string itemType)
    {
        var type = TypeOf(itemType);

        CollectionAssert.AreEqual(Answers(NewOrdinary(type)).ToArray(), Answers(NewLive(type).Live).ToArray());
    }

    private static readonly (string Name, Func<VBArrayValue, bool> Write)[] Writes =
    [
        ("TrySetElementAt", array => array.TrySetElementAt(4, Holding(array.ItemType, 20))),
        ("TrySetElementAt, below", array => array.TrySetElementAt(-1, Holding(array.ItemType, 20))),
        ("TrySetElementAt, above", array => array.TrySetElementAt(6, Holding(array.ItemType, 20))),
        ("TrySetElement", array => array.TrySetElement(Holding(array.ItemType, 20), 2, 6)),
        ("TrySetElement, out of the bounds", array => array.TrySetElement(Holding(array.ItemType, 20), 2, 8)),
        ("TryLetElementAt", array => array.TryLetElementAt(4, Valued(array.ItemType, 20))),
        ("TryLetElementAt, above", array => array.TryLetElementAt(6, Valued(array.ItemType, 20))),
        ("a write through a cell", array =>
        {
            if (array.CellAt(3) is { Value: VBRuntimeValue<VBRuntimeUserDefinedTypeValue> record })
            {
                return ((VBArrayValue)record.StoredValue.UserDefinedType.StoredFieldAt(0)!).TryWriteElementAt(2, RecordFieldEncoding.Int32, 77, 0);
            }

            ((IKnowledgeBinding)array.CellAt(3)!).Store(Holding(array.ItemType, 20).Value, isKnown: true);
            return true;
        }),
        ("TryWriteElementAt", array => array.TryWriteElementAt(5, array.ElementEncoding, 1, 1.5)),
        ("TryWriteElementAt, above", array => array.TryWriteElementAt(6, array.ElementEncoding, 1, 1.5)),
        ("TryWriteElementAt, another encoding", array => array.TryWriteElementAt(5, RecordFieldEncoding.Currency, 1, 1.5)),
        ("TryLetElementBytesFrom", array => array.TryLetElementBytesFrom(Ones(array, 6))),
        ("TryLetElementBytesFrom, too few", array => array.TryLetElementBytesFrom(Ones(array, 5))),
        ("TryLetElementBytesFrom, none", array => array.TryLetElementBytesFrom([])),
        ("ResetElements", array => { array.ResetElements(); return true; }),
        ("TryLetFrom", array => array.TryLetFrom(Filled(new VBFixedSizeArrayValue(Bounds, array.ItemType, DefaultOf(array.ItemType)), 30))),
        ("TryLetFrom, other bounds", array => array.TryLetFrom(Filled(new VBFixedSizeArrayValue([(0, 5)], array.ItemType, DefaultOf(array.ItemType)), 30))),
    ];

    private static VBTypedValue Valued(VBType type, int n) => type.DefaultValue with { Handle = Holding(type, n) };

    private static byte[] Ones(VBArrayValue array, int elements)
        => [.. Enumerable.Repeat((byte)1, elements * (array.ElementEncoding == RecordFieldEncoding.None ? 1 : RecordShape.WidthOf(array.ElementEncoding)))];

    // each write leaves the array as it leaves an ordinary one, and writes the elements where they are: a second array over them reads it, and what is beside
    // them is not written.
    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void EveryMemberThatWrites_WritesWhatItWritesInAnOrdinaryArray_WhereTheElementsAre(string itemType)
    {
        var type = TypeOf(itemType);
        foreach (var (name, write) in Writes)
        {
            var (elements, live) = NewLive(type);
            var ordinary = NewOrdinary(type);
            var beside = Beside(elements.Memory);

            Assert.AreEqual(write(ordinary), write(live), name);

            Assert.AreEqual(Contents(ordinary), Contents(live), name);
            Assert.AreEqual(Contents(ordinary), Contents(new LiveArray(elements, type)), $"{name}, read by another array");
            Assert.AreEqual(beside, Beside(elements.Memory), $"{name}, beside the elements");
        }
    }

    private static string Beside(VBArrayValue memory)
        => string.Join("; ", Enumerable.Range(0, MemoryLength).Where(index => index is < Before or >= Before + 6).Select(index => Text(memory.ElementAt(index))));

    // InvalidBindingHandle stands for the default value of the element's type.
    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void AnElementWrittenFromACellThatCannotBeRead_HoldsItsDefault(string itemType)
    {
        var type = TypeOf(itemType);
        var (_, live) = NewLive(type);

        Assert.IsTrue(live.TrySetElementAt(3, InvalidBindingHandle.Default));

        Assert.AreEqual(Text(DefaultOf(type)?.Invoke() ?? type.DefaultValue), Text(live.ElementAt(3)));
        Assert.AreEqual(Text(Holding(type, 2 + 1 + Before)), Text(live.ElementAt(2)));
    }

    [TestMethod]
    public void APayloadOutOfTheRangeOfTheType_IsAnOverflow_WhereThereIsAnElement_AndIsNotWritten()
    {
        var (_, live) = NewLive(VBByteType.TypeInfo);
        var held = Contents(live);

        Assert.ThrowsExactly<OverflowException>(() => live.TryWriteElementAt(0, RecordFieldEncoding.Byte, 256, 0));
        Assert.IsFalse(live.TryWriteElementAt(6, RecordFieldEncoding.Byte, 256, 0));

        Assert.AreEqual(held, Contents(live));
    }

    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void TheBounds_AreTheOnesTheElementsHaveAtEachAccess(string itemType)
    {
        var type = TypeOf(itemType);
        var (elements, live) = NewLive(type);
        Assert.AreEqual((6, 2, -1), (live.Length, live.Rank, live.IndexOf([9])));

        elements.Now = [(8, 10)];

        Assert.AreEqual((3, 1, "(8 To 10)"), (live.Length, live.Rank, live.Bounds));
        Assert.AreEqual((1, -1), (live.IndexOf([9]), live.IndexOf([1, 5])));
        Assert.AreEqual(Text(Holding(type, 2 + Before)), Text(live[9]));
        Assert.IsNull(live.ElementAt(3));
        Assert.IsFalse(live.TrySetElementAt(3, Holding(type, 20)));

        elements.Now = [];

        Assert.AreEqual((0, 0, false), (live.Length, live.Rank, live.IsInitialized));
        Assert.IsNull(live.ElementAt(0));
    }

    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void ACopy_IsAnOrdinaryArray_ThatSharesNothingWithTheElements(string itemType)
    {
        var type = TypeOf(itemType);
        var (elements, live) = NewLive(type);
        var held = Contents(live);

        var copy = live.DataCopy();
        elements.Now = [(0, 0)];
        elements.Memory.ResetElements();

        CollectionAssert.AreEqual(Answers(NewOrdinary(type)).ToArray(), Answers(copy).ToArray());
        Assert.IsFalse(copy.SharesElementsWith(live));

        elements.Now = Bounds;
        var reset = Contents(live);
        Assert.AreNotEqual(held, reset, "the premise: the elements were reset");
        Assert.IsTrue(copy.TrySetElementAt(0, Holding(type, 21)));
        copy.DataCopy().ResetElements();
        Assert.AreEqual(reset, Contents(live));
        Assert.AreEqual(Text(Holding(type, 21)), Text(copy.ElementAt(0)));
    }

    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void AnArrayLetTheElementsOfAnother_HoldsWhatTheyHold_WhereverEitherIs(string itemType)
    {
        var type = TypeOf(itemType);
        var (elements, source) = NewLive(type);
        var expected = Contents(source);
        var ordinary = new VBFixedSizeArrayValue(Bounds, type, DefaultOf(type));
        var (_, live) = NewLive(type);
        live.ResetElements();
        Assert.AreNotEqual(expected, Contents(live), "the premise: the array let holds something else");

        Assert.IsTrue(ordinary.TryLetFrom(source));
        Assert.IsTrue(live.TryLetFrom(source));

        Assert.AreEqual(expected, Contents(ordinary));
        Assert.AreEqual(expected, Contents(live));
        elements.Memory.ResetElements();
        Assert.AreEqual(expected, Contents(ordinary), "the elements let are the array's own");
        Assert.AreEqual(expected, Contents(live), "the elements let are the array's own");
        elements.Now = [(0, 5)];
        Assert.IsFalse(ordinary.TryLetFrom(source));
        Assert.AreEqual(expected, Contents(ordinary));
    }

    // ReDim Preserve of an array whose elements are elsewhere makes an ordinary one, which keeps the first of them.
    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void AnArrayPreservedFromElementsElsewhere_KeepsThoseInItsBounds(string itemType)
    {
        var type = TypeOf(itemType);
        foreach (var upper in (int[])[6, 8])
        {
            (int, int)[] bounds = [(1, 2), (5, upper)];
            var preserved = new VBFixedSizeArrayValue(bounds, type, DefaultOf(type));
            var expected = new VBFixedSizeArrayValue(bounds, type, DefaultOf(type));
            Assert.IsTrue(expected.TryPreserveFrom(NewOrdinary(type)));
            var (_, live) = NewLive(type);

            Assert.IsTrue(preserved.TryPreserveFrom(live));

            Assert.AreEqual(Contents(expected), Contents(preserved));
            Assert.IsFalse(live.TryPreserveFrom(NewOrdinary(type)), "an array whose elements are elsewhere is not one a ReDim makes");
        }
    }

    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void ACellOfAnElementElsewhere_IsToldByTheArray(string itemType)
    {
        var type = TypeOf(itemType);
        var (_, live) = NewLive(type);

        Assert.IsTrue(live.IsCellOfAnElement(live.CellAt(1)!));
        Assert.IsTrue(live.IsCellOfAnElement(live.GetElementHandle(2, 7)!));
        Assert.IsFalse(live.IsCellOfAnElement(NewOrdinary(type).CellAt(1)!));
    }

    // a `with` of an array is another view of its elements, and so is the array given an address in memory.
    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void AViewOfTheArray_HasTheSameElements(string itemType)
    {
        var type = TypeOf(itemType);
        var (elements, live) = NewLive(type);
        var storage = Substitute.For<ISessionStorage>();
        storage.TryAllocate(Arg.Any<int>(), Arg.Any<IBindingHandle>(), out Arg.Any<MemoryAddress>()).Returns(true);

        var view = live with { Handle = new ValueBindingHandle(new VBRuntimeReference(MemoryAddress.Zero)) };
        Assert.IsTrue(live.TryAllocateIn(storage, out var allocated));

        foreach (var other in new[] { view, allocated })
        {
            Assert.IsTrue(other.SharesElementsWith(live));
            Assert.IsTrue(other.TrySetElementAt(0, Holding(type, 22)));
            Assert.AreEqual(Text(Holding(type, 22)), Text(live.ElementAt(0)));
            live.ResetElements();
        }

        elements.Now = [(3, 4)];
        Assert.AreEqual("(3 To 4)", view.Bounds);
    }

    // the members that read and write a Variant or a record in the array's own storage find none of either: their callers use the element's cell.
    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void TheMembersForElementsInTheArraysOwnStorage_FindNone(string itemType)
    {
        var type = TypeOf(itemType);
        var (_, live) = NewLive(type);
        var held = Contents(live);

        Assert.IsFalse(live.TryReadVariantAt(0, out _, out _));
        Assert.IsFalse(live.TryWriteVariantAt(0, VBLongType.TypeInfo, 1));
        Assert.IsFalse(live.TryGetRecordField(0, 0, RecordFieldEncoding.Int32, out _));
        Assert.IsFalse(live.TryGetRecordAt(0, out _));
        Assert.IsNull(live.RecordElementAt(0));
        Assert.IsFalse(live.TryLetRecordAt(0, NewBlock()));
        Assert.IsFalse(live.TryLetRecordAt(0, live, 1));
        Assert.IsFalse(NewBlock().TryLetFromElement(live, 0));
        Assert.IsEmpty(live.MadeCells);
        Assert.AreEqual(held, Contents(live));
    }

    // what is elsewhere is known, whatever an analysis forgets: a copy made afterwards is known too.
    [TestMethod]
    [DynamicData(nameof(FixedWidthTypes))]
    public void TheElements_StayKnown_WhenTheArrayIsToldToForgetThem(string itemType)
    {
        var (_, live) = NewLive(TypeOf(itemType));
        var held = Contents(live);

        live.ForgetElements();

        Assert.AreEqual(held, Contents(live));
        Assert.IsTrue(((IKnowledgeBinding)live.CellAt(0)!).IsKnown);
        Assert.IsTrue(((IKnowledgeBinding)live.DataCopy().CellAt(0)!).IsKnown);
        Assert.IsFalse(live.TryCopyElementBytesTo([]), "it has elements still");
    }

    // so many elements of so many bytes, with no memory for them: each byte reads as 1, and the elements are written in order, none twice and none skipped.
    private sealed class Many(int count, int width) : LiveElements
    {
        public long BytesWritten { get; private set; }

        public bool WroteOnlyZeros { get; private set; } = true;

        public override ImmutableArray<VBArrayValue.VBArrayDimension> Dimensions => [new(0, count - 1)];

        public override int Length => count;

        public override Func<VBTypedValue>? ElementDefault => null;

        public override int IndexOf(ReadOnlySpan<int> subscripts) => throw new NotSupportedException();

        public override bool TryReadBytes(int flatIndex, Span<byte> destination)
        {
            AssertInBounds(flatIndex, destination.Length);
            destination.Fill(1);
            return true;
        }

        public override bool TryWriteBytes(int flatIndex, ReadOnlySpan<byte> source)
        {
            AssertInBounds(flatIndex, source.Length);
            Assert.AreEqual(BytesWritten, (long)flatIndex * width, "the elements before are written");
            BytesWritten += source.Length;
            WroteOnlyZeros &= !source.ContainsAnyExcept((byte)0);
            return true;
        }

        public override IBindingHandle? CellAt(int flatIndex) => throw new NotSupportedException();

        public override bool IsCellOf(IBindingHandle handle) => false;

        private void AssertInBounds(int flatIndex, int bytes)
            => Assert.IsTrue((uint)flatIndex < (uint)count && bytes % width == 0 && (long)flatIndex * width + bytes <= (long)count * width,
                $"{bytes} bytes from element {flatIndex}");
    }

    private const int OnesOfALong = 0x01010101;

    private static LiveArray ManyLongs(int count) => new(new Many(count, sizeof(int)), VBLongType.TypeInfo);

    private static long AllocatedBy(Action action)
    {
        var start = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - start;
    }

    // a runtime asks whether an array is large before it copies it: the copy of a live one is an ordinary array of as many bytes.
    [TestMethod]
    [DynamicData(nameof(ItemTypes))]
    public void AnArrayIsLarge_WhenAnOrdinaryOneOfItsBoundsIs(string itemType)
    {
        var type = TypeOf(itemType);
        foreach (var count in (int[])[1, (1 << 21) - 1, 1 << 21, (1 << 22) - 1, 1 << 22, (1 << 23) - 1, 1 << 23, (1 << 24) - 1, 1 << 24])
        {
            var ordinary = new VBFixedSizeArrayValue([(0, count - 1)], type);

            Assert.AreEqual(ordinary.IsLarge, new LiveArray(new Many(count, 1), type).IsLarge, $"{count} elements");
        }

        Assert.IsTrue(new LiveArray(new Many(1 << 24, 1), type).IsLarge);
    }

    // the memory of the elements is there, and is not the array's to make or to let go of.
    [TestMethod]
    [DataRow(6)]
    [DataRow(1 << 22)]
    public void ReservingAndForgettingElementsElsewhere_MakesNothing_AndTheyAreStillReadAndWritten(int count)
    {
        ReserveAndForget(ManyLongs(count));
        var elements = new Many(count, sizeof(int));
        var live = new LiveArray(elements, VBLongType.TypeInfo);

        Assert.AreEqual(0L, AllocatedBy(() => ReserveAndForget(live)));
        Assert.IsTrue(live.TryReserveElements());

        Assert.IsTrue(live.TryReadElementAt(count - 1, RecordFieldEncoding.Int32, out var held, out _));
        Assert.AreEqual(OnesOfALong, held);
        Assert.IsTrue(live.TryWriteElementAt(0, RecordFieldEncoding.Int32, 5, 0));
        Assert.AreEqual(4L, elements.BytesWritten);
    }

    private static void ReserveAndForget(LiveArray live)
    {
        _ = live.TryReserveElements();
        live.ForgetElements();
    }

    // native code can write any number of elements in a descriptor. An ordinary array of 2^30 Longs is one there is no memory for.
    [TestMethod]
    public void MoreElementsThanAnOrdinaryArrayHolds_AreNotCopied_AsWhenThereIsNoMemoryForThem()
    {
        var live = ManyLongs(1 << 30);

        Assert.IsFalse(live.TryDataCopy(out var copy));
        Assert.IsNull(copy);
        Assert.ThrowsExactly<InsufficientMemoryException>(() => new VBResizableArrayValue([(0, (1 << 30) - 1)], VBLongType.TypeInfo).TryPreserveFrom(live));
        Assert.AreEqual(int.MaxValue, live.Size);
    }

    [TestMethod]
    public void ACopy_TakesTheMemoryOfItsElements_AndNoMore()
    {
        const int count = 1 << 21;
        var live = ManyLongs(count);
        VBArrayValue? copy = null;

        Assert.IsLessThan(12L << 20, AllocatedBy(() => copy = live.DataCopy()), "8 MB of elements");

        Assert.AreEqual(OnesOfALong, copy![0]!.RuntimeValue.BoxedValue);
        Assert.AreEqual(OnesOfALong, copy[count - 1]!.RuntimeValue.BoxedValue);
    }

    [TestMethod]
    public void AnArrayPreservedFromManyElementsElsewhere_ReadsTheOnesItKeeps()
    {
        var live = ManyLongs(1 << 21);
        var preserved = new VBResizableArrayValue([(0, 5)], VBLongType.TypeInfo);

        Assert.IsLessThan(1L << 20, AllocatedBy(() => Assert.IsTrue(preserved.TryPreserveFrom(live))), "24 bytes of elements, of 8 MB");

        Assert.AreEqual($"[{string.Join("; ", Enumerable.Repeat(OnesOfALong, 6))}]", Contents(preserved));
    }

    [TestMethod]
    public void AnArrayThatLetGoOfItsElements_KeepsNoneOfThoseElsewhere()
    {
        var forgotten = new VBResizableArrayValue([(0, (1 << 22) - 1)], VBLongType.TypeInfo);
        forgotten.ForgetElements();

        Assert.IsLessThan(1L << 20, AllocatedBy(() => Assert.IsTrue(forgotten.TryPreserveFrom(ManyLongs(1 << 22)))));

        Assert.IsFalse(((IKnowledgeBinding)forgotten.CellAt(0)!).IsKnown);
    }

    [TestMethod]
    public void AnArrayThatLetGoOfItsElements_KeepsNoBytesLetToIt()
    {
        var forgotten = new VBResizableArrayValue([(1, 1 << 24)], VBByteType.TypeInfo);
        var bytes = new byte[1 << 24];
        forgotten.ForgetElements();

        Assert.IsLessThan(1L << 20, AllocatedBy(() => Assert.IsTrue(forgotten.TryLetElementBytesFrom(bytes))));

        Assert.IsFalse(((IKnowledgeBinding)forgotten.CellAt(0)!).IsKnown);
    }

    // the elements are reset 64 KB at a time: none, a little more than one piece, and more bytes than an int counts.
    [TestMethod]
    [DataRow(0)]
    [DataRow((1 << 14) + 3)]
    [DataRow((1 << 29) + 1)]
    public void EveryElementIsReset_HoweverManyThereAre(int count)
    {
        var elements = new Many(count, sizeof(int));

        new LiveArray(elements, VBLongType.TypeInfo).ResetElements();

        Assert.AreEqual(4L * count, elements.BytesWritten);
        Assert.IsTrue(elements.WroteOnlyZeros);
    }

    [TestMethod]
    public void ACopyOfNoElement_ReadsNone() => Assert.AreEqual((0, 1), (ManyLongs(0).DataCopy().Length, ManyLongs(0).DataCopy().Rank));

    // an array that holds no element, dimensioned or not, is asked whether its elements are elsewhere: they are not.
    [TestMethod]
    [DataRow(false, "()", 0)]
    [DataRow(true, "(0 To -1)", 1)]
    public void AnOrdinaryArrayOfNoElement_HasNone(bool isDimensioned, string bounds, int rank)
    {
        foreach (var type in new VBType[] { VBLongType.TypeInfo, VBStringType.TypeInfo, Block })
        {
            var array = new VBResizableArrayValue(isDimensioned ? [(0, -1)] : [], type);

            Assert.AreEqual((0, rank, isDimensioned, 0, bounds), (array.Length, array.Rank, array.IsInitialized, array.Size, array.Bounds));
            Assert.AreEqual(-1, array.IndexOf([0]));
            Assert.IsNull(array.CellAt(0));
            Assert.IsNull(array.ElementAt(0));
            Assert.IsFalse(array.TrySetElementAt(0, InvalidBindingHandle.Default));
            Assert.AreEqual(array.ElementEncoding != RecordFieldEncoding.None, array.TryCopyElementBytesTo([]));
            Assert.AreEqual(array.ElementEncoding != RecordFieldEncoding.None, array.TryLetElementBytesFrom([]));
            Assert.IsFalse(array.TryCopyElementBytesTo(new byte[4]));
            array.ResetElements();
            Assert.AreEqual(bounds, array.DataCopy().Bounds);
            Assert.IsTrue(array.TryLetFrom(array.DataCopy()));
        }
    }
}
