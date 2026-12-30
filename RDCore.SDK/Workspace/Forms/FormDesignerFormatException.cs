using System.Globalization;
using RDCore.SDK.Forms;

namespace RDCore.SDK.Workspace.Forms;

/// <summary>
/// The reasons a form's designer data cannot be read.
/// </summary>
public enum FormDesignerFormatProblem
{
    /// <summary>
    /// The designer block of the module's text (<c>Begin</c> … <c>End</c>) has no matching <c>End</c>.
    /// </summary>
    UnterminatedBlock,

    /// <summary>
    /// The module refers to designer data in a companion <c>.frx</c> file, and no such data was supplied.
    /// </summary>
    MissingCompanion,

    /// <summary>
    /// The offset the module gives into its companion <c>.frx</c> file is outside of that file, or the length found there
    /// runs past its end.
    /// </summary>
    BlobOutOfRange,

    /// <summary>
    /// The designer data is not a compound file ([MS-CFB]), the OLE storage Microsoft Forms persists a form to.
    /// </summary>
    NotACompoundFile,

    /// <summary>
    /// The designer data is a compound file whose sector chains or directory are damaged.
    /// </summary>
    CorruptCompoundFile,

    /// <summary>
    /// The form's storage has no form stream (<c>f</c>, [MS-OFORMS] 2.1.2.1.1).
    /// </summary>
    MissingFormStream,

    /// <summary>
    /// The form stream was written by a version of Microsoft Forms this reader does not know ([MS-OFORMS] 2.2.10.1).
    /// </summary>
    UnsupportedVersion,

    /// <summary>
    /// The form stream ends before the description of its controls does.
    /// </summary>
    Truncated,

    /// <summary>
    /// A control's site names no class the form describes, or is nested deeper than the controls before it allow
    /// ([MS-OFORMS] 2.2.10.7, 2.5.13).
    /// </summary>
    InvalidControl,

    /// <summary>
    /// The sizes the sites of a parent control give their controls in its object stream (<c>o</c>) do not add up to that
    /// stream's length ([MS-OFORMS] 2.1.2.2.1).
    /// </summary>
    InvalidObjectStream,

    /// <summary>
    /// An RDForms form's document (<see cref="FormDesigner.RDFormsDocumentOf"/>), which holds its controls, is not there.
    /// </summary>
    MissingDocument,

    /// <summary>
    /// No <see cref="IFormDocumentReader"/> is registered for an RDForms form's document (<see cref="FormDesigner.Register"/>).
    /// </summary>
    NoDocumentReader,

    /// <summary>
    /// An RDForms form's document holds no form, as its <see cref="IFormDocumentReader"/> reads it.
    /// </summary>
    InvalidDocument,

    /// <summary>
    /// An RDForms form's document is in a later format than its <see cref="IFormDocumentReader"/> reads.
    /// </summary>
    LaterFormat,

    /// <summary>
    /// An RDForms form's document uses something that is reserved for a later version of RDForms: an element, an attribute or a value.
    /// </summary>
    ReservedForLaterVersion,
}

/// <summary>
/// The exception that is thrown when a form's designer data, in its module's text, in its companion <c>.frx</c> file or in its
/// RDForms document, cannot be read.
/// </summary>
public sealed class FormDesignerFormatException : SdkException
{
    /// <summary>
    /// Initializes an exception for <paramref name="problem"/>.
    /// </summary>
    /// <param name="problem">What is wrong with the designer data.</param>
    public FormDesignerFormatException(FormDesignerFormatProblem problem)
        : base(MessageOf(problem))
        => Problem = problem;

    // the problem the Microsoft Forms reader found, by the same name, with its exception as the inner one
    internal FormDesignerFormatException(MSFormsFormatException inner)
        : this(ProblemOf(inner.Problem), inner)
    {
    }

    private FormDesignerFormatException(FormDesignerFormatProblem problem, Exception inner)
        : base(MessageOf(problem), inner: inner)
        => Problem = problem;

    private FormDesignerFormatException(DocumentProblem found, Exception? inner = null)
        : base(found.ToMessage(), inner: inner)
    {
        _found = found;
        Problem = found.Problem;
        Line = found.Line;
    }

    private readonly DocumentProblem? _found;

    /// <summary>
    /// Gets what is wrong with the designer data.
    /// </summary>
    public FormDesignerFormatProblem Problem { get; }

    /// <summary>
    /// Gets the line of the RDForms document the problem is on, from 1; 0 when the problem is not on one line, or its line is not known.
    /// </summary>
    public int Line { get; }

    /// <summary>
    /// Makes the exception for a document that holds no form (<see cref="FormDesignerFormatProblem.InvalidDocument"/>).
    /// </summary>
    /// <remarks>
    /// The message names <paramref name="name"/> and the line. When <see cref="FormDesigner"/> read the document of a module, it names the document's file too.
    /// </remarks>
    /// <param name="name">
    /// The element that is there instead of a form, as the document writes it; <see langword="null"/> when no element is to blame, as in a document that is not
    /// well-formed XML.
    /// </param>
    /// <param name="line">The line it is on, from 1; 0 when it is not known, and the message has no line.</param>
    /// <returns>The exception, to be thrown by an <see cref="IFormDocumentReader"/>.</returns>
    public static FormDesignerFormatException InvalidDocument(string? name, int line = 0)
        => new(new DocumentProblem(FormDesignerFormatProblem.InvalidDocument, name, line));

