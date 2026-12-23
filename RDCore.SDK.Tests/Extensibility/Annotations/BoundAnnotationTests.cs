using RDCore.SDK.Extensibility.Annotations;
using RDCore.SDK.Model;
using RDCore.SDK.Model.AST.Abstract;
using RDCore.SDK.Model.AST.Expressions;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Symbols.Operators;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Intrinsic;

namespace RDCore.SDK.Tests.Extensibility.Annotations;

/// <summary>
/// An annotation of the code read against its declaration (<see cref="AnnotationDeclaration.Bind"/>, <see cref="AnnotationCatalogue.Bind"/>): each argument
/// read by the kind its parameter takes, and every missing, superfluous or wrong-kind argument reported where it is written. The annotations are built as
/// the parser builds them: each argument an expression node of its own, on the annotation's line, a negative number folded into its literal.
/// </summary>
[TestClass]
public sealed class BoundAnnotationTests
{
    private static readonly Uri File = new("file:///c:/ws/Module1.bas");
    private static int _next;

    private static SyntaxNodeId Id() => new(File.ToString(), [Interlocked.Increment(ref _next)]);

    // the n-th argument of the line is written at columns 10n to 10n + 8, so that each one's range is its own.
    private static SourceLocation At(int column, int length = 8) => new() { Uri = File, Range = new SourceRange(3, column, 3, column + length) };

    private static SourceRange RangeOf(int argument) => new(3, 10 * (argument + 1), 3, 10 * (argument + 1) + 8);

    private static AnnotationTriviaNode Annotation(string name, params Func<SourceLocation, ExpressionNode>[] arguments)
        => new(Id(), At(0, 10 * (arguments.Length + 1)), name, [.. arguments.Select((argument, index) => (SyntaxNode)argument(At(10 * (index + 1))))]);

    private static Func<SourceLocation, ExpressionNode> Str(string value) => at => new LiteralExpressionNode(Id(), at, new VBStringValue(value));

    private static Func<SourceLocation, ExpressionNode> Lit(VBTypedValue value) => at => new LiteralExpressionNode(Id(), at, value);

    private static Func<SourceLocation, ExpressionNode> Name(string name) => at => new SimpleNameExpressionNode(Id(), at, name);

    private static Func<SourceLocation, ExpressionNode> Member(string owner, string member)
        => at => new MemberAccessExpressionNode(Id(), at, new SimpleNameExpressionNode(Id(), at, owner), new SimpleNameExpressionNode(Id(), at, member));

    private static Func<SourceLocation, ExpressionNode> Binary(
        string token, Func<SourceLocation, ExpressionNode> left, Func<SourceLocation, ExpressionNode> right)
        => at => new VBBinaryOperatorExpressionNode(token, Id(), at, [left(at), right(at)]);

    private static Func<SourceLocation, ExpressionNode> Unary(string token, Func<SourceLocation, ExpressionNode> operand)
        => at => new VBUnaryOperatorExpressionNode(token, Id(), at, [operand(at)]);

    private static AnnotationParameter Required(string name, AnnotationArgumentKind takes) => new() { Name = name, Takes = takes };

    private static AnnotationParameter Optional(string name, AnnotationArgumentKind takes) => new() { Name = name, Takes = takes, IsOptional = true };

    private static AnnotationDeclaration Declared(string name, params AnnotationParameter[] parameters)
        => new() { Name = name, Targets = AnnotationTargets.Member, Parameters = parameters };

    // RDWeb's '@Authorize: one optional policy, a string.
    private static readonly AnnotationDeclaration Authorize = Declared("Authorize", Optional("Policy", AnnotationArgumentKind.Text));

    // the core extension's '@MemberAttribute: a name, then one or more literals.
    private static readonly AnnotationDeclaration MemberAttribute = Declared("MemberAttribute",
        Required("Attribute", AnnotationArgumentKind.Identifier), Required("Values", AnnotationArgumentKind.Literal) with { Repeats = true });

    [TestMethod]
    [DataRow(AnnotationArgumentKind.Text, true, DisplayName = "Text: '@Annotation(\"orders\")")]
    [DataRow(AnnotationArgumentKind.Text, false, DisplayName = "Text: '@Annotation orders")]
    [DataRow(AnnotationArgumentKind.Identifier, true, DisplayName = "Identifier: '@Annotation(\"orders\")")]
    [DataRow(AnnotationArgumentKind.Identifier, false, DisplayName = "Identifier: '@Annotation orders")]
    [DataRow(AnnotationArgumentKind.DiagnosticCode, true, DisplayName = "DiagnosticCode: '@Annotation(\"orders\")")]
    [DataRow(AnnotationArgumentKind.DiagnosticCode, false, DisplayName = "DiagnosticCode: '@Annotation orders")]
    public void ANameAndAStringThatWritesIt_AreTheSameTextArgument(AnnotationArgumentKind takes, bool asString)
    {
        var declared = Declared("Annotation", Required("Value", takes));

        var bound = declared.Bind(Annotation("Annotation", asString ? Str("orders") : Name("orders")));

        Assert.IsTrue(bound.IsValid);
        Assert.IsEmpty(bound.Mismatches);
        Assert.AreEqual("orders", bound.ArgumentOf("Value")!.Text);
    }

