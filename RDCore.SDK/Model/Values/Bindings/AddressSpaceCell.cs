using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Model.Values.Runtime;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Runtime.Shared;

namespace RDCore.SDK.Model.Values.Bindings;

/// <summary>
/// The cell of an element of a fixed-width intrinsic type that is in session memory: the bytes at an address of an <see cref="ISessionAddressSpace"/>, which
/// each read of the cell reads and decodes and each write encodes and writes.
/// </summary>
/// <remarks>
/// <para>
/// A view of a <c>SAFEARRAY</c> descriptor (<see cref="VBArrayValue.TryOverDescriptor"/>) gives one for an element (<see cref="VBArrayValue.CellAt"/>). The
/// address is the one the element had then, as a <c>ByRef</c> parameter given the element (<strong>MS-VBAL §5.3.1.11</strong>) is bound to it: a
/// descriptor that points elsewhere afterwards doesn't move the cell.
/// </para>
/// <para>
/// The value is always known. The cell keeps a reference to the address space, and neither allocates nor frees the memory. A <see cref="NativeSlotCell"/> reads
/// the process's memory through a pointer, without an address space.
/// </para>
/// </remarks>
public sealed class AddressSpaceCell : IKnowledgeBinding
{
    internal AddressSpaceCell(ISessionAddressSpace space, MemoryAddress address, RecordFieldEncoding encoding)
    {
        Space = space;
        Address = address;
        Encoding = encoding;
    }

    internal ISessionAddressSpace Space { get; }

    /// <summary>
    /// The address of the value's first byte.
    /// </summary>
    public MemoryAddress Address { get; }

    /// <summary>
    /// How the value is encoded, which gives its width in bytes (<see cref="RecordShape.WidthOf"/>).
    /// </summary>
    public RecordFieldEncoding Encoding { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// The value the bytes at <see cref="Address"/> encode now.
    /// </remarks>
    /// <exception cref="AccessViolationException">The address space cannot read the bytes.</exception>
    public IRuntimeValue Value
    {
        get
        {
            Span<byte> bytes = stackalloc byte[sizeof(long)];
            bytes = bytes[..RecordShape.WidthOf(Encoding)];
            return Space.TryReadRange(Address, bytes)
                ? BlockBytesCell.Decode(bytes, Encoding)
                : throw new AccessViolationException("The memory of the value cannot be read.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Always <see langword="true"/>: memory says nothing of a value that is not known.
    /// </remarks>
    public bool IsKnown => true;

    /// <inheritdoc/>
    public BindingCapabilities BindingCapabilities => BindingCapabilities.GetValue | BindingCapabilities.SetValue;

    /// <inheritdoc/>
    /// <exception cref="AccessViolationException">The address space cannot read the bytes.</exception>
    public IRuntimeValue GetValue(IRuntimeSymbolResolver resolver) => Value;

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException"><paramref name="value"/> is not a runtime value of the cell's encoding.</exception>
    /// <exception cref="AccessViolationException">The address space cannot write the bytes.</exception>
    public void SetValue(IRuntimeSymbolResolver resolver, IRuntimeValue value) => Store(value, isKnown: true);

    /// <inheritdoc/>
    /// <remarks>
    /// Writes <paramref name="value"/> at <see cref="Address"/>. Whether it is known is not kept.
    /// </remarks>
    /// <exception cref="InvalidOperationException"><paramref name="value"/> is not a runtime value of the cell's encoding.</exception>
    /// <exception cref="AccessViolationException">The address space cannot write the bytes.</exception>
    public void Store(IRuntimeValue value, bool isKnown)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BlockBytesCell.Encode(value, bytes, Encoding);
        if (!Space.TryWriteRange(Address, bytes[..RecordShape.WidthOf(Encoding)]))
        {
            throw new AccessViolationException("The memory of the value cannot be written.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Does nothing: the value stays known.
    /// </remarks>
    public void Forget()
    {
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always: a value of a fixed-width intrinsic type is not callable.</exception>
    public IRuntimeValue Invoke(IRuntimeSymbolResolver resolver, IRuntimeValue[] args) => throw new NotSupportedException();
}
