using System.Globalization;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Runtime.Libraries;

namespace RDCore.SDK.Runtime;

/// <summary>
/// What a call reaches, as the rules of an execution policy name it (<see cref="Server.Configuration.SdkExecutionRuleOptions.Rules"/>): a library, or a
/// member of one. A <c>Declare</c>'s target is its native library and its entry point (<c>kernel32!VirtualAlloc</c>); an object's is its ProgID or its
/// library and class (<c>Excel.Application</c>).
/// </summary>
/// <remarks>
/// <para>
/// A target is canonical, so that a rule matches it with an ordinal lookup, which survives serialization: lower case, and a native library is its file name,
/// with no drive, no folder and no <c>.dll</c> (<c>Lib "kernel32"</c>, <c>Lib "kernel32.dll"</c> and <c>Lib "C:\Windows\System32\kernel32.dll"</c> are one
/// library). A library's name is read as Windows reads it, on every platform: up to a null character, a path with its <c>.</c> and <c>..</c> resolved, and
/// a file name without the dots and spaces it ends with, or a <c>::$DATA</c> after it. White space before the name is dropped. A dot that ends a name with
/// no extension stays: <c>mylib.</c> is another library than <c>mylib</c>. Names alone are compared: no file is looked up. An entry point is read up to a
/// null character, and an ordinal is its number (<c>#012</c> is <c>#12</c>).
/// Binding and messages use the entry point as written (<see cref="EntryPointOf"/>): <c>GetProcAddress</c> and <c>dlsym</c> are case-sensitive.
/// </para>
/// <para>
/// A ProgID's library is the part before its first <c>.</c>, and its member the rest: <c>Excel.Application.16</c> is the library <c>excel</c> and the member
/// <c>application.16</c>, which the rules of <c>Excel.Application.16</c>, <c>Excel.Application</c> and <c>Excel</c> all match.
/// </para>
/// </remarks>
/// <param name="Library">The library, canonical.</param>
/// <param name="Member">The member of the library, canonical; <see langword="null"/> for a target that names the library alone.</param>
public readonly record struct ExecutionTarget(string Library, string? Member)
{
    /// <summary>
    /// The entry point a <c>Declare</c> reaches, as written: its <c>Alias</c> where it has one (an ordinal alias is <c>#</c> and its number), its VBA name
    /// otherwise.
    /// The platform's binder looks it up as it is, with no <c>A</c> or <c>W</c> appended.
    /// </summary>
    /// <param name="member">The member called.</param>
    /// <returns>The entry point; <see langword="null"/> for a member that is not a <c>Declare</c>.</returns>
    public static string? EntryPointOf(VBTypeMemberSymbol member) => member switch
    {
        VBExternalFunctionMemberSymbol { Alias: { Length: > 0 } alias } => alias,
        VBExternalSubMemberSymbol { Alias: { Length: > 0 } alias } => alias,
        VBExternalFunctionMemberSymbol or VBExternalSubMemberSymbol => member.Name,
        _ => null,
    };

    // the native library a Declare names, as written (its Lib); null for a member that is not a Declare.
    internal static string? LibraryOf(VBTypeMemberSymbol member) => member switch
    {
        VBExternalFunctionMemberSymbol function => function.Lib,
        VBExternalSubMemberSymbol procedure => procedure.Lib,
        _ => null,
    };

    /// <summary>
    /// The target of a call of a <c>Declare</c>: its library and its entry point.
    /// </summary>
    /// <param name="member">The member called.</param>
    /// <returns>The target; <see langword="null"/> for a member that is not a <c>Declare</c>, or whose <c>Lib</c> names no file: it is
    /// empty, is a path that ends with a separator, or is one of which <c>.</c> and <c>..</c> leave nothing.</returns>
    public static ExecutionTarget? Of(VBTypeMemberSymbol member)
        => LibraryFileOf(LibraryOf(member)) is { } file && EntryPointOf(member) is { } entryPoint
            ? new ExecutionTarget(file, EntryPointKeyOf(entryPoint))
            : null;

    // the target of an object created or obtained by its ProgID: the part before the first '.', and the rest; null for an empty ProgID, or one that
    // starts with a '.'.
    internal static ExecutionTarget? OfProgId(string? progId)
    {
        var text = progId?.Trim();
        if (string.IsNullOrEmpty(text) || text[0] == '.')
        {
            return null;
        }

        var dot = text.IndexOf('.');
        return dot < 0 ? new ExecutionTarget(text.ToLowerInvariant(), null)
            : new ExecutionTarget(text[..dot].ToLowerInvariant(), dot == text.Length - 1 ? null : text[(dot + 1)..].ToLowerInvariant());
    }

    // the target of a class of a referenced library: the library and the class.
    internal static ExecutionTarget OfClass(string library, string name) => new(library.ToLowerInvariant(), name.ToLowerInvariant());

    /// <summary>
    /// The target of a call, which the rules of its category match, and the other name of the same thing where it has one.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>A call of a <c>Declare</c>: its library and entry point (<see cref="Of(VBTypeMemberSymbol)"/>).</item>
    /// <item><c>CreateObject</c> or <c>GetObject</c> with a class: its ProgID, and nothing else. Whether a library describes the ProgID depends on what the
    /// program runs with, so it is never looked up: a rule that is to reach such an object names its ProgID.</item>
    /// <item>A <c>New</c> of a library's class, or a call of a member of one: the library and the class, and, in <paramref name="also"/>, the class's
    /// ProgID where it has one (<see cref="SymbolProperties.ProgId"/>), which a library's reader gives its class and the class's members.</item>
    /// </list>
    /// A <c>GetObject</c> by a path alone, and any other call, has no target: the rule of its category decides it.
    /// </remarks>
    /// <param name="request">The call.</param>
    /// <param name="also">The other name of the call's target, or <see langword="null"/>.</param>
    /// <returns>The target, or <see langword="null"/>.</returns>
    public static ExecutionTarget? Of(ExternalCallRequest request, out ExecutionTarget? also)
    {
        ArgumentNullException.ThrowIfNull(request);
        also = null;
        if (request.IsLibraryImport)
        {
            return Of(request.Member);
        }

        if (request.Obtains is { } obtained)
        {
            return OfProgId(obtained.ProgId);
        }

        if (request.Creates is { } created)
        {
            also = OfProgId(created.GetProperty(SymbolProperties.ProgId));
            return created.GetProperty(SymbolProperties.Library) is { Length: > 0 } library ? OfClass(library, created.Name) : null;
        }

        if (LibrarySymbolReader.TryParseExternalTarget(request.Member.GetProperty(SymbolProperties.ExternalTarget), out var member))
        {
            also = OfProgId(request.Member.GetProperty(SymbolProperties.ProgId));
            return OfClass(member.Library, member.Owner);
        }

        return null;
    }

    // the target a key of the rules of a category names, canonical: Library, or Library!Member for LibraryImports and Library.Member for Automation;
    // null for a key that names no library or an empty member, or a category whose calls name no target.
    internal static ExecutionTarget? OfKey(ExecutionCategory category, string? key)
    {
        var text = key?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        switch (category)
        {
            case ExecutionCategory.LibraryImports:
                var bang = text.IndexOf('!');
                var library = LibraryFileOf(bang < 0 ? text : text[..bang]);
                return library is null || bang == text.Length - 1 ? null
                    : new ExecutionTarget(library, bang < 0 ? null : EntryPointKeyOf(text[(bang + 1)..]));

            case ExecutionCategory.Automation:
                return text.EndsWith('.') ? null : OfProgId(text);

            default:
                return null;
        }
    }

    // whether the calls of a category name a target, so that its rules can have rules for libraries and members.
    internal static bool HasTargets(ExecutionCategory category) => category is ExecutionCategory.LibraryImports or ExecutionCategory.Automation;

    // the target as a key of the rules of a category writes it, canonical: what a refusal names.
    internal string KeyIn(ExecutionCategory category)
        => Member is null ? Library : $"{Library}{(category is ExecutionCategory.LibraryImports ? '!' : '.')}{Member}";

    // a native library's file name, canonical: no folder (either separator, whatever the platform) or drive, no .dll, lower case; of the name the loader
    // reads, which ends at a null character. Windows drops the dots and spaces a file name ends with, and ::$DATA is the file itself; any other stream is
    // not. A dot after a name with no extension says that it has none, so it stays: LoadLibrary("mylib.") does not load mylib.dll. White space before the
    // name is dropped too.
    private static string? LibraryFileOf(string? library)
    {
        var text = UpToNull(library ?? string.Empty).TrimStart().TrimEnd(' ');
        if (text.Length > 2 && text[1] == ':' && char.IsAsciiLetter(text[0]))
        {
            text = text[2..];
        }

        var file = FilePartOf(text);
        var name = file.TrimEnd('.', ' ');
        if (name.EndsWith("::$DATA", StringComparison.OrdinalIgnoreCase))
        {
            file = name[..^7];
            name = file.TrimEnd('.', ' ');
        }

        file = name.Contains('.') || !file.AsSpan(name.Length).Contains('.') ? name : name + ".";
        if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            file = file[..^4];
        }

        return file.Length == 0 ? null : file.ToLowerInvariant();
    }

    // the part of a path that is its file: the last one left when each "." is dropped, and each ".." with the part before it. Empty for a path that ends
    // with a separator, or of which nothing is left.
    private static string FilePartOf(string path)
    {
        var parts = path.Split('/', '\\');
        if (parts[^1].Length == 0)
        {
            return string.Empty;
        }

        var dropped = 0;
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            switch (parts[i])
            {
                case "" or ".":
                    break;

                case "..":
                    dropped++;
                    break;

                default:
                    if (dropped == 0)
                    {
                        return parts[i];
                    }

                    dropped--;
                    break;
            }
        }

        return string.Empty;
    }

    // an entry point, canonical: lower case, of the name it is looked up by, which ends at a null character; an ordinal is its number, however it is written.
    private static string EntryPointKeyOf(string entryPoint)
    {
        var name = UpToNull(entryPoint);
        return name.StartsWith('#') && int.TryParse(name.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ordinal)
            ? string.Create(CultureInfo.InvariantCulture, $"#{ordinal}")
            : name.ToLowerInvariant();
    }

    // a text as a native function reads it.
    private static string UpToNull(string text) => text.IndexOf('\0') is >= 0 and var end ? text[..end] : text;
}