    [TestMethod]
    public void ARepeatedLiteralParameter_TakesEveryArgumentAfterIt()
    {
        var bound = MemberAttribute.Bind(Annotation("MemberAttribute", Name("VB_UserMemId"), Lit(new VBIntegerValue(-4)), Lit(VBBooleanValue.True)));

        Assert.IsTrue(bound.IsValid);
        Assert.AreEqual("VB_UserMemId", bound.ArgumentOf("Attribute")!.Text);
        CollectionAssert.AreEqual(new VBTypedValue[] { new VBIntegerValue(-4), VBBooleanValue.True },
            bound.ArgumentsOf("Values").Select(argument => argument.Value).ToArray());
    }

    [TestMethod]
    public void ANumberArgument_IsTheLiteralsValue_OfItsOwnType()
    {
        var weight = Declared("Weight", Required("Value", AnnotationArgumentKind.Number));

        var bound = weight.Bind(Annotation("Weight", Lit(new VBDoubleValue(-1.5))));

        Assert.AreEqual(new VBDoubleValue(-1.5), bound.ArgumentOf("Value")!.Value);
    }

    [TestMethod]
    [DataRow("13", 13, DisplayName = "a number")]
    [DataRow("-1", -1, DisplayName = "a negative number (the parser folds its sign into the literal)")]
    [DataRow("&H8000&", 32768, DisplayName = "a Long literal")]
    [DataRow("13#", 13, DisplayName = "a whole Double literal")]
    [DataRow("VBR00013", 13, DisplayName = "a run-time error's code")]
    [DataRow("vbr00013", 13, DisplayName = "a run-time error's code, in another case")]
    [DataRow("vbObjectError + 513", null, DisplayName = "a constant expression: the language's to evaluate")]
    [DataRow("(13)", null, DisplayName = "a literal in parentheses: the language's to evaluate")]
    [DataRow("MY_ERROR", null, DisplayName = "a constant of the project: the language's to evaluate")]
    [DataRow("RDC01001", null, DisplayName = "a code of another prefix: a name the language resolves")]
    [DataRow("13.5", null, DisplayName = "a number that is not whole")]
    [DataRow("3000000000#", null, DisplayName = "a number past a Long")]
    public void AnErrorNumberArgument_IsAConstantExpression_WhoseNumberIsReadOnlyWhereItIsWrittenAsOne(string written, int? expected)
    {
        Func<SourceLocation, ExpressionNode> argument = written switch
        {
            "13" => Lit(new VBIntegerValue(13)),
            "-1" => Lit(new VBIntegerValue(-1)),
            "&H8000&" => Lit(new VBLongValue(32768)),
            "13#" => Lit(new VBDoubleValue(13)),
            "vbObjectError + 513" => Binary(Tokens.AdditionOp, Name("vbObjectError"), Lit(new VBIntegerValue(513))),
            "(13)" => Unary(OperatorSymbolNames.UnaryLetCoerceOp, Lit(new VBIntegerValue(13))),
            "13.5" => Lit(new VBDoubleValue(13.5)),
            "3000000000#" => Lit(new VBDoubleValue(3e9)),
            _ => Name(written),
        };

        var bound = Declared("ExpectedError", Required("Error", AnnotationArgumentKind.ErrorNumber)).Bind(Annotation("ExpectedError", argument));

        Assert.IsTrue(bound.IsValid, "a constant expression is of its kind, whether or not the SDK reads its number");
        Assert.AreEqual(expected, bound.ArgumentOf("Error")!.ErrorNumber);
    }

    [TestMethod]
    [DataRow(AnnotationArgumentKind.Text, "number", DisplayName = "Text: a number ('@Authorize 42)")]
    [DataRow(AnnotationArgumentKind.Text, "sum of a string", DisplayName = "Text: an expression")]
    [DataRow(AnnotationArgumentKind.Identifier, "member", DisplayName = "Identifier: a member access")]
    [DataRow(AnnotationArgumentKind.DiagnosticCode, "number", DisplayName = "DiagnosticCode: a number")]
    [DataRow(AnnotationArgumentKind.Number, "string", DisplayName = "Number: a string")]
    [DataRow(AnnotationArgumentKind.Number, "boolean", DisplayName = "Number: True")]
    [DataRow(AnnotationArgumentKind.Number, "name", DisplayName = "Number: a name")]
    [DataRow(AnnotationArgumentKind.Literal, "name", DisplayName = "Literal: a name")]
    [DataRow(AnnotationArgumentKind.Literal, "unknown", DisplayName = "Literal: a literal the parser could not read")]
    [DataRow(AnnotationArgumentKind.ErrorNumber, "string", DisplayName = "ErrorNumber: a string")]
    [DataRow(AnnotationArgumentKind.ErrorNumber, "member", DisplayName = "ErrorNumber: a member access")]
    [DataRow(AnnotationArgumentKind.ErrorNumber, "sum of a string", DisplayName = "ErrorNumber: a sum with a string")]
    public void AnArgumentOfTheWrongKind_IsReportedAtItsRange_AndNeverReadAsAValue(AnnotationArgumentKind takes, string written)
    {
        Func<SourceLocation, ExpressionNode> argument = written switch
        {
            "name" => Name("Admins"),
            "number" => Lit(new VBIntegerValue(42)),
            "string" => Str("42"),
            "member" => Member("Foo", "Bar"),
            "boolean" => Lit(VBBooleanValue.True),
            "unknown" => Lit(VBUnknownValue.DefaultValue),
            _ => Binary(Tokens.AdditionOp, Name("vbObjectError"), Str("1")),
        };
        var declared = Declared("Annotation", Optional("First", takes), Optional("Second", AnnotationArgumentKind.Text));

        var bound = declared.Bind(Annotation("Annotation", argument, Str("fine")));

        Assert.IsFalse(bound.IsValid);
        var mismatch = bound.Mismatches.Single();
        Assert.AreEqual(AnnotationArgumentMismatchKind.WrongKind, mismatch.Kind);
        Assert.AreSame(declared.Parameters[0], mismatch.Parameter);
        Assert.AreSame(bound.Arguments[0], mismatch.Argument);
        Assert.AreEqual(RangeOf(0), mismatch.Range);
        Assert.IsFalse(bound.Arguments[0].MatchesKind);
        Assert.IsTrue(bound.Arguments[1].MatchesKind);
        Assert.AreEqual("fine", bound.Arguments[1].Text, "an argument of its kind is read, whatever its neighbours");
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = takes switch
        {
            AnnotationArgumentKind.Number or AnnotationArgumentKind.Literal => (object)bound.Arguments[0].Value,
            AnnotationArgumentKind.ErrorNumber => bound.Arguments[0].ErrorNumber,
            _ => bound.Arguments[0].Text,
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => bound.ArgumentOf("Second"), "an annotation that does not match is never read by parameter");
    }

