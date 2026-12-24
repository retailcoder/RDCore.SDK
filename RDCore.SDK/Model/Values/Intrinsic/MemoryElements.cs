using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Bindings;
using RDCore.SDK.Model.Values.Runtime;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Runtime.Shared;
using System.Collections.Immutable;

namespace RDCore.SDK.Model.Values.Intrinsic;

/// <summary>
/// The elements of an array in session memory: where a <c>SAFEARRAY</c> descriptor says they are, read again at each access, or, for a fixed-size array field
/// of a record that is such an element, at an address and with bounds that never change.
/// </summary>
internal sealed class MemoryElements : LiveElements
{
    // a descriptor of this many bytes is read on the stack: three dimensions with 8-byte pointers, more with 4-byte ones.
    private const int BytesOnStack = 48;

    private readonly ISessionAddressSpace _space;
    private readonly RecordFieldEncoding _encoding;
    private readonly int _width;
    private readonly int _pointerWidth;

    // the ordinary array whose bounds a field's array has; null for the elements of a descriptor.
    private readonly VBArrayValue? _bounds;

    // for elements that are records: what one starts as, whose arrays have the bounds of every element's, where its fields are, and what makes it.
    private readonly VBUserDefinedTypeValue? _record;
    private readonly VBUserDefinedTypeLayout? _layout;

    // the elements of a fixed-width type that the descriptor at an address points to, or records laid out as layout says.
    private MemoryElements(ISessionAddressSpace space, MemoryAddress descriptor, int pointerWidth, RecordFieldEncoding encoding,
        VBUserDefinedTypeValue? record = null, Func<VBTypedValue>? elementDefault = null)
    {
        _space = space;
        Start = descriptor;
        _pointerWidth = pointerWidth;
        _encoding = encoding;
        _record = record;
        _layout = record is null ? null : VBUserDefinedTypeLayout.Of(record, pointerWidth);
        _width = _layout?.Size ?? RecordShape.WidthOf(encoding);
        ElementDefault = elementDefault;
    }

    // the elements of a field's array, the first one at start, as many as bounds has.
    private MemoryElements(ISessionAddressSpace space, MemoryAddress start, VBArrayValue bounds)
    {
        _space = space;
        Start = start;
        _bounds = bounds;
        _encoding = bounds.ElementEncoding;
        _width = RecordShape.WidthOf(_encoding);
    }

    /// <summary>
    /// The elements that the descriptor at an address points to, as <see cref="VBArrayValue.TryOverDescriptor"/> says.
    /// </summary>
    /// <returns><see langword="null"/> when they are of a type a view cannot hold.</returns>
    public static MemoryElements? OverDescriptor(ISessionAddressSpace space, MemoryAddress descriptor, VBType itemType, int pointerWidth,
        Func<VBTypedValue>? elementDefault)
    {
        // checks the width.
        _ = SafeArrayLayout.DataOffset(pointerWidth);
        if (RecordShape.EncodingOf(itemType) is not RecordFieldEncoding.None and var encoding)
        {
            return new MemoryElements(space, descriptor, pointerWidth, encoding);
        }

        return itemType is VBUserDefinedType && elementDefault?.Invoke() is VBUserDefinedTypeValue record && IsAllArraysOfBytes(record)
            ? new MemoryElements(space, descriptor, pointerWidth, RecordFieldEncoding.None, record, elementDefault)
            : null;
    }

    // whether each field of a record, one at least, is a fixed-size array with elements of a fixed-width type: such a record is nothing but its arrays, each
    // of which can be over the memory where the record is.
    private static bool IsAllArraysOfBytes(VBUserDefinedTypeValue record)
        => record.FieldCount > 0 && Enumerable.Range(0, record.FieldCount).All(field
            => record.StoredFieldAt(field) is VBFixedSizeArrayValue { Length: > 0, ElementEncoding: not RecordFieldEncoding.None });

    /// <summary>
    /// The address of the descriptor, or of the first element of a field's array.
    /// </summary>
    public MemoryAddress Start { get; }

