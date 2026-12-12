using System;

namespace ANcpLua.Roslyn.Utilities.Testing.Aot;

/// <summary>
///     Marks code as verified trim-compatible.
/// </summary>
/// <remarks>
///     Code marked with this attribute contains no RequiresUnreferencedCode violations (ANcpLua.Analyzers checked it as
///     AL1402; that package counts as archived since 2026-12-12, and Ward does not carry the rule). Code must not use unconstrained reflection patterns that are incompatible with trimming.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class TrimSafeAttribute : Attribute
{
}