    [TestMethod]
    public void AnArgumentAfterTheLastParameter_IsSuperfluous_AtItsRange_AndIgnored()
    {
        var bound = Authorize.Bind(Annotation("Authorize", Str(""), Str("Admins"), Lit(new VBIntegerValue(42))));

        CollectionAssert.AreEqual(new[] { AnnotationArgumentMismatchKind.Superfluous, AnnotationArgumentMismatchKind.Superfluous },
            bound.Mismatches.Select(mismatch => mismatch.Kind).ToArray(), "a superfluous argument of any form is superfluous, and of no kind");
        CollectionAssert.AreEqual(new[] { RangeOf(1), RangeOf(2) }, bound.Mismatches.Select(mismatch => mismatch.Range).ToArray());
        Assert.IsTrue(bound.Mismatches.All(mismatch => mismatch.Parameter is null));
        Assert.IsNull(bound.Arguments[1].Parameter);
        Assert.ThrowsExactly<InvalidOperationException>(() => bound.Arguments[1].Text);
        Assert.IsTrue(bound.IsValid, "the rest of the comment is ignored");
        Assert.IsEmpty(bound.Errors);
        Assert.AreEqual(string.Empty, bound.ArgumentOf("Policy")!.Text, "'@Authorize(\"\", \"Admins\") is '@Authorize(\"\")");
    }

    // an argument left out before a written one, as the parser reads it: '@Service , "T".
    private static Func<SourceLocation, ExpressionNode> Gap() => at => new MissingArgumentNode(Id(), at);

    [TestMethod]
    public void AnOptionalArgumentLeftOutBeforeAWrittenOne_HasNoArgument_AndNoMismatch()
    {
        var service = Declared("Service", Optional("Name", AnnotationArgumentKind.Text), Optional("Lifetime", AnnotationArgumentKind.Text));

        var bound = service.Bind(Annotation("Service", Gap(), Str("Transient")));

        Assert.IsEmpty(bound.Mismatches);
        Assert.IsTrue(bound.Arguments[0].IsLeftOut);
        Assert.IsNull(bound.ArgumentOf("Name"));
        Assert.IsEmpty(bound.ArgumentsOf("Name"));
        Assert.AreEqual("Transient", bound.ArgumentOf("Lifetime")!.Text);
    }

    [TestMethod]
    public void ARequiredArgumentLeftOutBeforeAWrittenOne_IsMissing_AtItsGap()
    {
        var declared = Declared("Annotation", Required("Attribute", AnnotationArgumentKind.Identifier), Required("Value", AnnotationArgumentKind.Text));

        var bound = declared.Bind(Annotation("Annotation", Gap(), Str("x")));

        var error = bound.Errors.Single();
        Assert.AreEqual(AnnotationArgumentMismatchKind.Missing, error.Kind);
        Assert.AreSame(declared.Parameters[0], error.Parameter);
        Assert.AreSame(bound.Arguments[0], error.Argument);
        Assert.AreEqual(RangeOf(0), error.Range);
        Assert.HasCount(1, bound.Mismatches, "a gap is missing, never also of the wrong kind");
    }

    [TestMethod]
    public void AnArgumentLeftOutInARepeatedList_IsAHole_AndTheOthersKeepTheirPositions()
    {
        var testCase = Declared("TestCase", Required("Values", AnnotationArgumentKind.Literal) with { Repeats = true });

        var bound = testCase.Bind(Annotation("TestCase", Lit(new VBIntegerValue(1)), Gap(), Lit(new VBIntegerValue(3))));

        Assert.IsTrue(bound.IsValid);
        Assert.IsEmpty(bound.Mismatches);
        var values = bound.ArgumentsOf("Values");
        CollectionAssert.AreEqual(new[] { false, true, false }, values.Select(value => value.IsLeftOut).ToArray());
        Assert.AreEqual(new VBIntegerValue(1), values[0].Value);
        Assert.AreEqual(new VBIntegerValue(3), values[2].Value);
        Assert.ThrowsExactly<InvalidOperationException>(() => values[1].Value);
    }