    /// <summary>
    /// Makes the exception for a document in a later format than its reader reads (<see cref="FormDesignerFormatProblem.LaterFormat"/>).
    /// </summary>
    /// <remarks>
    /// The message has both formats. When <see cref="FormDesigner"/> read the document of a module, it names the document's file too.
    /// </remarks>
    /// <param name="format">The document's format, such as <c>2027.1</c>.</param>
    /// <param name="latest">The latest format the reader reads, such as <c>2026.1</c>.</param>
    /// <returns>The exception, to be thrown by an <see cref="IFormDocumentReader"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static FormDesignerFormatException LaterFormat(string format, string latest)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(latest);
        return new(new DocumentProblem(FormDesignerFormatProblem.LaterFormat, format, Line: 0, latest));
    }

    /// <summary>
    /// Makes the exception for a document that uses something reserved for a later version of RDForms
    /// (<see cref="FormDesignerFormatProblem.ReservedForLaterVersion"/>).
    /// </summary>
    /// <remarks>
    /// The message names <paramref name="name"/> and the line. When <see cref="FormDesigner"/> read the document of a module, it names the document's file too.
    /// </remarks>
    /// <param name="name">The element, the attribute or the value that is reserved, as the document writes it.</param>
    /// <param name="line">The line it is on, from 1; 0 when it is not known, and the message has no line.</param>
    /// <returns>The exception, to be thrown by an <see cref="IFormDocumentReader"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static FormDesignerFormatException ReservedForLaterVersion(string name, int line = 0)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new(new DocumentProblem(FormDesignerFormatProblem.ReservedForLaterVersion, name, line));
    }

    // the same problem, with the name of the file it is in, which a reader of the document's content does not know.
    internal FormDesignerFormatException In(string document)
        => new((_found ?? new DocumentProblem(Problem, Name: null, Line)) with { Document = document }, InnerException);

    private static FormDesignerFormatProblem ProblemOf(MSFormsFormatProblem problem) => problem switch
    {
        MSFormsFormatProblem.NotACompoundFile => FormDesignerFormatProblem.NotACompoundFile,
        MSFormsFormatProblem.CorruptCompoundFile => FormDesignerFormatProblem.CorruptCompoundFile,
        MSFormsFormatProblem.MissingFormStream => FormDesignerFormatProblem.MissingFormStream,
        MSFormsFormatProblem.UnsupportedVersion => FormDesignerFormatProblem.UnsupportedVersion,
        MSFormsFormatProblem.InvalidControl => FormDesignerFormatProblem.InvalidControl,
        MSFormsFormatProblem.InvalidObjectStream => FormDesignerFormatProblem.InvalidObjectStream,
        _ => FormDesignerFormatProblem.Truncated,
    };

    private static string MessageOf(FormDesignerFormatProblem problem) => problem switch
    {
        FormDesignerFormatProblem.UnterminatedBlock => Exceptions.FormDesigner_UnterminatedBlock,
        FormDesignerFormatProblem.MissingCompanion => Exceptions.FormDesigner_MissingCompanion,
        FormDesignerFormatProblem.BlobOutOfRange => Exceptions.FormDesigner_BlobOutOfRange,
        FormDesignerFormatProblem.NotACompoundFile => Exceptions.FormDesigner_NotACompoundFile,
        FormDesignerFormatProblem.CorruptCompoundFile => Exceptions.FormDesigner_CorruptCompoundFile,
        FormDesignerFormatProblem.MissingFormStream => Exceptions.FormDesigner_MissingFormStream,
        FormDesignerFormatProblem.UnsupportedVersion => Exceptions.FormDesigner_UnsupportedVersion,
        FormDesignerFormatProblem.InvalidControl => Exceptions.FormDesigner_InvalidControl,
        FormDesignerFormatProblem.InvalidObjectStream => Exceptions.FormDesigner_InvalidObjectStream,
        FormDesignerFormatProblem.MissingDocument => Exceptions.FormDesigner_MissingDocument,
        FormDesignerFormatProblem.NoDocumentReader => Exceptions.FormDesigner_NoDocumentReader,
        FormDesignerFormatProblem.InvalidDocument => Exceptions.FormDesigner_InvalidDocument,
        // with no word on what is later, the document as a whole is.
        FormDesignerFormatProblem.LaterFormat or FormDesignerFormatProblem.ReservedForLaterVersion
            => string.Format(CultureInfo.CurrentUICulture, Exceptions.FormDesigner_ReservedForLaterVersion, Exceptions.FormDesigner_Document),
        _ => Exceptions.FormDesigner_Truncated,
    };

    // what is wrong with a document: Name is the element, attribute or value it is about, or the document's format, with the Latest that is read.
    private sealed record class DocumentProblem(FormDesignerFormatProblem Problem, string? Name, int Line, string? Latest = null)
    {
        public string? Document { get; init; }

        public string ToMessage()
        {
            var culture = CultureInfo.CurrentUICulture;
            var document = Document ?? Exceptions.FormDesigner_Document;
            if (Problem is FormDesignerFormatProblem.LaterFormat && Latest is not null)
            {
                return string.Format(culture, Exceptions.FormDesigner_LaterFormat, document, Name, Latest);
            }

            var sentence = Problem switch
            {
                FormDesignerFormatProblem.ReservedForLaterVersion when Name is not null => string.Format(culture, Exceptions.FormDesigner_ReservedForLaterVersion, Name),
                FormDesignerFormatProblem.InvalidDocument when Name is not null => string.Format(culture, Exceptions.FormDesigner_NotAForm, Name),
                _ => MessageOf(Problem),
            };

            return Line > 0 ? string.Format(culture, Exceptions.FormDesigner_AtLine, document, Line, sentence)
                : Document is not null ? string.Format(culture, Exceptions.FormDesigner_InDocument, document, sentence)
                : sentence;
        }
    }
}
