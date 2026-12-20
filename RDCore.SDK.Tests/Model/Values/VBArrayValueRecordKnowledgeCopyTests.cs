using RDCore.SDK.Model;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Intrinsic;

namespace RDCore.Tests.Model.Values;

/// <summary>
/// A whole record let (MS-VBAL §5.5.1.2.8), between records, records nested in records, and elements of arrays of records, copies whether each field of the
/// source is known to the same field of the target, and to nothing else: a record of bytes alone copies it as one range of places.
/// </summary>
[TestClass]
[TestCategory("RD-VBAL §2.5 Runtime Values")]
public sealed class VBArrayValueRecordKnowledgeCopyTests
{
    private static VBUserDefinedType Udt(string name, params (string Name, VBType Type)[] fields)
    {
        var uri = TestUri.TestModuleUserDefinedTypeUri(name);
        var symbol = new VBUserDefinedTypeMemberSymbol(uri, uri, name, ScopeKind.Module, SourceRange.Empty, SourceRange.Empty, AccessModifier.Public);
        return new VBUserDefinedType(symbol, [.. fields.Select(field => Field(name, field.Name, field.Type))]);
    }

    private static VBUserDefinedTypeFieldSymbol Field(string typeName, string name, VBType type)
    {
        var uri = TestUri.TestUserDefinedTypeMemberUri(name, typeName);
        return new VBUserDefinedTypeFieldSymbol(uri, uri, name, type, SourceRange.Empty, SourceRange.Empty, AccessModifier.Public);
    }

    // Type TKLine: Quantity As Long, Price As Double, At As TKSpot (X As Long, Y As Double), Count As Integer: a record of bytes alone, a record nested
    // between two fields. Types of their own: the shapes are cached by symbol, which other tests running at the same time read.
    private static readonly VBUserDefinedType Line = Udt("TKLine", ("Quantity", VBLongType.TypeInfo), ("Price", VBDoubleType.TypeInfo),
        ("At", Udt("TKSpot", ("X", VBLongType.TypeInfo), ("Y", VBDoubleType.TypeInfo))), ("Count", VBIntegerType.TypeInfo));

    private static readonly RecordShape LineShape = RecordShape.Of(Line);

    private const int Length = 4;

    // the places of the bytes fields of a record of TKLine, and of the TKSpot it nests, from the record's own place: all that is ever forgotten.
    private static readonly int[] LineBytes = [LineShape.PlaceOf([0]), LineShape.PlaceOf([1]), LineShape.PlaceOf([2, 0]), LineShape.PlaceOf([2, 1]),
        LineShape.PlaceOf([3])];

    // one end of a copy: the block, the first place and how many places it is, and every bytes place of the block, the other records' included.
    private sealed record End(ValueBlock Block, int Place, int Count, int[] BytesInRange, int[] BlockBytes, int BlockPlaces);

    private static End ElementOf(VBArrayValue array, int index)
    {
        Assert.IsTrue(array.TryLocateRecord(index, LineShape, written: false, out var at), "the premise: the element has no cell, and is in the block");
        int[] blockBytes = [.. Enumerable.Range(0, Length).SelectMany(element => LineBytes.Select(place => element * LineShape.PlaceCount + place))];
        return new End(at.Block, at.Place, LineShape.PlaceCount, [.. LineBytes.Select(place => at.Place + place)], blockBytes, Length * LineShape.PlaceCount);
    }

    private static End RecordOf(VBUserDefinedTypeValue record)
        => new(record.Block, record.PlaceOffset, LineShape.PlaceCount, [.. LineBytes], [.. LineBytes], LineShape.PlaceCount);

    // the TKSpot a record of TKLine nests: a view of the record's block at the place of X.
    private static End NestedOf(VBUserDefinedTypeValue view)
    {
        int[] spotBytes = [view.PlaceOffset + view.Shape.PlaceOf([0]), view.PlaceOffset + view.Shape.PlaceOf([1])];
        return new End(view.Block, view.PlaceOffset, view.Shape.PlaceCount, spotBytes, [.. LineBytes], LineShape.PlaceCount);
    }

