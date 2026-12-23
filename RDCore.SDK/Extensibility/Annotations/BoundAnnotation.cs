using RDCore.SDK.Model.AST.Abstract;
using RDCore.SDK.Model.AST.Expressions;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Symbols.Operators;
using RDCore.SDK.Model.Values.Intrinsic;
using System.Collections.Immutable;

namespace RDCore.SDK.Extensibility.Annotations;

/// <summary>
/// An annotation of the code read against its declaration (<see cref="AnnotationDeclaration.Bind"/>, <see cref="AnnotationCatalogue.Bind"/>): each argument
/// passed to its parameter and read by the kind the parameter takes, and every way the arguments differ from the declaration.
/// </summary>
/// <remarks>
/// The arguments go to the parameters by position; an argument after the last parameter goes to it when it repeats, and is superfluous otherwise. A
/// superfluous argument is ignored, as the rest of a comment is: it is listed (<see cref="Mismatches"/>), for an editor to point at, and the annotation is
/// valid without it. A consumer reads the arguments by parameter (<see cref="ArgumentOf"/>, <see cref="ArgumentsOf"/>) only when none is missing or of the
/// wrong kind (<see cref="IsValid"/>), and reports each of its <see cref="Errors"/> otherwise. A tool that works on what is written, mismatches included, reads
/// <see cref="Arguments"/>.
/// <para>
/// Words that follow an argument and continue it as an expression are part of what the parser reads (<c>'@Authorize "Admins" and nobody else</c> is read
/// as <c>"Admins" and nobody</c>, then the comment <c>else</c>). The declaration says where the argument ends (<strong>RD-VBAL §3.0.1.1.1</strong>): when
/// the first error is an argument of the wrong kind, and the shortest run of words it begins with is of that kind, the argument is that run, and
/// everything after it, later arguments included, is the comment (<see cref="CutAt"/>). This applies only when all of the following hold:
/// </para>
/// <list type="bullet">
/// <item>
/// the annotation is the last one of its comment, no <c>@</c> that could begin another is written after its name there (an annotation the parser did
/// not reach must not be lost silently), and no parenthesis closes its arguments (<see cref="AnnotationTriviaNode.HasOpenEnd"/>);
/// </item>
/// <item>a blank separates the run from the operator or the opening parenthesis after it: <c>orders (paged)</c> is <c>orders</c>, then a note;</item>
/// <item>no required parameter is left without an argument;</item>
/// <item>the run is not an empty string;</item>
/// <item>
/// the parameter does not take an <see cref="AnnotationArgumentKind.ErrorNumber"/> or an <see cref="AnnotationArgumentKind.Expression"/>, which are read
/// whole.
/// </item>
/// </list>
/// </remarks>
public sealed class BoundAnnotation
{
    internal BoundAnnotation(AnnotationTriviaNode annotation, AnnotationDeclaration declaration)
    {
        var (arguments, mismatches) = Read(annotation, declaration);
        if (Shortened(annotation, declaration, mismatches) is { } shortened)
        {
            (annotation, CutAt) = shortened;
            (arguments, mismatches) = Read(annotation, declaration);
        }

        Annotation = annotation;
        Declaration = declaration;
        Arguments = arguments;
        Mismatches = mismatches;
        Errors = [.. Mismatches.Where(mismatch => mismatch.Kind is not AnnotationArgumentMismatchKind.Superfluous)];
    }

    // each argument with its parameter, and every way they differ from the declaration.
    private static (ImmutableArray<AnnotationArgument> Arguments, ImmutableArray<AnnotationArgumentMismatch> Mismatches) Read(
        AnnotationTriviaNode annotation, AnnotationDeclaration declaration)
    {
        var parameters = declaration.Parameters;
        ImmutableArray<AnnotationArgument> arguments = [.. annotation.Children.Select((node, index) => new AnnotationArgument(index, node,
            index < parameters.Length ? parameters[index] : parameters is [.., { Repeats: true } last] ? last : null))];

        var mismatches = ImmutableArray.CreateBuilder<AnnotationArgumentMismatch>();
        foreach (var argument in arguments)
        {
            if (argument.Parameter is null)
            {
                mismatches.Add(new(AnnotationArgumentMismatchKind.Superfluous, null, argument, argument.Range));
            }
            else if (argument.IsLeftOut)
            {
                // a gap in a repeated list is a hole the consumer reads by position; a gap where a required parameter is, is a missing argument.
                if (!argument.Parameter.IsOptional && !argument.Parameter.Repeats)
                {
                    mismatches.Add(new(AnnotationArgumentMismatchKind.Missing, argument.Parameter, argument, argument.Range));
                }
            }
            else if (!argument.MatchesKind)
            {
                mismatches.Add(new(AnnotationArgumentMismatchKind.WrongKind, argument.Parameter, argument, argument.Range));
            }
        }

        for (var index = arguments.Length; index < declaration.MinArguments; index++)
        {
            mismatches.Add(new(AnnotationArgumentMismatchKind.Missing, parameters[index], null, annotation.SourceLocation.Range));
        }

        return (arguments, mismatches.ToImmutable());
    }