    [TestMethod]
    public void AWrongKindArgument_IsAnError_AndASuperfluousOne_IsNot()
    {
        var bound = Authorize.Bind(Annotation("Authorize", Lit(new VBIntegerValue(42)), Str("Admins")));

        CollectionAssert.AreEqual(new[] { AnnotationArgumentMismatchKind.WrongKind, AnnotationArgumentMismatchKind.Superfluous },
            bound.Mismatches.Select(mismatch => mismatch.Kind).ToArray());
        Assert.AreSame(bound.Mismatches[0], bound.Errors.Single());
        Assert.IsFalse(bound.IsValid);
    }

    [TestMethod]
    public void EachRequiredParameterWithNoArgument_IsMissing_AtTheAnnotation()
    {
        var annotation = Annotation("MemberAttribute");

        var bound = MemberAttribute.Bind(annotation);

        Assert.IsTrue(bound.Mismatches.All(mismatch => mismatch.Kind is AnnotationArgumentMismatchKind.Missing && mismatch.Argument is null
            && mismatch.Range == annotation.SourceLocation.Range));
        CollectionAssert.AreEqual(MemberAttribute.Parameters, bound.Mismatches.Select(mismatch => mismatch.Parameter).ToArray(),
            "a required parameter that repeats needs one argument too");
        Assert.IsFalse(bound.IsValid);
        CollectionAssert.AreEqual(bound.Mismatches, bound.Errors, "a missing argument makes the annotation invalid");
        Assert.ThrowsExactly<InvalidOperationException>(() => bound.ArgumentOf("Attribute"));
    }

    [TestMethod]
    public void AnOptionalParameterLeftOut_HasNoArgument_AndARepeatedOptionalOne_HasNone()
    {
        var service = Declared("Service",
            Optional("Name", AnnotationArgumentKind.Text), Optional("Lifetimes", AnnotationArgumentKind.Text) with { Repeats = true });

        var bound = service.Bind(Annotation("Service"));

        Assert.IsTrue(bound.IsValid);
        Assert.IsNull(bound.ArgumentOf("Name"));
        Assert.IsEmpty(bound.ArgumentsOf("Lifetimes"));
    }

    [TestMethod]
    public void AParameterIsReadByItsOwnName_AndARepeatedOne_AsAList()
    {
        var bound = MemberAttribute.Bind(Annotation("MemberAttribute", Name("VB_UserMemId"), Lit(new VBIntegerValue(0))));

        Assert.ThrowsExactly<ArgumentException>(() => bound.ArgumentOf("attribute"), "case matters");
        Assert.ThrowsExactly<ArgumentException>(() => bound.ArgumentsOf("Value"));
        Assert.ThrowsExactly<ArgumentException>(() => bound.ArgumentOf("Values"), "a repeated parameter is a list");
        Assert.HasCount(1, bound.ArgumentsOf("Attribute"));
    }

    [TestMethod]
    public void AnAccessorOfAnotherKind_Throws_ForAnArgumentOfItsKind()
    {
        var argument = Authorize.Bind(Annotation("Authorize", Str("Admins"))).Arguments.Single();

        Assert.IsTrue(argument.MatchesKind);
        Assert.ThrowsExactly<InvalidOperationException>(() => argument.Value);
        Assert.ThrowsExactly<InvalidOperationException>(() => argument.ErrorNumber);
    }

    // The pieces of a line as the parser places them, for what RD-VBAL 3.0.1.1.1 reads off them: each is made at the column it starts at, has its own
    // width, and an operator stands between its operands, a blank on each side unless it is glued to them.
    private static Func<int, ExpressionNode> Text(string value) => at => new LiteralExpressionNode(Id(), At(at, value.Length + 2), new VBStringValue(value));

    private static Func<int, ExpressionNode> Word(string name) => at => new SimpleNameExpressionNode(Id(), At(at, name.Length), name);

    private static Func<int, ExpressionNode> Int(short value)
        => at => new LiteralExpressionNode(Id(), At(at, value.ToString().Length), new VBIntegerValue(value));

    private static Func<int, ExpressionNode> Const(VBTypedValue value) => at => new LiteralExpressionNode(Id(), At(at, 4), value);

    private static Func<int, ExpressionNode> Dot(string owner, string member) => at => new MemberAccessExpressionNode(Id(),
        At(at, owner.Length + 1 + member.Length), new SimpleNameExpressionNode(Id(), At(at, owner.Length), owner),
        new SimpleNameExpressionNode(Id(), At(at + owner.Length + 1, member.Length), member));

    private static int EndOf(ExpressionNode node) => node.SourceLocation.Range.End.Character;

    private static Func<int, ExpressionNode> Op(Func<int, ExpressionNode> left, string token, Func<int, ExpressionNode> right, bool glued = false) => at =>
    {
        var blank = glued ? 0 : 1;
        var first = left(at);
        var written = EndOf(first) + blank;
        var second = right(written + token.Length + blank);
        return new VBBinaryOperatorExpressionNode(token, Id(), At(at, EndOf(second) - at), [first, second]) { OperatorLocation = At(written, token.Length) };
    };

