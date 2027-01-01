using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using RDCore.SDK.Extensibility.Diagnostics;
using RDCore.SDK.Model.Symbols;
using RDCore.SDK.Platform.Components;

namespace RDCore.Tests.Platform;

/// <summary>
/// <see cref="HostSemanticsParams"/>, <see cref="HostProjectAnalyzeParams"/> and <see cref="HostProjectReleaseParams"/> as the transport carries them: the
/// address of a module arrives with its project's root and its fragment, a request that names a module by its name alone arrives without one, and the root
/// of a project composed for analysis stays the absolute one it was. The modules of a <see cref="HostSemanticsChangesResult"/> keep their addresses, and an
/// empty list of them stays apart from none.
/// </summary>
[TestClass]
public sealed class HostSemanticsSerializationTests
{
    [TestMethod]
    public void AModuleUri_IsTheSameAddress_AcrossTheWire()
    {
        var root = Wire.FileUri(Path.Combine(Path.GetTempPath(), "rdcore-wire", "Service"));
        var module = SymbolUri.Module(root, "Shared");

        var read = Wire.RoundTrip(new HostSemanticsParams { ModuleUri = module, Phase = AnalysisPhase.Static });

        Assert.IsTrue(read.ModuleUri!.IsAbsoluteUri, read.ModuleUri.OriginalString);
        Assert.AreEqual(module.AbsoluteUri, read.ModuleUri.AbsoluteUri);
        Assert.AreEqual("#Shared", read.ModuleUri.Fragment);
        Assert.AreEqual(AnalysisPhase.Static, read.Phase);
    }

    // two modules of one project differ only by their fragment, which Uri.Equals ignores: AbsoluteUri tells them apart.
    [TestMethod]
    public void TwoModulesOfOneRoot_StayTwoAddresses_AcrossTheWire()
    {
        var root = Wire.FileUri(Path.Combine(Path.GetTempPath(), "rdcore-wire", "Service"));
        var shared = SymbolUri.Module(root, "Shared");
        var other = SymbolUri.Module(root, "Other");

        var readShared = Wire.RoundTrip(new HostSemanticsParams { ModuleUri = shared });
        var readOther = Wire.RoundTrip(new HostSemanticsParams { ModuleUri = other });

        Assert.AreNotEqual(readShared.ModuleUri!.AbsoluteUri, readOther.ModuleUri!.AbsoluteUri);
        Assert.AreEqual(shared.AbsoluteUri, readShared.ModuleUri.AbsoluteUri);
        Assert.AreEqual(other.AbsoluteUri, readOther.ModuleUri.AbsoluteUri);
    }

    [TestMethod]
    public void AnAnalysisProjectsRoot_IsTheSameAbsoluteUri_AcrossTheWire()
    {
        var root = Wire.FileUri(Path.Combine(Path.GetTempPath(), "rdcore-wire", "Client"));

        var analyze = Wire.RoundTrip(new HostProjectAnalyzeParams { WorkspaceRoot = root });
        var release = Wire.RoundTrip(new HostProjectReleaseParams { WorkspaceRoot = root });

        Assert.IsTrue(analyze.WorkspaceRoot.IsAbsoluteUri, analyze.WorkspaceRoot.OriginalString);
        Assert.AreEqual(root.AbsoluteUri, analyze.WorkspaceRoot.AbsoluteUri);
        Assert.AreEqual(root.AbsoluteUri, release.WorkspaceRoot.AbsoluteUri);
    }

    [TestMethod]
    public void WhatAnAnalysisProjectRequestDid_IsTheSame_AcrossTheWire()
    {
        var analyzed = Wire.RoundTrip(new HostProjectAnalyzeResult { Composed = true, ModuleCount = 3 });
        var released = Wire.RoundTrip(new HostProjectReleaseResult { Released = true });

        Assert.IsTrue(analyzed.Composed);
        Assert.AreEqual(3, analyzed.ModuleCount);
        Assert.IsTrue(released.Released);
    }

    [TestMethod]
    public void AModuleName_ArrivesWithoutAModuleUri()
    {
        var read = Wire.RoundTrip(new HostSemanticsParams { ModuleName = "Module1" });

        Assert.AreEqual("Module1", read.ModuleName);
        Assert.IsNull(read.ModuleUri);
    }

    [TestMethod]
    public void TheVersionsOfAChangesQuestion_ArriveAsTheyWereSent()
    {
        Assert.AreEqual("a1:7", Wire.RoundTrip(new HostSemanticsChangesParams { Since = "a1:7" }).Since);
        Assert.AreEqual("a1:8", Wire.RoundTrip(new HostSemanticsChangesResult { Version = "a1:8" }).Version);
        Assert.IsNull(Wire.RoundTrip(new HostSemanticsChangesParams()).Since);
        Assert.IsNull(Wire.RoundTrip(new HostSemanticsChangesResult()).Version);
    }

    [TestMethod]
    public void TwoChangedModulesOfOneRoot_StayTwoAddresses_AcrossTheWire()
    {
        var root = Wire.FileUri(Path.Combine(Path.GetTempPath(), "rdcore-wire", "Service"));
        var shared = SymbolUri.Module(root, "Shared");
        var other = SymbolUri.Module(root, "Other");

        var read = Wire.RoundTrip(new HostSemanticsChangesResult { Modules = [shared, other] });

        CollectionAssert.AreEqual(
            new[] { shared.AbsoluteUri, other.AbsoluteUri },
            read.Modules!.Select(module => module.AbsoluteUri).ToArray());
    }

    // empty is "no module changed": read as null, every module would be asked again at each pull.
    [TestMethod]
    public void NoChangedModule_ArrivesAsAnEmptyList()
    {
        var read = Wire.RoundTrip(new HostSemanticsChangesResult { Modules = [] });

        Assert.IsNotNull(read.Modules);
        Assert.AreEqual(0, read.Modules.Count);
    }

    // null is "any module may have changed": an answer that says nothing of the modules must not read as none.
    [TestMethod]
    public void AChangesAnswerWithoutModules_DoesNotReadAsNoModuleChanged()
    {
        var read = LspSerializer.Instance.DeserializeObject<HostSemanticsChangesResult>("{}");

        Assert.IsNull(read.Modules);
    }
}
