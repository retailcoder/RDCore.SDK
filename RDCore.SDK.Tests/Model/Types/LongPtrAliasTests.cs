using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Values.Bindings;
using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Model.Values.Runtime;

namespace RDCore.Tests.Model.Types;

/// <summary>
/// The declared type <c>LongPtr</c> names: the <c>LongLong</c> type in a 64-bit environment and the <c>Long</c> type in a 32-bit one, under its own name
/// (MS-VBAL §2.2).
/// </summary>
[TestClass]
[TestCategory("MS-VBAL §2.2 Entities and Declared Types")]
public sealed class LongPtrAliasTests
{
    private static VBType AliasOf(bool is64Bit) => is64Bit ? VBLongLongType.LongPtr : VBLongType.LongPtr;

    private static VBType OrdinaryOf(bool is64Bit) => is64Bit ? VBLongLongType.TypeInfo : VBLongType.TypeInfo;

    // everything a comparison of two types goes through: Equals and == over the base type, the hash a set finds a type by, and a tuple of types.
    private static void AssertSameType(VBType left, VBType right)
    {
        Assert.IsTrue(left.Equals(right), "Equals");
        Assert.IsTrue(right.Equals(left), "Equals, the other way");
        Assert.IsTrue(left.Equals((object)right), "Equals of an object");
        Assert.IsTrue(left == right, "==");
        Assert.IsFalse(right != left, "!=");
        Assert.IsTrue(new HashSet<VBType> { left }.Contains(right), "a set");
        Assert.IsTrue(new HashSet<VBType> { right }.Contains(left), "a set, the other way");
        Assert.IsTrue(new HashSet<(VBType, VBType)> { (left, right) }.Contains((right, left)), "a tuple");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ALongPtr_IsEqualToTheTypeItStandsFor(bool is64Bit) => AssertSameType(AliasOf(is64Bit), OrdinaryOf(is64Bit));

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AnArrayOfLongPtr_IsEqualToAnArrayOfTheTypeItStandsFor(bool is64Bit)
    {
        AssertSameType(new VBResizableArrayType(AliasOf(is64Bit)), new VBResizableArrayType(OrdinaryOf(is64Bit)));
        AssertSameType(new VBFixedSizeArrayType(AliasOf(is64Bit)), new VBFixedSizeArrayType(OrdinaryOf(is64Bit)));
    }

    // the two typed operators, which a comparison of variables declared as the class itself binds to.
    [TestMethod]
    public void TheTypedOperators_FindTheAliasEqual()
    {
        Assert.IsTrue(VBLongLongType.LongPtr == VBLongLongType.TypeInfo);
        Assert.IsTrue(VBLongType.LongPtr == VBLongType.TypeInfo);
        Assert.IsFalse(VBLongLongType.TypeInfo == null);
        Assert.IsFalse(VBLongType.TypeInfo == null);
    }

    [TestMethod]
    public void ALongPtr_IsNotEqualToTheTypeItStandsForInTheOtherBitness()
    {
        Assert.AreNotEqual(AliasOf(is64Bit: true), OrdinaryOf(is64Bit: false));
        Assert.AreNotEqual(OrdinaryOf(is64Bit: true), AliasOf(is64Bit: false));
        Assert.AreNotEqual(AliasOf(is64Bit: true), AliasOf(is64Bit: false));
        Assert.AreNotEqual(OrdinaryOf(is64Bit: true), OrdinaryOf(is64Bit: false));
    }

    [TestMethod]
    [DataRow(true, "LongLong")]
    [DataRow(false, "Long")]
    public void TheAliasAlone_IsNamedLongPtr(bool is64Bit, string ordinary)
    {
        Assert.AreEqual("LongPtr", AliasOf(is64Bit).Name);
        Assert.AreEqual(ordinary, OrdinaryOf(is64Bit).Name);
    }

    // a value does not hold the name it was declared with: TypeName of a LongPtr variable is LongLong in 64-bit VBA.
    [TestMethod]
    public void AValueOfALongPtr_IsOfTheTypeItStandsFor()
    {
        var wide = VBLongLongType.LongPtr.CreateValue(new ValueBindingHandle(new VBRuntimeValue<long>(1234L)));
        Assert.AreEqual(new VBLongLongValue(1234L), wide);
        Assert.AreSame(VBLongLongType.TypeInfo, wide.TypeInfo);
        Assert.AreEqual(new VBLongLongValue(0L), VBLongLongType.LongPtr.DefaultValue);

        var narrow = VBLongType.LongPtr.CreateValue(new ValueBindingHandle(new VBRuntimeValue<int>(1234)));
        Assert.AreEqual(new VBLongValue(1234), narrow);
        Assert.AreSame(VBLongType.TypeInfo, narrow.TypeInfo);
        Assert.AreEqual(new VBLongValue(0), VBLongType.LongPtr.DefaultValue);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TheNameLongPtr_ResolvesToTheAliasOfTheEnvironment(bool is64Bit)
    {
        Assert.IsTrue(IntrinsicVBTypes.TryResolve("longptr", is64Bit, out var type));

        Assert.AreSame(AliasOf(is64Bit), type);
        Assert.AreSame(type, IntrinsicVBTypes.LongPtrOf(is64Bit));
        Assert.AreSame(OrdinaryOf(is64Bit), IntrinsicVBTypes.AliasedTypeOf(type));
    }

    // MS-VBAL §5.3.1.5: an element of a param array given a LongPtr variable is that variable, which holds what a Variant holds as a LongLong or a Long.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ALongPtrVariable_IsWrittenThroughAParamArrayElement(bool is64Bit)
    {
        var variable = new ValueBindingHandle(OrdinaryOf(is64Bit).DefaultValue.RuntimeValue);
        var element = new VariantReferenceBindingHandle(variable, AliasOf(is64Bit));

        element.SetValue(null!, Variant(is64Bit));

        Assert.AreEqual(is64Bit ? (object)42L : 42, variable.Value.BoxedValue);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ALongPtrVariable_IsNotWrittenAValueOfTheOtherWidth(bool is64Bit)
    {
        var element = new VariantReferenceBindingHandle(new ValueBindingHandle(OrdinaryOf(is64Bit).DefaultValue.RuntimeValue), AliasOf(is64Bit));

        Assert.ThrowsExactly<InvalidOperationException>(() => element.SetValue(null!, Variant(!is64Bit)));
    }

    private static VBRuntimeVariantValue Variant(bool isLongLong)
        => isLongLong ? new(VBVarType.VBLongLong, new VBLongLongValue(42L)) : new(VBVarType.VBLong, new VBLongValue(42));
}