    /// <summary>
    /// Whether a descriptor says where the elements are.
    /// </summary>
    public bool IsOverDescriptor => _bounds is null;

    /// <inheritdoc/>
    public override Func<VBTypedValue>? ElementDefault { get; }

    /// <inheritdoc/>
    public override ImmutableArray<VBArrayValue.VBArrayDimension> Dimensions
    {
        get
        {
            if (_bounds is not null)
            {
                return _bounds.Dimensions;
            }

            if (!TryReadHeader(out var header) || header.Data == MemoryAddress.Zero)
            {
                return [];
            }

            // the descriptor lists the last dimension first.
            var dimensions = ImmutableArray.CreateBuilder<VBArrayValue.VBArrayDimension>(header.Bounds.Length);
            for (var at = header.Bounds.Length - 1; at >= 0; at--)
            {
                var (count, lower) = header.Bounds[at];
                dimensions.Add(new(lower, (int)Math.Clamp((long)lower + count - 1, int.MinValue, int.MaxValue)));
            }

            return dimensions.MoveToImmutable();
        }
    }

    /// <inheritdoc/>
    public override int Length => TryLocate([], out var elements) ? elements.Length : 0;

    /// <inheritdoc/>
    public override int IndexOf(ReadOnlySpan<int> subscripts) => TryLocate(subscripts, out var elements) ? elements.Index : -1;

    /// <inheritdoc/>
    public override bool TryReadBytes(int flatIndex, Span<byte> destination)
        => TryGetRange(flatIndex, destination.Length, out var address) && _space.TryReadRange(address, destination);

    /// <inheritdoc/>
    public override bool TryWriteBytes(int flatIndex, ReadOnlySpan<byte> source)
        => TryGetRange(flatIndex, source.Length, out var address) && _space.TryWriteRange(address, source);

    /// <summary>
    /// The address of the element at a flat index now.
    /// </summary>
    /// <param name="flatIndex">The element's flat index.</param>
    /// <param name="address">The address of its first byte.</param>
    /// <returns><see langword="false"/> when there is no element at the index.</returns>
    public bool TryGetAddress(int flatIndex, out MemoryAddress address) => TryGetRange(flatIndex, _width, out address);

    /// <summary>
    /// Reads the descriptor as it is now.
    /// </summary>
    /// <param name="header">Its fields.</param>
    /// <returns><see langword="false"/> when it cannot be read, or is not one of an array.</returns>
    public bool TryReadHeader(out SafeArrayHeader header)
        => SafeArrayLayout.TryRead(ReadDescriptor(stackalloc byte[BytesOnStack], out _), _pointerWidth, out header);

    /// <inheritdoc/>
    public override IBindingHandle? CellAt(int flatIndex)
        => !TryGetAddress(flatIndex, out var address) ? null
            : _record is null ? new AddressSpaceCell(_space, address, _encoding)
            : BindingKnowledge.NewCell(new VBRuntimeValue<VBRuntimeUserDefinedTypeValue>(new VBRuntimeUserDefinedTypeValue(RecordAt(address))), isKnown: true);

    /// <inheritdoc/>
    public override bool IsCellOf(IBindingHandle handle) => handle switch
    {
        AddressSpaceCell cell => ReferenceEquals(cell.Space, _space) && cell.Encoding == _encoding && IsAtAnElement(cell.Address),
        // a record's cell is told by where its first field is.
        ValueBindingHandle { Value: VBRuntimeValue<VBRuntimeUserDefinedTypeValue> { StoredValue.UserDefinedType: var record } }
            => ReferenceEquals(record.Shape, _record?.Shape) && record.StoredFieldAt(0) is VBArrayValue { Live: MemoryElements first }
                && ReferenceEquals(first._space, _space) && IsAtAnElement(first.Start - _layout!.Fields[0].Offset),
        _ => false,
    };