    // a call: a blank before the parenthesis unless it is glued to the callee, and one after it where asked. The parser says on a name it calls how many
    // arguments it has.
    private static Func<int, ExpressionNode> Call(
        Func<int, ExpressionNode> callee, Func<int, ExpressionNode> argument, bool glued = false, int inside = 0, bool placed = true) => at =>
    {
        var called = callee(at);
        var open = EndOf(called) + (glued ? 0 : 1);
        var passed = argument(open + 1 + inside);
        var named = called is SimpleNameExpressionNode name ? name with { IndexArgumentCount = 1 } : called;
        return new IndexExpressionNode(Id(), At(at, EndOf(passed) + 1 - at), named, [passed]) { OpenParenthesisLocation = placed ? At(open, 1) : null };
    };

    private static Func<int, ExpressionNode> Then(Func<int, ExpressionNode> owner, string member, bool bang = false) => at =>
    {
        var of = owner(at);
        var accessed = new SimpleNameExpressionNode(Id(), At(EndOf(of) + 1, member.Length), member);
        var whole = At(at, EndOf(accessed) - at);
        return bang ? new DictionaryAccessExpressionNode(Id(), whole, of, accessed) : new MemberAccessExpressionNode(Id(), whole, of, accessed);
    };

    private static Func<int, ExpressionNode> Prefix(string token, Func<int, ExpressionNode> operand, int before, int after) => at =>
    {
        var inside = operand(at + before);
        return new VBUnaryOperatorExpressionNode(token, Id(), At(at, EndOf(inside) + after - at), [inside]);
    };

    private static Func<int, ExpressionNode> Parentheses(Func<int, ExpressionNode> inside)
        => Prefix(OperatorSymbolNames.UnaryArithmeticPrecedenceOp, inside, 1, 1);

    private static Func<int, ExpressionNode> NotOf(Func<int, ExpressionNode> operand) => Prefix(Tokens.LogicalNotOp, operand, 4, 0);

    // the arguments from column 10, a comma and a blank between them.
    private static AnnotationTriviaNode Line(string name, bool openEnd, params Func<int, ExpressionNode>[] arguments)
    {
        var written = new List<SyntaxNode>();
        var column = 10;
        foreach (var argument in arguments)
        {
            var node = argument(column);
            written.Add(node);
            column = EndOf(node) + 2;
        }

        return new(Id(), At(0, column), name, [.. written]) { HasOpenEnd = openEnd };
    }

    // The plan's security table, for what binding decides of it. '@AllowAnonymous takes no argument, and which annotations a line holds is the parser's:
    // here the first of two has no open end, as the parser says it.
    [TestMethod]
    [DataRow("\"Admins\" and nobody else", "Admins")]
    [DataRow("and nobody else", null, DisplayName = "no argument at all: 'and' begins none")]
    [DataRow("\"Admins\" & \"Editors\"", "Admins")]
    [DataRow("\"Admins\"", "Admins")]
    [DataRow("\"\"", "", DisplayName = "an empty policy written as such, as before")]
    [DataRow("game or so", "game")]
    [DataRow("Admins (temporary)", "Admins")]
    public void AnAuthorizeLine_IsValid_WithExactlyThePolicyItNames(string written, string? policy)
    {
        var line = written switch
        {
            "\"Admins\" and nobody else" => Line("Authorize", true, Op(Text("Admins"), Tokens.LogicalAndOp, Word("nobody"))),
            "and nobody else" => Line("Authorize", true),
            "\"Admins\" & \"Editors\"" => Line("Authorize", true, Op(Text("Admins"), Tokens.ConcatOp, Text("Editors"))),
            "\"Admins\"" => Line("Authorize", true, Text("Admins")),
            "\"\"" => Line("Authorize", true, Text("")),
            "Admins (temporary)" => Line("Authorize", true, Call(Word("Admins"), Word("temporary"))),
            _ => Line("Authorize", true, Op(Word("game"), Tokens.LogicalOrOp, Word("so"))),
        };

        var bound = Authorize.Bind(line);

        Assert.IsTrue(bound.IsValid);
        Assert.AreEqual(policy, bound.ArgumentOf("Policy")?.Text);
        Assert.AreEqual(line.Children.IsEmpty, bound.ArgumentOf("Policy") is null, "an annotation written with an argument never loses its policy");
    }

    [TestMethod]
    [DataRow("42 and more")]
    [DataRow("Company.Admins")]
    [DataRow("Admins-Team")]
    [DataRow("Not admins")]
    [DataRow("Not \"Admins\" and more")]
    [DataRow("(\"A\" & \"B\")")]
    [DataRow("\"Admins\" - was @AllowAnonymous")]
    [DataRow("orders - needs @Authorize")]
    [DataRow("a.b")]
    [DataRow("\"\" & \"Admins\"")]
    [DataRow("\"\" and nobody else")]
    public void AnAuthorizeLine_ThatNamesNoPolicy_StaysRefused(string written)
    {
        var line = written switch
        {
            "42 and more" => Line("Authorize", true, Op(Int(42), Tokens.LogicalAndOp, Word("more"))),
            "Company.Admins" => Line("Authorize", true, Dot("Company", "Admins")),
            "Admins-Team" => Line("Authorize", true, Op(Word("Admins"), Tokens.SubtractionOp, Word("Team"), glued: true)),
            "Not admins" => Line("Authorize", true, NotOf(Word("admins"))),
            "Not \"Admins\" and more" => Line("Authorize", true, Op(NotOf(Text("Admins")), Tokens.LogicalAndOp, Word("more"))),
            // the parentheses close the argument list, so the parser says the end is not open.
            "(\"A\" & \"B\")" => Line("Authorize", false, Op(Text("A"), Tokens.ConcatOp, Text("B"))),
            "\"Admins\" - was @AllowAnonymous" => Line("Authorize", false, Op(Text("Admins"), Tokens.SubtractionOp, Word("was"))),
            "orders - needs @Authorize" => Line("Authorize", false, Op(Word("orders"), Tokens.SubtractionOp, Word("needs"))),
            "a.b" => Line("Authorize", true, Dot("a", "b")),
            "\"\" & \"Admins\"" => Line("Authorize", true, Op(Text(""), Tokens.ConcatOp, Text("Admins"))),
            _ => Line("Authorize", true, Op(Text(""), Tokens.LogicalAndOp, Word("nobody"))),
        };

        var bound = Authorize.Bind(line);

        Assert.IsFalse(bound.IsValid);
        Assert.AreEqual(AnnotationArgumentMismatchKind.WrongKind, bound.Errors.Single().Kind);
        Assert.AreSame(line, bound.Annotation);
    }

