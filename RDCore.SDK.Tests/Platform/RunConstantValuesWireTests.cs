using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using RDCore.SDK.Extensibility;
using RDCore.SDK.Model.AST.Abstract;
using RDCore.SDK.Model.AST.Expressions;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Platform.Components;
using RDCore.SDK.Platform.Protocol;

namespace RDCore.Tests.Platform;

/// <summary>
/// The requests for the values of constant expressions, <c>rdcore/run/constantValues</c> and <c>rdcore/host/runSession/constantValues</c>, and their answer,
/// written and read as the platform's processes write and read them.
/// </summary>
[TestClass]
public sealed class RunConstantValuesWireTests
{
    private static T OverTheWire<T>(T message) => LspSerializer.Instance.DeserializeObject<T>(LspSerializer.Instance.SerializeObject(message!));

    private static PlatformJsonEnvelope ColorRed()
    {
        var at = new SourceLocation(new Uri("file:///ws/Tests.bas"), new SourceRange(1, 2, 1, 11));
        SyntaxNodeId Id(params int[] lineage) => new("file:///ws/Tests.bas", [.. lineage]);
        return PlatformJsonEnvelope.Of<IReadOnlyList<ExpressionNode>>(
            [new MemberAccessExpressionNode(Id(1), at, new SimpleNameExpressionNode(Id(1, 0), at, "Color"), new SimpleNameExpressionNode(Id(1, 1), at, "Red"))]);
    }

    [TestMethod]
    [DataRow("Long")]
    [DataRow(null)]
    public void AnExtensionsRequest_CrossesTheWire_WithItsTree(string? declaredType)
    {
        var request = new RunConstantValuesParams { SessionId = "1", ModuleName = "Tests", Expressions = ColorRed(), DeclaredType = declaredType };

        var read = OverTheWire(request);

        Assert.AreEqual(request, read);
        Assert.IsInstanceOfType<MemberAccessExpressionNode>(read.Expressions.Unwrap<IReadOnlyList<ExpressionNode>>().Single());
    }

    [TestMethod]
    public void TheHostsRequest_CrossesTheWire()
    {
        var request = new HostRunSessionConstantValuesParams { SessionId = "host-1", ModuleName = "Tests", Expressions = ColorRed(), DeclaredType = "Long" };

        Assert.AreEqual(request, OverTheWire(request));
    }

    // a value, Nothing, an error and an expression that is not constant stay four answers.
    [TestMethod]
    public void TheAnswer_CrossesTheWire_InOrder()
    {
        RunConstantValue[] values =
        [
            new() { Value = new RunValue("Integer", "6") },
            new() { Value = new RunValue("Object", null) },
            new() { ErrorNumber = 6 },
            new(),
        ];

        CollectionAssert.AreEqual(values, OverTheWire(new HostRunSessionConstantValuesResult { Values = values }).Values.ToArray());
    }
}
