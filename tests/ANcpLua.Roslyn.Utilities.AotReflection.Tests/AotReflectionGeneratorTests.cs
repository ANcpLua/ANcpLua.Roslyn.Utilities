using ANcpLua.Analyzers.AotReflection;
using ANcpLua.Roslyn.Utilities.Testing.GeneratorHelpers;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace ANcpLua.Analyzers.AotReflection.Tests;

public sealed class AotReflectionGeneratorTests
{
    private static (GeneratorDriverRunResult RunResult, Compilation OutputCompilation) RunAotReflection(string source)
    {
        var compilation = GeneratorTestHelper.CreateCompilation(source)
            .AddReferences(MetadataReference.CreateFromFile(typeof(AotReflectionAttribute).Assembly.Location));

        var generator = new AotReflectionGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out _);
        return (driver.GetRunResult(), outputCompilation);
    }

    [Fact]
    public void MutableStruct_CompilesCleanly_WithoutCs0445()
    {
        const string source = """
            using ANcpLua.Analyzers.AotReflection;

            namespace TestNs
            {
                [AotReflection]
                public partial struct Point
                {
                    public int X { get; set; }
                    public int Field;
                    public static int Shared { get; set; }
                }
            }
            """;

        var (runResult, outputCompilation) = RunAotReflection(source);

        runResult.Diagnostics.Should().BeEmpty();
        var errors = outputCompilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        errors.Should().BeEmpty();
    }

    [Fact]
    public void AbstractClass_CompilesCleanly_WithoutCs0144()
    {
        const string source = """
            using ANcpLua.Analyzers.AotReflection;

            namespace TestNs
            {
                [AotReflection(IncludePrivate = true)]
                public abstract partial class BaseEntity
                {
                    public BaseEntity() { }
                    protected BaseEntity(int id) { Id = id; }
                    public int Id { get; }
                }
            }
            """;

        var (runResult, outputCompilation) = RunAotReflection(source);

        runResult.Diagnostics.Should().BeEmpty();
        var errors = outputCompilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        errors.Should().BeEmpty();

        var generated = runResult.GeneratedTrees.Single().ToString();
        generated.Should().Contain("Factory = null");
    }

    [Fact]
    public void IncludeInherited_WithPrivateBaseAndDistinctBaseCtor_CompilesCleanly()
    {
        const string source = """
            using ANcpLua.Analyzers.AotReflection;

            namespace TestNs
            {
                public class BaseService
                {
                    private int _secretField;
                    public BaseService(string baseOnlyArg) { _secretField = baseOnlyArg.Length; }
                    public virtual string Label { get; set; } = "base";
                    public int ReadOnlySetter { get; private set; }
                    public virtual string Format() => Label + _secretField;
                    private void BasePrivateHelper() { }
                }

                [AotReflection(IncludeInherited = true, IncludePrivate = true)]
                public partial class DerivedService : BaseService
                {
                    public DerivedService() : base("x") { }
                    public override string Label { get; set; } = "derived";
                    public override string Format() => Label;
                }
            }
            """;

        var (runResult, outputCompilation) = RunAotReflection(source);

        runResult.Diagnostics.Should().BeEmpty();
        var errors = outputCompilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        errors.Should().BeEmpty();
    }

    [Fact]
    public void GenericOverloads_Constraints_And_QualifiedDefaults_CompileCleanly()
    {
        const string source = """
            using System;
            using ANcpLua.Analyzers.AotReflection;

            namespace TestNs
            {
                public enum Color { Red = 1, Blue = 2 }

                [AotReflection]
                public partial class Box
                {
                    public void Paint(Color color = Color.Blue, int count = 3) { }
                }

                [AotReflection]
                public partial class Box<T> where T : IDisposable
                {
                    public T? Value { get; set; }
                }
            }
            """;

        var (runResult, outputCompilation) = RunAotReflection(source);

        runResult.Diagnostics.Should().BeEmpty();
        runResult.GeneratedTrees.Should().HaveCount(2);
        var errors = outputCompilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        errors.Should().BeEmpty();
    }
}
