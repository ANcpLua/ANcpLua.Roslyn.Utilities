using ANcpLua.Analyzers.AotReflection.Models;

namespace ANcpLua.Analyzers.AotReflection.Extraction;

internal static class PropertyExtractor
{
    public static DiagnosticFlow<EquatableArray<PropertyModel>> ExtractProperties(
        INamedTypeSymbol type,
        AotReflectionOptions options,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<DiagnosticInfo>();
        var properties = new List<PropertyModel>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var indexerMatch = Match.Property().Indexer();

        var members = options.IncludeInherited
            ? type.GetAllMembers()
            : type.GetMembers();

        foreach (var member in members)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (member is not IPropertySymbol property) continue;

            if (property.IsImplicitlyDeclared) continue;

            if (!MemberAccessibility.IsAccessibleFrom(property, type, options.IncludePrivate)) continue;

            if (indexerMatch.Matches(property))
            {
                diagnostics.Add(DiagnosticInfo.Create(
                    DiagnosticDescriptors.IndexerNotSupported,
                    property,
                    property.Name));
                continue;
            }

            // GetAllMembers walks derived-to-base; keep the most-derived declaration so generated switch
            // statements never emit duplicate case labels for overridden or shadowed properties.
            if (!seenNames.Add(property.Name)) continue;

            var hasGetter = property.GetMethod is { } getter &&
                            MemberAccessibility.IsAccessibleFrom(getter, type, options.IncludePrivate);
            var hasSetter = property.SetMethod is { } setter &&
                            MemberAccessibility.IsAccessibleFrom(setter, type, options.IncludePrivate);

            properties.Add(new PropertyModel(
                property.Name,
                property.Type.GetFullyQualifiedName(),
                type.GetFullyQualifiedName(),
                property.IsStatic,
                IsNullable(property.Type),
                hasGetter,
                hasSetter,
                property.SetMethod?.IsInitOnly == true,
                property.DeclaredAccessibility.ToAccessibilityString()));
        }

        var flow = DiagnosticFlow.Ok(properties.Count is 0 ? default : properties.ToArray().ToEquatableArray());
        foreach (var diagnostic in diagnostics) flow = flow.Warn(diagnostic);

        return flow;
    }

    private static bool IsNullable(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is INamedTypeSymbol { ConstructedFrom.SpecialType: SpecialType.System_Nullable_T }) return true;

        return typeSymbol.NullableAnnotation == NullableAnnotation.Annotated;
    }
}