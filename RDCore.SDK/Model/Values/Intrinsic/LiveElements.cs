using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Bindings;
using System.Collections.Immutable;

namespace RDCore.SDK.Model.Values.Intrinsic;

/// <summary>
/// The bounds and the elements of a <see cref="VBArrayValue"/> that holds none itself: they are elsewhere, and the array reads and writes them there at each
/// access.
/// </summary>
/// <remarks>
/// <para>
/// The bounds may change between two accesses, so the array keeps nothing it was told. An element is always known: what is elsewhere has no notion of a
/// value that is not.
/// </para>
/// <para>
/// The elements are of a fixed-width intrinsic type (<see cref="VBArrayValue.ElementEncoding"/>) or of a user-defined type. A member that is given a flat index
/// is given one from 0 to <see cref="Length"/> minus 1, in the order <see cref="VBArrayValue.ElementAt"/> reads the elements.
/// </para>
/// <para>
/// There can be more elements than an ordinary array holds (<see cref="VBArrayValue.MaximumLengthOf(VBType)"/>), and more bytes of them than an
/// <see cref="int"/> counts. A reset of elements of a fixed-width type writes at most 64 KB of them in one call of <see cref="TryWriteBytes"/>.
/// </para>
/// <para>
/// The memory they are in can refuse a read or a write. <see cref="TryReadBytes"/> and <see cref="TryWriteBytes"/> then answer <see langword="false"/>, and a
/// cell throws <see cref="AccessViolationException"/>, as does each member of the array that has no such answer to give.
/// </para>
/// </remarks>
internal abstract class LiveElements
{
    /// <summary>
    /// The bounds of each dimension now, outermost first; none for an array that is not dimensioned.
    /// </summary>
    public abstract ImmutableArray<VBArrayValue.VBArrayDimension> Dimensions { get; }

    /// <summary>
    /// How many elements there are now.
    /// </summary>
    public abstract int Length { get; }

    /// <summary>
    /// What each element of an ordinary copy of the array starts as, for elements that are records; <see langword="null"/> for the default value of their type.
    /// </summary>
    public abstract Func<VBTypedValue>? ElementDefault { get; }

    /// <summary>
    /// The flat index of the element at the given subscripts.
    /// </summary>
    /// <param name="subscripts">One subscript per dimension, outermost first.</param>
    /// <returns>-1 when a subscript is out of bounds, or there is not one for each dimension.</returns>
    public abstract int IndexOf(ReadOnlySpan<int> subscripts);

    /// <summary>
    /// Reads the bytes of the elements from the one at a flat index on, as many as fill <paramref name="destination"/>.
    /// </summary>
    /// <param name="flatIndex">The first element read.</param>
    /// <param name="destination">Where the bytes go: a whole number of elements, none past the last one.</param>
    /// <returns><see langword="false"/> when the bytes cannot be read.</returns>
    public abstract bool TryReadBytes(int flatIndex, Span<byte> destination);

    /// <summary>
    /// Writes the bytes of the elements from the one at a flat index on, as many as <paramref name="source"/> holds.
    /// </summary>
    /// <param name="flatIndex">The first element written.</param>
    /// <param name="source">The bytes: a whole number of elements, none past the last one.</param>
    /// <returns><see langword="false"/> when the bytes cannot be written.</returns>
    public abstract bool TryWriteBytes(int flatIndex, ReadOnlySpan<byte> source);

    /// <summary>
    /// A cell that reads and writes the element at a flat index where it is; for an element that is a record, one that holds a record whose fields are read
    /// and written there.
    /// </summary>
    /// <param name="flatIndex">The element's flat index.</param>
    /// <returns><see langword="null"/> when there is no element at the index.</returns>
    public abstract IBindingHandle? CellAt(int flatIndex);

    /// <summary>
    /// Whether <paramref name="handle"/> is a cell of one of the elements, as <see cref="CellAt"/> gives one.
    /// </summary>
    /// <param name="handle">The cell asked about.</param>
    /// <returns><see langword="true"/> when it reads and writes an element.</returns>
    public abstract bool IsCellOf(IBindingHandle handle);
}
