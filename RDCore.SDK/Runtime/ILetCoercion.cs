using RDCore.SDK.Model.Types.Abstract;

namespace RDCore.SDK.Runtime;

/// <summary>
/// Let-coerces (<strong>MS-VBAL §5.5.1.2</strong>) the values a program gives to an object that is not written in RD-VBA, such as a control of a form, to the
/// types the object needs.
/// </summary>
/// <remarks>
/// <para>
/// A value reaches such an object as the program holds it when nothing says what type it is read as: any argument of a late-bound call,
/// such as the value assigned to the <c>Left</c> of a control held <c>As Object</c>, and an argument declared <c>Variant</c>, such as an index. Only the object
/// knows then that it needs a <c>Single</c> or a <c>Long</c>.
/// </para>
/// <para>
/// The runtime implements it, for one program: a <c>String</c> is read, and a number or a date is written as text, by the program's
/// <see cref="RegionalSettings"/>, never by the culture of the thread or of the machine. It keeps no state, and any thread may call it.
/// </para>
/// </remarks>
public interface ILetCoercion
{
    /// <summary>
    /// Let-coerces <paramref name="value"/> to <paramref name="type"/>, as an assignment of a <c>Variant</c> that holds the value to a variable of that
    /// declared type does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Values are the .NET values automation has: <see langword="null"/> is <c>Empty</c>, <see cref="DBNull"/> is <c>Null</c>, a <see cref="DateTime"/> is a
    /// <c>Date</c>, a <see cref="System.Runtime.InteropServices.CurrencyWrapper"/> is a <c>Currency</c>, a <see cref="decimal"/> is a <c>Decimal</c>, and an
    /// <see cref="System.Runtime.InteropServices.ErrorWrapper"/> is an <c>Error</c>.
    /// </para>
    /// <para>
    /// What each kind of value is let-coerced to is <strong>MS-VBAL §5.5.1.2.1</strong> (a number), <strong>§5.5.1.2.2</strong> (a <c>Boolean</c>),
    /// <strong>§5.5.1.2.3</strong> (a <c>Date</c>), <strong>§5.5.1.2.4</strong> (a <c>String</c>), <strong>§5.5.1.2.6</strong> (an array of <c>Byte</c>, to a
    /// <c>String</c>), <strong>§5.5.1.2.9</strong> (an <c>Error</c>), <strong>§5.5.1.2.10</strong> (<c>Null</c>) and <strong>§5.5.1.2.11</strong>
    /// (<c>Empty</c>).
    /// </para>
    /// <para>
    /// An object, or <c>Nothing</c>, is error 13: an object's default member (<strong>§5.5.1.2.13</strong>) is the caller's to read first. An argument
    /// that was left out is not a value: the caller answers it, and does not ask.
    /// </para>
    /// </remarks>
    /// <param name="value">The value, as the program gave it.</param>
    /// <param name="type">The type to let-coerce it to: a numeric type (<see cref="VBNumericType"/>), <c>Boolean</c>, <c>Date</c> or <c>String</c>.</param>
    /// <param name="result">
    /// The value as the .NET value of <paramref name="type"/>, such as a <see cref="float"/> for a <c>Single</c>; <see langword="null"/> when the method
    /// returns an error.
    /// </param>
    /// <returns>
    /// 0 when the value was let-coerced; otherwise the number of the run-time error the coercion raises, <c>Err.Number</c>: 6 (Overflow), 13 (Type mismatch)
    /// or 94 (Invalid use of Null).
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> is none of those types: a defect of the caller, not of the program.</exception>
    int LetCoerce(object? value, VBType type, out object? result);
}