    // RD-VBAL 3.0.1.1.1: the annotation as it reads when the words after an argument are the comment's, and what follows that argument; null when it
    // reads as it is written. Anything not known keeps the reading as written, which refuses.
    private static (AnnotationTriviaNode Annotation, string CutAt)? Shortened(
        AnnotationTriviaNode annotation, AnnotationDeclaration declaration, ImmutableArray<AnnotationArgumentMismatch> mismatches)
    {
        if (!annotation.HasOpenEnd
            || mismatches.FirstOrDefault(mismatch => mismatch.Kind is not AnnotationArgumentMismatchKind.Superfluous)
                is not { Kind: AnnotationArgumentMismatchKind.WrongKind, Parameter: { } parameter, Argument: { } argument }
            || !MayBeShortened(parameter.Takes)
            || argument.Index + 1 < declaration.MinArguments
            || FirstOperandOf(argument.Node, argument.Index == 0) is not { } first
            // an empty string can ask for nothing at all ('@Authorize "" is any signed-in user): it is not read out of a longer expression.
            || first.Operand is LiteralExpressionNode { StaticValue: VBStringValue { Value.Length: 0 } }
            || !new AnnotationArgument(argument.Index, first.Operand, parameter).MatchesKind)
        {
            return null;
        }

        var written = annotation.SourceLocation;
        var shortened = annotation with
        {
            Children = [.. annotation.Children.Take(argument.Index), first.Operand],
            SourceLocation = new SourceLocation(written.Uri, new SourceRange(written.Range.Start, first.End)),
        };
        return (shortened, first.Follower);
    }

    // the kinds whose argument words can end. The others take an expression: the shortest run of vbObjectError + 513 would name another error, and that
    // of 2 * 3 another value.
    private static bool MayBeShortened(AnnotationArgumentKind takes)
        => takes is not (AnnotationArgumentKind.ErrorNumber or AnnotationArgumentKind.Expression);

    // the shortest run of words an argument begins with: the leftmost part of the expression that a blank ends, before an operator or the parenthesis of
    // a note, and what follows it there; null for an argument no blank divides. A first argument in parentheses is what they enclose, as '@A ("x") alone
    // is the list "x".
    private static (SyntaxNode Operand, SourcePosition End, string Follower)? FirstOperandOf(SyntaxNode argument, bool isFirst)
    {
        SyntaxNode? operand = null;
        var follower = string.Empty;
        for (var node = argument; LeftmostPartOf(node) is { } step; node = step.Part)
        {
            if (step.Written is { } written && !(written.Range.Start <= step.Part.SourceLocation.Range.End))
            {
                operand = step.Part;
                follower = step.Token;
            }
        }

        if (operand is null)
        {
            return null;
        }

        var end = operand.SourceLocation.Range.End;
        operand = operand switch
        {
            VBUnaryOperatorExpressionNode { Token: OperatorSymbolNames.UnaryArithmeticPrecedenceOp } parentheses when isFirst => parentheses.Operand,
            // the parser says on a callee how many arguments it is called with; alone it is a name like any other.
            SimpleNameExpressionNode { IndexArgumentCount: not null } name => name with { IndexArgumentCount = null },
            _ => operand,
        };

        return (operand, end, follower);
    }

    // what an expression begins with, what is written after that part, and where (null when nothing can stand between them, or it is not known).
    private static (ExpressionNode Part, string Token, SourceLocation? Written)? LeftmostPartOf(SyntaxNode node) => node switch
    {
        VBBinaryOperatorExpressionNode operation => (operation.Left, operation.Token, operation.OperatorLocation),
        IndexExpressionNode call => (call.Callee, "(", call.OpenParenthesisLocation),
        MemberAccessExpressionNode { Owner: { } owner } => (owner, ".", null),
        DictionaryAccessExpressionNode { Owner: { } owner } => (owner, "!", null),
        _ => null,
    };

    /// <summary>
    /// The annotation as read: the parser's own node when its arguments were not shortened; else a copy whose arguments and range end where the comment
    /// begins (<strong>RD-VBAL §3.0.1.1.1</strong>).
    /// </summary>
    /// <remarks>
    /// A copy is not one of the parse's trivia: don't look it up there by reference.
    /// </remarks>
    public AnnotationTriviaNode Annotation { get; }

    /// <summary>
    /// Where the annotation was cut (<strong>RD-VBAL §3.0.1.1.1</strong>): what follows its last argument, the token of an operator as the tree has it
    /// (<see cref="Model.Tokens"/>, such as <c>&amp;</c> or <c>And</c>), or <c>(</c> for a note in parentheses. <see langword="null"/> when the annotation
    /// reads as written.
    /// </summary>
    /// <remarks>
    /// A consumer for which a value joined from several words would be a mistake can refuse the annotation: <c>'@KeptMachine game &amp; player</c> reads
    /// as <c>game</c>, and the <c>&amp;</c> here says that more was joined to it.
    /// </remarks>
    public string? CutAt { get; }

