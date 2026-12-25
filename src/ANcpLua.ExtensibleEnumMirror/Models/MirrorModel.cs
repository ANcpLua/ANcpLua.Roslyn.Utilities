namespace ANcpLua.Analyzers.ExtensibleEnumMirror.Models;

/// <summary>
///     Pure equatable description of one [ExtensibleEnumMirror] usage. Holds enough information to
///     emit the mirror enum + helper methods without re-touching the semantic model.
/// </summary>
internal readonly record struct MirrorModel(
    TypeDeclarationInfo MarkerDeclaration,
    string TargetFullyQualified,
    string TargetSimpleName,
    bool TargetHasEqualityOperator,
    EquatableArray<string> KnownMembers);