    [TestMethod]
    [DataRow("\"Admins\" and x", "Admins")]
    [DataRow("Admins - x", "Admins")]
    [DataRow("(\"Admins\") and x", "Admins")]
    [DataRow("\"a\" and b or c", "a")]
    [DataRow("\"IClock\", \"Singleton\" or so", "IClock|Singleton")]
    [DataRow("RDC00101, RDC00102 and more", "RDC00101|RDC00102")]
    [DataRow("IClock or so, \"Singleton\"", "IClock")]
    public void WordsAfterAnArgument_AreTheComment_WhenTheArgumentAloneIsOfItsKind(string written, string expected)
    {
        var declared = Declared("Annotation", Optional("Values", written.StartsWith("RDC", StringComparison.Ordinal)
            ? AnnotationArgumentKind.DiagnosticCode : AnnotationArgumentKind.Text) with { Repeats = true });
        var line = written switch
        {
            "\"Admins\" and x" => Line("Annotation", true, Op(Text("Admins"), Tokens.LogicalAndOp, Word("x"))),
            "Admins - x" => Line("Annotation", true, Op(Word("Admins"), Tokens.SubtractionOp, Word("x"))),
            "(\"Admins\") and x" => Line("Annotation", true, Op(Parentheses(Text("Admins")), Tokens.LogicalAndOp, Word("x"))),
            "\"a\" and b or c" => Line("Annotation", true,
                Op(Op(Text("a"), Tokens.LogicalAndOp, Word("b")), Tokens.LogicalOrOp, Word("c"))),
            "\"IClock\", \"Singleton\" or so" => Line("Annotation", true, Text("IClock"), Op(Text("Singleton"), Tokens.LogicalOrOp, Word("so"))),
            "RDC00101, RDC00102 and more" => Line("Annotation", true, Word("RDC00101"), Op(Word("RDC00102"), Tokens.LogicalAndOp, Word("more"))),
            _ => Line("Annotation", true, Op(Word("IClock"), Tokens.LogicalOrOp, Word("so")), Text("Singleton")),
        };

        var bound = declared.Bind(line);

        Assert.IsTrue(bound.IsValid);
        Assert.IsEmpty(bound.Mismatches);
        Assert.AreEqual(expected, string.Join('|', bound.ArgumentsOf("Values").Select(argument => argument.Text)));
        Assert.AreEqual(line.SourceLocation.Range.Start, bound.Annotation.SourceLocation.Range.Start);
        // the range ends with the last argument kept: a closing parenthesis included.
        var last = bound.Arguments[^1].Node;
        var parenthesis = written.StartsWith('(') ? 1 : 0;
        Assert.AreEqual(last.SourceLocation.Range.End.Character + parenthesis, bound.Annotation.SourceLocation.Range.End.Character);
    }

    [TestMethod]
    [DataRow("orders (paged)")]
    [DataRow("orders ( paged)")]
    [DataRow("orders (paged) - see wiki")]
    [DataRow("orders (a).b")]
    [DataRow("orders (a)!b")]
    [DataRow("orders (a) (b)")]
    [DataRow("\"IClock\", orders (paged)")]
    public void ANoteInParenthesesAfterABlank_IsTheComments(string written)
    {
        var list = Declared("Annotation", Optional("Values", AnnotationArgumentKind.Text) with { Repeats = true });
        var line = written switch
        {
            "orders (paged)" => Line("Annotation", true, Call(Word("orders"), Word("paged"))),
            "orders ( paged)" => Line("Annotation", true, Call(Word("orders"), Word("paged"), inside: 1)),
            "orders (paged) - see wiki" => Line("Annotation", true, Op(Call(Word("orders"), Word("paged")), Tokens.SubtractionOp, Word("see"))),
            "orders (a).b" => Line("Annotation", true, Then(Call(Word("orders"), Word("a")), "b")),
            "orders (a)!b" => Line("Annotation", true, Then(Call(Word("orders"), Word("a")), "b", bang: true)),
            "orders (a) (b)" => Line("Annotation", true, Call(Call(Word("orders"), Word("a")), Word("b"))),
            _ => Line("Annotation", true, Text("IClock"), Call(Word("orders"), Word("paged"))),
        };

        var bound = list.Bind(line);

        Assert.IsTrue(bound.IsValid);
        var last = bound.ArgumentsOf("Values")[^1];
        Assert.AreEqual("orders", last.Text);
        Assert.IsNull(((SimpleNameExpressionNode)last.Node).IndexArgumentCount);
        Assert.AreEqual(last.Node.SourceLocation.Range.End, bound.Annotation.SourceLocation.Range.End);
        Assert.AreEqual("(", bound.CutAt);
    }