    /// <summary>
    /// Its declaration.
    /// </summary>
    public AnnotationDeclaration Declaration { get; }

    /// <summary>
    /// Every argument, in the order it is written, each with its parameter and whether it is of the kind the parameter takes.
    /// </summary>
    public ImmutableArray<AnnotationArgument> Arguments { get; }

    /// <summary>
    /// Every way the arguments differ from the declaration: each argument that is superfluous, of the wrong kind, or left out before a written one (a gap,
    /// <c>'@Annotation , "b"</c>) where the parameter is required and does not repeat, in the order they are written; then a missing argument for each
    /// required parameter after the last argument written, in the order of the parameters. Empty when they match.
    /// </summary>
    public ImmutableArray<AnnotationArgumentMismatch> Mismatches { get; }

    /// <summary>
    /// The mismatches that make the annotation invalid (<see cref="IsValid"/>): each missing argument and each argument of the wrong kind, in the order of
    /// <see cref="Mismatches"/>, superfluous arguments left out (they are ignored, as the rest of a comment is). Empty when the arguments can be read.
    /// </summary>
    /// <remarks>
    /// A consumer that refuses an invalid annotation reports these; an editor that points at every difference reports <see cref="Mismatches"/>.
    /// </remarks>
    public ImmutableArray<AnnotationArgumentMismatch> Errors { get; }

    /// <summary>
    /// Whether the arguments can be read by parameter: none is missing or of the wrong kind (<see cref="Errors"/> is empty). A superfluous argument is
    /// ignored: it is a mismatch an editor can report, and the annotation is still valid.
    /// </summary>
    public bool IsValid => Errors.IsEmpty;

    /// <summary>
    /// The argument of a parameter that does not repeat.
    /// </summary>
    /// <param name="parameter">The name of the parameter, as the declaration writes it (<see cref="AnnotationParameter.Name"/>); case matters.</param>
    /// <returns>
    /// The argument; <see langword="null"/> when the parameter is optional and its argument is not written, or is left out before a written one
    /// (<c>'@Service , "Transient"</c> has no name).
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The declaration has no parameter of that name, or the parameter repeats, whose arguments <see cref="ArgumentsOf"/> gives.
    /// </exception>
    /// <exception cref="InvalidOperationException">An argument is missing or of the wrong kind (<see cref="IsValid"/>).</exception>
    public AnnotationArgument? ArgumentOf(string parameter)
    {
        var position = PositionOf(parameter);
        if (Declaration.Parameters[position].Repeats)
        {
            throw new ArgumentException($"Parameter '{parameter}' of '@{Declaration.Name} repeats: read its arguments with ArgumentsOf.", nameof(parameter));
        }

        return ArgumentsAt(position) is [var argument] ? argument : null;
    }

    /// <summary>
    /// The arguments of a parameter, in the order they are written: the list of one that repeats; one argument, or none when it is optional and left out, for
    /// one that does not.
    /// </summary>
    /// <remarks>
    /// A list keeps each argument left out between two written ones as a hole, so that each value keeps its position: <c>'@TestCase 1, , 3</c> gives three
    /// arguments, the second one left out (<see cref="AnnotationArgument.IsLeftOut"/>), whose value accessors throw.
    /// </remarks>
    /// <param name="parameter">The name of the parameter, as the declaration writes it (<see cref="AnnotationParameter.Name"/>); case matters.</param>
    /// <exception cref="ArgumentException">The declaration has no parameter of that name.</exception>
    /// <exception cref="InvalidOperationException">An argument is missing or of the wrong kind (<see cref="IsValid"/>).</exception>
    public ImmutableArray<AnnotationArgument> ArgumentsOf(string parameter) => ArgumentsAt(PositionOf(parameter));

    // the arguments passed to the parameter at a position: the one written there, and every one after it when it repeats (it is the last: the declaration
    // is well-formed, which Bind requires).
    private ImmutableArray<AnnotationArgument> ArgumentsAt(int position)
    {
        if (!IsValid)
        {
            throw new InvalidOperationException(
                $"An argument of '@{Annotation.Name} is missing or of the wrong kind: report its Errors instead.");
        }

        return Declaration.Parameters[position].Repeats ? Arguments[Math.Min(position, Arguments.Length)..]
            : position < Arguments.Length && !Arguments[position].IsLeftOut ? [Arguments[position]]
            : [];
    }

    private int PositionOf(string parameter)
        => Array.FindIndex(Declaration.Parameters, declared => string.Equals(declared.Name, parameter, StringComparison.Ordinal)) is var position and >= 0
            ? position
            : throw new ArgumentException($"'@{Declaration.Name} has no parameter named '{parameter}'.", nameof(parameter));
}
