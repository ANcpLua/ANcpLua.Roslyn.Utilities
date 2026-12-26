using System.Collections;
using System.Collections.Immutable;
using ANcpLua.Roslyn.Utilities.Analyzers;
using ANcpLua.Roslyn.Utilities.Async;
using ANcpLua.Roslyn.Utilities.Testing;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace ANcpLua.Roslyn.Utilities.Testing.Tests;

public sealed class AuditRegressionTests
{
    [Fact]
    public void EquatableArray_Contains_WithNullElement_DoesNotThrow()
    {
        var array = new string[] { null!, "alpha", "beta" }.ToEquatableArray();

        array.Contains("beta").Should().BeTrue();
        array.Contains("missing").Should().BeFalse();
        array.Contains(null!).Should().BeTrue();
    }

    [Fact]
    public async Task SelectParallel_UnlinkedOperationCanceledException_PropagatesInsteadOfTruncating()
    {
        var items = ToAsync([1, 2, 3]);

        var act = async () =>
        {
            await foreach (var _ in items.SelectParallel(
                               2,
                               static (item, _) =>
                               {
                                   if (item == 2)
                                       throw new OperationCanceledException("internal timeout");
                                   return new ValueTask<int>(item);
                               },
                               TestContext.Current.CancellationToken))
            {
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>()
            .WithMessage("internal timeout");
    }

    [Fact]
    public async Task SelectParallelOrdered_UnlinkedOperationCanceledException_PropagatesInsteadOfTruncating()
    {
        var items = ToAsync([1, 2, 3]);

        var act = async () =>
        {
            await foreach (var _ in items.SelectParallelOrdered(
                               2,
                               static (item, _) =>
                               {
                                   if (item == 2)
                                       throw new OperationCanceledException("internal ordered timeout");
                                   return new ValueTask<int>(item);
                               },
                               TestContext.Current.CancellationToken))
            {
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>()
            .WithMessage("internal ordered timeout");
    }

    [Fact]
    public void ValueStringBuilder_DoubleDisposeAndGrow_AreSafe()
    {
        Span<char> initial = stackalloc char[4];
        var sb = new ValueStringBuilder(initial);
        sb.Append("hello");
        sb.Append(" world ");
        sb.ToTrimString().Should().Be("hello world");
        sb.ToString().Should().Be("hello world ");

        sb.Dispose();
        sb.Dispose(); // idempotent: must not double-return pooled buffer
        sb.ToString().Should().BeEmpty();
    }

    [Fact]
    public void IsAsyncReturnType_And_IsTaskType_RejectNonTaskAndNestedFakeTypes()
    {
        const string code = """
            using System.Threading.Tasks;

            namespace System.Threading.Tasks
            {
                public static class Holder
                {
                    public sealed class Task { }
                }
            }

            public static class Probe
            {
                public static Task RealTask() => Task.CompletedTask;
                public static Task<int> RealGenericTask() => Task.FromResult(1);
                public static ValueTask RealValueTask() => default;
                public static ValueTask<int> RealGenericValueTask() => default;
                public static TaskScheduler NotATask1() => TaskScheduler.Default;
                public static TaskStatus NotATask2() => TaskStatus.RanToCompletion;
                public static System.Threading.Tasks.Holder.Task NestedFakeTask() => new();
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create(
            "Probe",
            [tree],
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Task).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Runtime.GCSettings).Assembly.Location)
            ]);

        var probe = compilation.GetTypeByMetadataName("Probe")!;
        bool Check(string name) => IncrementalPipelineHelpers.IsAsyncReturnType(
            probe.GetMembers(name).OfType<IMethodSymbol>().Single());

        Check("RealTask").Should().BeTrue();
        Check("RealGenericTask").Should().BeTrue();
        Check("RealValueTask").Should().BeTrue();
        Check("RealGenericValueTask").Should().BeTrue();
        Check("NotATask1").Should().BeFalse();
        Check("NotATask2").Should().BeFalse();
        Check("NestedFakeTask").Should().BeFalse();
    }

    [Fact]
    public void ForbiddenTypeAnalyzer_FindsForbiddenFieldOnBaseClass()
    {
        var tree = CSharpSyntaxTree.ParseText("class C {}", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Probe", [tree]);
        var driver = CSharpGeneratorDriver.Create(
            [new InheritedForbiddenModelGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));
        driver = (CSharpGeneratorDriver)driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

        var violations = ForbiddenTypeAnalyzer.AnalyzeGeneratorRun(driver.GetRunResult());

        violations.Should().Contain(v =>
            v.StepName == "DerivedModelStep" &&
            v.ForbiddenType == typeof(CSharpCompilation));
    }

    [Fact]
    public void ForbiddenTypeAnalyzer_DoesNotThrowOnForAttributeWithMetadataNameContext()
    {
        const string code = """
            using System;

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class MarkerAttribute(string route) : Attribute
            {
                public string Route { get; } = route;
            }

            public static class Endpoints
            {
                [Marker("/cached")]
                public static string Get() => "ok";
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create(
            "Probe",
            [tree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var driver = CSharpGeneratorDriver.Create(
            [new ForAttributeRawContextGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));
        driver = (CSharpGeneratorDriver)driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

        var act = () => ForbiddenTypeAnalyzer.AnalyzeGeneratorRun(driver.GetRunResult());

        act.Should().NotThrow();
    }

    [Fact]
    public void ForbiddenTypeAnalyzer_HandlesDefaultValueTypeCollectionsAndInspectsThrowingEnumeratorFields()
    {
        var tree = CSharpSyntaxTree.ParseText("class C {}", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Probe", [tree]);
        var driver = CSharpGeneratorDriver.Create(
            [new DefaultValueCollectionGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));
        driver = (CSharpGeneratorDriver)driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

        var violations = ForbiddenTypeAnalyzer.AnalyzeGeneratorRun(driver.GetRunResult());

        violations.Should().Contain(v =>
            v.StepName == "ThrowingCollectionStep" &&
            v.ForbiddenType == typeof(CSharpCompilation));
        violations.Should().NotContain(v => v.StepName == "SafeDefaultCollectionsStep");
    }

    [Fact]
    public void ForbiddenTypeAnalyzer_FallsBackToFieldInspectionWhenReferenceEnumerableThrowsNotImplementedOrNotSupported()
    {
        var tree = CSharpSyntaxTree.ParseText("class C {}", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Probe", [tree]);
        var driver = CSharpGeneratorDriver.Create(
            [new ThrowingReferenceCollectionGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));
        driver = (CSharpGeneratorDriver)driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

        var violations = ForbiddenTypeAnalyzer.AnalyzeGeneratorRun(driver.GetRunResult());

        violations.Should().Contain(v =>
            v.StepName == "NotImplementedCollectionStep" &&
            v.ForbiddenType == typeof(CSharpCompilation));
        violations.Should().Contain(v =>
            v.StepName == "NotSupportedCollectionStep" &&
            v.ForbiddenType == typeof(CSharpCompilation));
        violations.Should().NotContain(v => v.StepName == "SafeNotImplementedCollectionStep");
    }

    private sealed class ForAttributeRawContextGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var attributed = context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    "MarkerAttribute",
                    static (node, _) => node is MethodDeclarationSyntax,
                    static (ctx, _) => ctx)
                .Select(static (ctx, _) => ctx.TargetSymbol.Name)
                .WithTrackingName("EndpointName");
            context.RegisterSourceOutput(attributed, static (_, _) => { });
        }
    }

    private sealed class DefaultValueCollectionGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var safe = context.CompilationProvider
                .Select(static (_, _) => new ModelWithDefaultCollections(
                    default,
                    default,
                    default,
                    new DefaultThrowingEnumerableStruct(["alpha"])))
                .WithTrackingName("SafeDefaultCollectionsStep");
            var throwing = context.CompilationProvider
                .Select(static (comp, _) => new ThrowingCollectionHolder(new ThrowingEnumerableStruct(comp)))
                .WithTrackingName("ThrowingCollectionStep");
            context.RegisterSourceOutput(safe, static (spc, m) =>
            {
                _ = spc;
                _ = (m.DefaultImmutable, m.DefaultSegment, m.DefaultCustom, m.PopulatedCustom);
            });
            context.RegisterSourceOutput(throwing, static (spc, h) =>
            {
                _ = spc;
                _ = h.Collection.Name;
            });
        }
    }

    private sealed class ModelWithDefaultCollections(
        ImmutableArray<string> defaultImmutable,
        ArraySegment<string> defaultSegment,
        DefaultThrowingEnumerableStruct defaultCustom,
        DefaultThrowingEnumerableStruct populatedCustom)
    {
        public ImmutableArray<string> DefaultImmutable { get; } = defaultImmutable;
        public ArraySegment<string> DefaultSegment { get; } = defaultSegment;
        public DefaultThrowingEnumerableStruct DefaultCustom { get; } = defaultCustom;
        public DefaultThrowingEnumerableStruct PopulatedCustom { get; } = populatedCustom;
    }

    private readonly struct DefaultThrowingEnumerableStruct(string[] items) : IEnumerable
    {
        private readonly string[]? _items = items;
        public bool IsDefault => _items is null;
        public IEnumerator GetEnumerator() => _items!.GetEnumerator();
    }

    private sealed record ThrowingCollectionHolder(ThrowingEnumerableStruct Collection);

    private readonly struct ThrowingEnumerableStruct(Compilation hidden) : IEnumerable
    {
        private readonly Compilation _hidden = hidden;
        public string Name => _hidden.AssemblyName ?? string.Empty;
        public IEnumerator GetEnumerator() => throw new InvalidOperationException("Cannot enumerate.");
    }

    private sealed class ThrowingReferenceCollectionGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var safe = context.CompilationProvider
                .Select(static (_, _) => new NotImplementedEnumerableClass<string>("safe"))
                .WithTrackingName("SafeNotImplementedCollectionStep");
            var notImplemented = context.CompilationProvider
                .Select(static (comp, _) => new NotImplementedEnumerableClass<Compilation>(comp))
                .WithTrackingName("NotImplementedCollectionStep");
            var notSupported = context.CompilationProvider
                .Select(static (comp, _) => new NotSupportedEnumerableClass<Compilation>(comp))
                .WithTrackingName("NotSupportedCollectionStep");
            context.RegisterSourceOutput(safe, static (spc, item) =>
            {
                _ = spc;
                _ = item.Value;
            });
            context.RegisterSourceOutput(notImplemented, static (spc, item) =>
            {
                _ = spc;
                _ = item.Value;
            });
            context.RegisterSourceOutput(notSupported, static (spc, item) =>
            {
                _ = spc;
                _ = item.Value;
            });
        }
    }

    private sealed class NotImplementedEnumerableClass<T>(T value) : IEnumerable
    {
        public T Value { get; } = value;

#pragma warning disable WD1003 // Fixture reproduces Roslyn SmallDictionary<K, V>.IEnumerable.GetEnumerator() throwing NotImplementedException.
        IEnumerator IEnumerable.GetEnumerator() => throw new NotImplementedException();
#pragma warning restore WD1003
    }

    private sealed class NotSupportedEnumerableClass<T>(T value) : IEnumerable
    {
        public T Value { get; } = value;
        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    private sealed class InheritedForbiddenModelGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var model = context.CompilationProvider
                .Select(static (comp, _) => new DerivedModel(comp))
                .WithTrackingName("DerivedModelStep");
            context.RegisterSourceOutput(model, static (_, _) => { });
        }
    }

    private abstract class BaseModel(Compilation compilation)
    {
        private readonly Compilation _hiddenCompilation = compilation;
        public string Name => _hiddenCompilation.AssemblyName ?? string.Empty;
    }

    private sealed class DerivedModel(Compilation compilation) : BaseModel(compilation);

    private static async IAsyncEnumerable<int> ToAsync(int[] values)
    {
        foreach (var value in values)
        {
            await Task.Yield();
            yield return value;
        }
    }
}