    private static VBUserDefinedTypeValue Spot(VBUserDefinedTypeValue line) => (VBUserDefinedTypeValue)line.StoredFieldAt(2)!;

    private static VBFixedSizeArrayValue Lines() => new([(1, Length)], Line);

    // the source and the target of each way a whole record is let, made anew, and the let.
    private static (End Source, End Target, Func<bool> Let) Copy(string path)
    {
        switch (path)
        {
            case "element <- element of another array":
            {
                var (lines, copies) = (Lines(), Lines());
                return (ElementOf(lines, 1), ElementOf(copies, 2), () => copies.TryLetRecordAt(2, lines, 1));
            }
            case "element <- element of the same array":
            {
                var lines = Lines();
                return (ElementOf(lines, 1), ElementOf(lines, 2), () => lines.TryLetRecordAt(2, lines, 1));
            }
            case "element <- the same element":
            {
                var lines = Lines();
                return (ElementOf(lines, 1), ElementOf(lines, 1), () => lines.TryLetRecordAt(1, lines, 1));
            }
            case "element <- record":
            {
                var (lines, line) = (Lines(), new VBUserDefinedTypeValue(Line));
                return (RecordOf(line), ElementOf(lines, 2), () => lines.TryLetRecordAt(2, line));
            }
            case "record <- element":
            {
                var (lines, line) = (Lines(), new VBUserDefinedTypeValue(Line));
                return (ElementOf(lines, 1), RecordOf(line), () => line.TryLetFromElement(lines, 1));
            }
            case "record <- record":
            {
                var (line, other) = (new VBUserDefinedTypeValue(Line), new VBUserDefinedTypeValue(Line));
                return (RecordOf(line), RecordOf(other), () => other.TryLetFrom(line));
            }
            case "nested record <- nested record":
            {
                var (line, other) = (new VBUserDefinedTypeValue(Line), new VBUserDefinedTypeValue(Line));
                return (NestedOf(Spot(line)), NestedOf(Spot(other)), () => Spot(other).TryLetFrom(Spot(line)));
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(path));
        }
    }

    // the end's bytes fields in its range forgotten as mask says; with others, every bytes place of its block out of both ends' ranges forgotten, and the
    // block made to hold what it forgets even when nothing is (a field forgotten, then known again).
    private static void Forget(End end, int mask, bool others, End source, End target)
    {
        if (others)
        {
            end.Block.Know(end.BytesInRange[0], isKnown: false);
            end.Block.Know(end.BytesInRange[0], isKnown: true);
            foreach (var place in end.BlockBytes.Where(place => !InRange(source, end, place) && !InRange(target, end, place)))
            {
                end.Block.Know(place, isKnown: false);
            }
        }

        for (var field = 0; field < end.BytesInRange.Length; field++)
        {
            if ((mask & (1 << field)) != 0)
            {
                end.Block.Know(end.BytesInRange[field], isKnown: false);
            }
        }
    }

    private static bool InRange(End range, End end, int place)
        => ReferenceEquals(range.Block, end.Block) && place >= range.Place && place < range.Place + range.Count;

    private static bool[] Known(End end) => [.. Enumerable.Range(0, end.BlockPlaces).Select(end.Block.IsKnown)];

