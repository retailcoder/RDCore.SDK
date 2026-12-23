using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Symbols.Completion;
using System.Text.RegularExpressions;

namespace RDCore.SDK.Formatting;

/// <summary>
/// What a line break typed in a string literal makes of the two lines it leaves, and the inverse: a literal that is not closed gets its closing quote, and one
/// the break cuts in two becomes two literals joined by <c>&amp;</c> on a continued line. It is text in and text out, for whatever edits the lines.
/// </summary>
internal static partial class StringLineBreak
{
    /// <summary>
    /// The line continuations a logical line can have: it joins at most 25 physical lines, as MS-VBA has it (<strong>MS-VBAL §3.2.1</strong> leaves the length
    /// of a line to the implementation).
    /// </summary>
    internal const int MaxLineContinuations = 24;

    private const string Quote = "\"";
    private const string Continued = "\" & _";

    /// <summary>
    /// The two lines of a break, once the string literal it was typed in is closed, or split in two.
    /// </summary>
    /// <remarks>
    /// A literal is split when what is after the caret closes it. It is left as the break cut it in a directive, an <c>Attribute</c> line or a <c>Declare</c>,
    /// where a literal is not an expression, and where the logical line has no room for one more continuation. When nothing after the caret closes it, the
    /// literal
    /// gets its closing quote where the break ends the line, and what is after the caret is not changed; unless the line ends with <c> _</c>, which may be
    /// the text of the literal or a continuation.
    /// </remarks>
    /// <param name="lines">The lines of the text, the break in it.</param>
    /// <param name="line">The index of the line the break starts, 1 or more.</param>
    /// <param name="caret">Where the text that was after the caret starts on that line: what is before it is the indentation an editor gave the line.</param>
    /// <returns>The line the break ends and the line it starts; <see langword="null"/> when both stay as they are.</returns>
    public static (string Ended, string Started)? Break(string[] lines, int line, int caret)
    {
        var ended = lines[line - 1];
        if (CompletionSite.PlaceAtEndOf(ended) != LinePlace.StringLiteral)
        {
            return null;
        }

        // a comment goes on in the lines it is continued on: a quote there is its text.
        var (first, last) = ModuleIndenter.StatementAround(lines, line - 1);
        for (var above = first; above < line - 1; above++)
        {
            if (CompletionSite.PlaceAtEndOf(lines[above]) == LinePlace.Comment)
            {
                return null;
            }
        }

        var after = lines[line][caret..];
        if (!IsClosedIn(after))
        {
            return last > line - 1 ? null : (ended + Quote, lines[line]);
        }

        // the lines of the statement before the one the break ends, and those after the one it starts, are continued already.
        var continuations = line - 1 - first + (ModuleIndenter.StatementAround(lines, line).Last - line);
        return continuations >= MaxLineContinuations || TakesNoExpression().IsMatch(lines[first])
            ? null
            : (ended + Continued, lines[line][..caret] + Quote + after);
    }

    /// <summary>
    /// The line that <see cref="Break"/> split in two, whole again.
    /// </summary>
    /// <param name="ended">The first of the two lines: it ends with a string literal, a <c>&amp;</c> and a line continuation.</param>
    /// <param name="started">The line after it: it starts with a string literal.</param>
    /// <returns>
    /// The line, and where in it the break was; <see langword="null"/> when the two lines are not a string literal joined to another.
    /// </returns>
    public static (string Line, int Caret)? Join(string ended, string started)
    {
        if (Joined().Match(ended) is not { Success: true } joined)
        {
            return null;
        }

        var before = ended[..joined.Index];
        var literal = started.TrimStart(Blanks.Characters);
        return CompletionSite.PlaceAtEndOf(before) == LinePlace.StringLiteral && literal.StartsWith('"') && IsClosedIn(literal[1..])
            ? (before + literal[1..], before.Length)
            : null;
    }

    // whether a text that starts in a string literal closes it: at a quote that is not doubled.
    private static bool IsClosedIn(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '"')
            {
                continue;
            }

            if (index + 1 == text.Length || text[index + 1] != '"')
            {
                return true;
            }

            index++;
        }

        return false;
    }

    // the lines whose string literals are not expressions: a directive, an Attribute, and a Declare with its Lib and its Alias.
    [GeneratedRegex(@"^[ \t]*(?:#|Attribute[ \t]|(?:(?:Public|Private)[ \t]+)?Declare[ \t])", RegexOptions.IgnoreCase)]
    private static partial Regex TakesNoExpression();

    [GeneratedRegex(@"""[ \t]*&[ \t]+_[ \t]*$")]
    private static partial Regex Joined();
}