    [TestMethod]
    [DataRow("Admins(x)")]
    [DataRow("Admins( x)")]
    [DataRow("a parenthesis that says no place")]
    [DataRow("a.b (x)")]
    [DataRow("a!b (x)")]
    [DataRow("Admins(x) and y")]
    public void ACallThatWordsCantEnd_IsReadAsWritten(string written)
    {
        var line = written switch
        {
            "Admins(x)" => Line("Authorize", true, Call(Word("Admins"), Word("x"), glued: true)),
            "Admins( x)" => Line("Authorize", true, Call(Word("Admins"), Word("x"), glued: true, inside: 1)),
            "a parenthesis that says no place" => Line("Authorize", true, Call(Word("Admins"), Word("x"), placed: false)),
            "a.b (x)" => Line("Authorize", true, Call(Dot("a", "b"), Word("x"))),
            "a!b (x)" => Line("Authorize", true, Call(Then(Word("a"), "b", bang: true), Word("x"))),
            _ => Line("Authorize", true, Op(Call(Word("Admins"), Word("x"), glued: true), Tokens.LogicalAndOp, Word("y"))),
        };

        var bound = Authorize.Bind(line);

        Assert.AreEqual(AnnotationArgumentMismatchKind.WrongKind, bound.Errors.Single().Kind);
        Assert.AreSame(line, bound.Annotation);
        Assert.IsNull(bound.CutAt);
    }

    [TestMethod]
    [DataRow("game", null)]
    [DataRow("game, not open", null)]
    [DataRow("game & player", "&")]
    [DataRow("game and player", "And")]
    [DataRow("game - player", "-")]
    [DataRow("game (player)", "(")]
    [DataRow("game & player or so", "&")]
    public void AShortenedAnnotation_SaysWhatItWasCutAt(string written, string? cutAt)
    {
        var line = written switch
        {
            "game" => Line("Authorize", true, Word("game")),
            "game, not open" => Line("Authorize", false, Op(Word("game"), Tokens.ConcatOp, Word("player"))),
            "game & player" => Line("Authorize", true, Op(Word("game"), Tokens.ConcatOp, Word("player"))),
            "game and player" => Line("Authorize", true, Op(Word("game"), Tokens.LogicalAndOp, Word("player"))),
            "game - player" => Line("Authorize", true, Op(Word("game"), Tokens.SubtractionOp, Word("player"))),
            "game (player)" => Line("Authorize", true, Call(Word("game"), Word("player"))),
            _ => Line("Authorize", true,
                Op(Op(Word("game"), Tokens.ConcatOp, Word("player")), Tokens.LogicalOrOp, Word("so"))),
        };

        Assert.AreEqual(cutAt, Authorize.Bind(line).CutAt);
    }

    [TestMethod]
    [DataRow("no open end")]
    [DataRow("an operator glued to the operand")]
    [DataRow("an operator that says no place")]
    [DataRow("a first operand of another kind")]
    [DataRow("a required argument would go missing")]
    [DataRow("a required argument is missing before it")]
    [DataRow("parentheses after the first argument")]
    public void AnArgumentThatWordsCantEnd_IsReadAsWritten(string why)
    {
        var two = Declared("Annotation", Required("Attribute", AnnotationArgumentKind.Identifier), Required("Value", AnnotationArgumentKind.Text));
        var list = Declared("Annotation", Optional("Values", AnnotationArgumentKind.Text) with { Repeats = true });
        var (declared, line) = why switch
        {
            "no open end" => (list, Line("Annotation", false, Op(Text("x"), Tokens.LogicalAndOp, Word("y")))),
            "an operator glued to the operand" => (list, Line("Annotation", true, Op(Text("x"), Tokens.SubtractionOp, Word("y"), glued: true))),
            "an operator that says no place" => (list, Line("Annotation", true,
                column => (VBBinaryOperatorExpressionNode)Op(Text("x"), Tokens.LogicalAndOp, Word("y"))(column) with { OperatorLocation = null })),
            "a first operand of another kind" => (list, Line("Annotation", true, Op(Int(1), Tokens.LogicalAndOp, Word("y")))),
            "a required argument would go missing" => (two, Line("Annotation", true, Op(Word("x"), Tokens.LogicalOrOp, Word("so")), Int(1))),
            "a required argument is missing before it" => (two,
                Line("Annotation", true, column => new MissingArgumentNode(Id(), At(column, 0)), Op(Text("x"), Tokens.LogicalAndOp, Word("y")))),
            _ => (list, Line("Annotation", true, Text("x"), Op(Parentheses(Text("y")), Tokens.LogicalAndOp, Word("z")))),
        };

        var bound = declared.Bind(line);

        Assert.IsFalse(bound.IsValid);
        Assert.AreSame(line, bound.Annotation);
        Assert.HasCount(line.Children.Length, bound.Arguments);
    }

