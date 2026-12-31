using RDCore.SDK.Model.Symbols.Abstract;
using System.Diagnostics.CodeAnalysis;

namespace RDCore.SDK.Model.Symbols;

/// <summary>
/// The lexical-scope tree of a composed set of symbols: a <see cref="Global"/> scope at the root, a
/// scope per module, and a scope per procedure body. Built by <see cref="ScopeTreeBuilder"/>; the
/// static and run-time name resolvers walk it to bind an identifier
/// (<strong>RD-VBAL §2.3.1.2</strong>).
/// </summary>
public sealed class ScopeTree
{
    // keyed by Uri.AbsoluteUri — Uri equality ignores the fragment, but a symbol's scope path lives
    // entirely in the fragment (workspace#Module.Member).
    private readonly Dictionary<string, ScopeTreeEntry> _entryByUri;

    internal ScopeTree(LexicalScope global, Dictionary<string, ScopeTreeEntry> entryByUri, IReadOnlyList<LexicalScope> projects)
    {
        Global = global;
        _entryByUri = entryByUri;
        Projects = projects;
    }

    /// <summary>
    /// The root scope: every lookup that is not bound sooner ends here.
    /// </summary>
    public LexicalScope Global { get; }

    /// <summary>
    /// The project scopes, one for each workspace root the modules are under (<strong>MS-VBAL §5.6.10</strong>), in the order the set has the first module
    /// of each; empty when the set has no modules.
    /// </summary>
    /// <remarks>
    /// A name resolver reads the scope of the project a lookup is from, and decides which of the others it sees: a project the lookup's project references.
    /// </remarks>
    public IReadOnlyList<LexicalScope> Projects { get; }

    /// <summary>
    /// The scope a name lookup should start from when it originates at <paramref name="uri"/>: the
    /// scope <paramref name="uri"/> <em>defines</em> if it is a module or a procedure, otherwise the
    /// scope that <em>declares</em> the symbol at <paramref name="uri"/>. Falls back to
    /// <see cref="Global"/> for a uri the tree does not know.
    /// </summary>
    public LexicalScope ScopeFor(Uri uri)
        => _entryByUri.TryGetValue(uri.AbsoluteUri, out var entry) ? entry.Scope : Global;

    /// <summary>
    /// Looks up the scope <paramref name="uri"/> defines, or the scope it is declared in.
    /// </summary>
    /// <returns><c>false</c> when the tree does not know <paramref name="uri"/>.</returns>
    public bool TryGetScope(Uri uri, [NotNullWhen(true)] out LexicalScope? scope)
    {
        var isKnown = _entryByUri.TryGetValue(uri.AbsoluteUri, out var entry);
        scope = entry.Scope;
        return isKnown;
    }

    /// <summary>
    /// Looks up the symbol a scope of the tree declares by its identity, whatever its name: no name is read from the address, and no scope is searched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Declarations of one name that have an address each, such as a <c>Property Get</c> and its <c>Property Let</c>, are each found by their own
    /// (<see cref="SymbolUri"/>). Where several declarations have the same address (two <c>Dim</c> of one name in a procedure, which is an error), the first one
    /// in the order of the set is found. <see cref="LexicalScope.DeclaredAs"/> gives them all.
    /// </para>
    /// <para>
    /// The tree is of the set it was built from: a symbol that is not in the set is not found. Neither is one the set has that no scope declares, such as a field
    /// of a user-defined type (<see cref="ScopeTreeBuilder"/>).
    /// </para>
    /// </remarks>
    /// <param name="id">The identity of the symbol (<see cref="Symbol.SemanticId"/>).</param>
    /// <returns>The symbol; <c>null</c> when no scope of the tree declares it.</returns>
    public Symbol? SymbolOf(SemanticId id)
        => id.Uri is { } uri && _entryByUri.TryGetValue(uri.AbsoluteUri, out var entry) ? entry.Symbol : null;
}

// what the tree knows of an address: the scope a lookup from it starts at, and the symbol a scope declares there; null for the global scope and a project's.
internal readonly record struct ScopeTreeEntry(LexicalScope Scope, Symbol? Symbol);