    private bool IsAtAnElement(MemoryAddress address)
        => TryLocate([], out var elements) && address.Value - elements.Data.Value is >= 0 and var offset && offset % _width == 0
            && offset / _width < elements.Length;

    // a record with its fields in the memory at an address: it has no bytes of its own, and each of its arrays is over its part of the memory.
    private VBUserDefinedTypeValue RecordAt(MemoryAddress address)
    {
        var shape = _record!.Shape;
        var block = new ValueBlock(shape);
        for (var field = 0; field < shape.Fields.Length; field++)
        {
            var bounds = (VBArrayValue)_record.StoredFieldAt(field)!;
            block.Slots[shape.Fields[field].Slot] =
                new VBFixedSizeArrayValue(new MemoryElements(_space, address + _layout!.Fields[field].Offset, bounds), bounds.ItemType);
        }

        return new VBUserDefinedTypeValue(new ValueBindingHandle(new VBRuntimeReference(MemoryAddress.Zero)), block);
    }

    // where the elements are now: the address of the first one, how many there are, and the flat index of the one asked for, -1 for none.
    private readonly record struct Location(MemoryAddress Data, int Length, int Index);

    // the address of so many bytes from the element at an index on, when all of them are the elements'.
    private bool TryGetRange(int flatIndex, int bytes, out MemoryAddress address)
    {
        if (flatIndex < 0 || !TryLocate([], out var elements) || (long)flatIndex * _width + bytes > (long)elements.Length * _width)
        {
            address = MemoryAddress.Zero;
            return false;
        }

        address = elements.Data + (long)flatIndex * _width;
        return true;
    }

    // the elements as they are now, with the index of the one at subscripts: false when there is no array there.
    private bool TryLocate(ReadOnlySpan<int> subscripts, out Location elements)
    {
        if (_bounds is not null)
        {
            elements = new Location(Start, _bounds.Length, _bounds.IndexOf(subscripts));
            return true;
        }

        elements = default;
        var descriptor = ReadDescriptor(stackalloc byte[BytesOnStack], out var rank);
        var data = descriptor.IsEmpty ? MemoryAddress.Zero : SafeArrayLayout.DataIn(descriptor, _pointerWidth);
        if (data == MemoryAddress.Zero)
        {
            return false;
        }

        // more elements than an int counts, where the length and the index stop so that no product overflows a long.
        const long tooMany = int.MaxValue + 1L;
        var (length, index) = (1L, subscripts.Length == rank ? 0L : -1L);
        for (var dimension = 0; dimension < rank; dimension++)
        {
            // the first subscript varies fastest, and its bound is the last one of the descriptor.
            var (count, lower) = SafeArrayLayout.BoundIn(descriptor, _pointerWidth, rank - 1 - dimension);
            if (count < 0)
            {
                return false;
            }

            if (index >= 0)
            {
                var offset = (long)subscripts[dimension] - lower;
                index = offset >= 0 && offset < count ? Math.Min(index + offset * length, tooMany) : -1;
            }

            length = Math.Min(length * count, tooMany);
        }

        length = Math.Min(length, int.MaxValue);
        elements = new Location(data, (int)length, index < length ? (int)index : -1);
        return true;
    }

    // the bytes of the descriptor as it is now, in buffer when they fit; none when they cannot be read, or say that it has no dimension.
    private ReadOnlySpan<byte> ReadDescriptor(Span<byte> buffer, out int rank)
    {
        rank = 0;
        var bytes = buffer[..SafeArrayLayout.SizeFor(1, _pointerWidth)];
        if (!_space.TryReadRange(Start, bytes))
        {
            return [];
        }

        rank = SafeArrayLayout.RankIn(bytes);
        if (rank <= 1)
        {
            return rank == 1 ? bytes : [];
        }

        var size = SafeArrayLayout.SizeFor(rank, _pointerWidth);
        bytes = size <= buffer.Length ? buffer[..size] : new byte[size];
        return _space.TryReadRange(Start, bytes) ? bytes : [];
    }
}