    [TestMethod]
    [DataRow(AnnotationArgumentKind.ErrorNumber, "13 and \"x\"")]
    [DataRow(AnnotationArgumentKind.Expression, "1 and Company.Admins")]
    [DataRow(AnnotationArgumentKind.Expression, "\"a\" and x.y")]
    public void AnArgumentReadWhole_IsNeverShortened(AnnotationArgumentKind takes, string written)
    {
        var line = written switch
        {
            "13 and \"x\"" => Line("Annotation", true, Op(Int(13), Tokens.LogicalAndOp, Text("x"))),
            "1 and Company.Admins" => Line("Annotation", true, Op(Int(1), Tokens.LogicalAndOp, Dot("Company", "Admins"))),
            _ => Line("Annotation", true, Op(Text("a"), Tokens.LogicalAndOp, Dot("x", "y"))),
        };

        var bound = Declared("Annotation", Required("Value", takes)).Bind(line);

        Assert.AreEqual(AnnotationArgumentMismatchKind.WrongKind, bound.Errors.Single().Kind);
        Assert.AreSame(line.Children[0], bound.Arguments.Single().Node);
    }

    [TestMethod]
    [DataRow(AnnotationArgumentKind.ErrorNumber, "vbObjectError + 513")]
    [DataRow(AnnotationArgumentKind.Expression, "2 * 3")]
    [DataRow(AnnotationArgumentKind.Expression, "1 and more")]
    public void AWholeExpression_IsOfItsKind_WithAnOpenEnd(AnnotationArgumentKind takes, string written)
    {
        var line = written switch
        {
            "vbObjectError + 513" => Line("Annotation", true, Op(Word("vbObjectError"), Tokens.AdditionOp, Int(513))),
            "2 * 3" => Line("Annotation", true, Op(Int(2), Tokens.MultiplicationOp, Int(3))),
            _ => Line("Annotation", true, Op(Int(1), Tokens.LogicalAndOp, Word("more"))),
        };

        var bound = Declared("Annotation", Required("Value", takes)).Bind(line);

        Assert.IsTrue(bound.IsValid);
        Assert.AreSame(line.Children[0], bound.ArgumentOf("Value")!.Node);
        Assert.AreSame(line, bound.Annotation);
    }

    [TestMethod]
    [DataRow("1")]
    [DataRow("-4")]
    [DataRow("\"a\"")]
    [DataRow("True")]
    [DataRow("#2026-01-01#")]
    [DataRow("Nothing")]
    [DataRow("2 * 3")]
    [DataRow("\"a\" & \"b\"")]
    [DataRow("(1)")]
    [DataRow("MY_CONSTANT")]
    public void AnExpressionArgument_IsAnyConstantExpression_ReadByNoAccessor(string written)
    {
        Func<int, ExpressionNode> argument = written switch
        {
            "1" => Int(1),
            "-4" => Int(-4),
            "\"a\"" => Text("a"),
            "True" => Const(VBBooleanValue.True),
            "#2026-01-01#" => Const(new VBDateValue(46023d)),
            "Nothing" => Const(VBObjectValue.Nothing),
            "2 * 3" => Op(Int(2), Tokens.MultiplicationOp, Int(3)),
            "\"a\" & \"b\"" => Op(Text("a"), Tokens.ConcatOp, Text("b")),
            "(1)" => Parentheses(Int(1)),
            _ => Word("MY_CONSTANT"),
        };

        var bound = Declared("TestCase", Required("Value", AnnotationArgumentKind.Expression)).Bind(Line("TestCase", true, argument));

        Assert.IsTrue(bound.IsValid);
        var read = bound.ArgumentOf("Value")!;
        Assert.ThrowsExactly<InvalidOperationException>(() => read.Text);
        Assert.ThrowsExactly<InvalidOperationException>(() => read.Value);
        Assert.ThrowsExactly<InvalidOperationException>(() => read.ErrorNumber);
    }

    [TestMethod]
    [DataRow("a member access")]
    [DataRow("a member access in a sum")]
    [DataRow("a literal the parser could not read")]
    public void AnExpressionArgument_ThatIsNoConstantExpression_IsOfTheWrongKind(string why)
    {
        var argument = why switch
        {
            "a member access" => Dot("Foo", "Bar"),
            "a member access in a sum" => Op(Int(1), Tokens.AdditionOp, Dot("Foo", "Bar")),
            _ => Const(VBUnknownValue.DefaultValue),
        };

        var bound = Declared("TestCase", Required("Value", AnnotationArgumentKind.Expression)).Bind(Line("TestCase", true, argument));

        Assert.AreEqual(AnnotationArgumentMismatchKind.WrongKind, bound.Errors.Single().Kind);
    }

    [TestMethod]
    public void TheCatalogue_BindsAnAnnotationByItsNameOrAlias_AndNothingItDoesNotDeclare()
    {
        var catalogue = new AnnotationCatalogue([new AnnotationSet { Declarations = [Authorize with { Aliases = ["Authorise"] }] }]);

        Assert.AreEqual("Admins", catalogue.Bind(Annotation("authorise", Str("Admins")))!.ArgumentOf("Policy")!.Text);
        Assert.IsNull(catalogue.Bind(Annotation("AllowAnonymous")));
    }

    [TestMethod]
    public void ADeclaration_BindsOnlyItsOwnAnnotations_AndOnlyWithItsParametersInOrder()
    {
        var unordered = Declared("Unordered", Optional("First", AnnotationArgumentKind.Text), Required("Second", AnnotationArgumentKind.Text));

        Assert.ThrowsExactly<ArgumentException>(() => Authorize.Bind(Annotation("Controller")));
        Assert.ThrowsExactly<ArgumentException>(() => unordered.Bind(Annotation("Unordered", Str("a"), Str("b"))));
    }
}
