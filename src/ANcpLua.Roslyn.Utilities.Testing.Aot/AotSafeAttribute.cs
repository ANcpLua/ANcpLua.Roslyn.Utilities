using System;

namespace ANcpLua.Roslyn.Utilities.Testing.Aot;

/// <summary>
///     Marks code as verified AOT-compatible.
///     Apply it only to code with no RequiresDynamicCodeAttribute violations (ANcpLua.Analyzers checked that as
///     AL1403 until it counted as archived on 2026-12-12; Ward does not carry the rule).
///     Marked code must not use runtime code generation such as:
///     - Expression.Compile()
///     - System.Reflection.Emit.DynamicMethod
///     - Other Reflection.Emit APIs
///     Note: AotSafe is stricter than TrimSafe, as it prevents all runtime code generation,
///     not just trimming-related issues.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class AotSafeAttribute : Attribute
{
}