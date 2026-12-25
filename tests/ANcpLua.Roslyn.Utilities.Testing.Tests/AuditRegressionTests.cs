using ANcpLua.Roslyn.Utilities.Analyzers;
using ANcpLua.Roslyn.Utilities.Async;
using ANcpLua.Roslyn.Utilities.Testing;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

        violations.Should().Contain(v => v.ForbiddenType == typeof(CSharpCompilation));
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
