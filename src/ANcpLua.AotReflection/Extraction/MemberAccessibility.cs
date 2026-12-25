namespace ANcpLua.Analyzers.AotReflection.Extraction;

internal static class MemberAccessibility
{
    public static bool IsAccessibleFrom(ISymbol member, INamedTypeSymbol targetType, bool includePrivate)
    {
        if (SymbolEqualityComparer.Default.Equals(member.ContainingType, targetType))
            return includePrivate || member.DeclaredAccessibility == Accessibility.Public;

        // Private members on base types are never accessible from a derived type (CS0122).
        if (member.DeclaredAccessibility == Accessibility.Private)
            return false;

        if (!includePrivate)
            return member.DeclaredAccessibility == Accessibility.Public;

        return member.DeclaredAccessibility switch
        {
            Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
            Accessibility.Internal or Accessibility.ProtectedAndInternal =>
                SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, targetType.ContainingAssembly),
            _ => false
        };
    }
}