    // each field of the target knows what the same field of the source knew, as the record let field by field (TryLetFieldAt of each) would tell it; every
    // other place of either block keeps what it knew: neighbours of the target, the fields of the record that nests it, and the source.
    [TestMethod]
    [DataRow("element <- element of another array")]
    [DataRow("element <- element of the same array")]
    [DataRow("element <- the same element")]
    [DataRow("element <- record")]
    [DataRow("record <- element")]
    [DataRow("record <- record")]
    [DataRow("nested record <- nested record")]
    public void ARecordLet_CopiesWhetherEachFieldIsKnown_ToThatFieldAlone(string path)
    {
        var fields = Copy(path).Source.BytesInRange.Length;
        var targetMasks = path == "element <- the same element" ? 1 : 1 << fields;
        for (var sourceMask = 0; sourceMask < 1 << fields; sourceMask++)
        {
            for (var targetMask = 0; targetMask < targetMasks; targetMask++)
            {
                foreach (var (sourceOthers, targetOthers) in new[] { (false, false), (true, false), (false, true), (true, true) })
                {
                    var (source, target, let) = Copy(path);
                    Forget(source, sourceMask, sourceOthers, source, target);
                    Forget(target, targetMask, targetOthers, source, target);
                    var (sourceBefore, targetBefore) = (Known(source), Known(target));
                    var expected = (bool[])targetBefore.Clone();
                    for (var place = 0; place < target.Count; place++)
                    {
                        expected[target.Place + place] = sourceBefore[source.Place + place];
                    }

                    var row = $"{path}: source mask {sourceMask}, target mask {targetMask}, others forgotten {sourceOthers}/{targetOthers}";
                    Assert.IsTrue(let(), row);
                    CollectionAssert.AreEqual(expected, Known(target), row + ": the target's block");
                    if (!ReferenceEquals(source.Block, target.Block))
                    {
                        CollectionAssert.AreEqual(sourceBefore, Known(source), row + ": the source's block");
                    }
                }
            }
        }
    }

    // a record with a reference field copies each field in turn, as before: a forgotten bytes field arrives forgotten, a known one known, the string copied.
    [TestMethod]
    [DataRow(true, DisplayName = "the source's Price forgotten")]
    [DataRow(false, DisplayName = "the target's Price forgotten")]
    public void ARecordWithAReferenceField_CopiesWhetherEachFieldIsKnown(bool sourceForgets)
    {
        var named = Udt("TKNamed", ("Price", VBDoubleType.TypeInfo), ("Name", VBStringType.TypeInfo), ("Cost", VBDoubleType.TypeInfo));
        Assert.AreNotEqual(0, RecordShape.Of(named).SlotCount, "the premise: the record has a reference field");
        var (source, target) = (new VBUserDefinedTypeValue(named), new VBUserDefinedTypeValue(named));
        Assert.IsTrue(source.TryLetFieldAt(1, new VBStringValue("bolt")));
        var forgotten = sourceForgets ? source : target;
        Assert.IsTrue(forgotten.TryLetFieldAt(0, new VBDoubleValue(0.5).AsIndeterminate()));

        Assert.IsTrue(target.TryLetFrom(source));

        Assert.AreEqual(sourceForgets, target.FieldAt(0)!.IsIndeterminate, "Price");
        Assert.IsFalse(target.FieldAt(2)!.IsIndeterminate, "Cost");
        Assert.AreEqual("bolt", target.FieldAt(1)!.RuntimeValue.BoxedValue);
    }

    // a guard, not a red test (the copies allocated nothing before either): once both arrays' blocks exist, the three ways a whole record of bytes alone is
    // copied with an array allocate nothing, whatever is forgotten.
    [TestMethod]
    public void ACopyOfARecordOfBytesAlone_AllocatesNothingOnceTheBlocksExist()
    {
        var (lines, copies, line) = (Lines(), Lines(), new VBUserDefinedTypeValue(Line));
        line.Block.Know(LineBytes[1], isKnown: false);
        for (var pass = 0; pass < 2; pass++)
        {
            Assert.IsTrue(copies.TryLetRecordAt(1, line) && lines.TryLetRecordAt(2, copies, 1) && line.TryLetFromElement(lines, 2));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var pass = 0; pass < 1000; pass++)
        {
            copies.TryLetRecordAt(pass % Length, line);
            lines.TryLetRecordAt(pass % Length, copies, pass % Length);
            line.TryLetFromElement(lines, pass % Length);
        }

        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
