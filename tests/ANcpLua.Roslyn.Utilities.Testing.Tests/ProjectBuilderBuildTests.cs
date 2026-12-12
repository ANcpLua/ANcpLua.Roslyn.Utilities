using ANcpLua.Roslyn.Utilities.Testing.MSBuild;
using AwesomeAssertions;
using Meziantou.Framework;
using Xunit;

namespace ANcpLua.Roslyn.Utilities.Testing.Tests;

// Real builds through ProjectBuilder and PackageProjectBuilder. All but the first run on the installed SDK.
public sealed class ProjectBuilderBuildTests
{
    private static readonly string[] BuildArguments = ["-nodeReuse:false"];

    private const string UnusedVariable = """
                                          public class A
                                          {
                                              public void M()
                                              {
                                                  int visible;
                                              }
                                          }
                                          """;

    private const string PragmaSuppressedVariable = """
                                                    public class A
                                                    {
                                                        public void M()
                                                        {
                                                    #pragma warning disable CS0168
                                                            int hidden;
                                                    #pragma warning restore CS0168
                                                        }
                                                    }
                                                    """;

    private const string PerFrameworkVariable = """
                                                public class A
                                                {
                                                    public void M()
                                                    {
                                                #if NET11_0
                                                        int only_net11;
                                                #else
                                                        int only_net10;
                                                #endif
                                                    }
                                                }
                                                """;

    // The default SDK is downloaded and extracted by DotNetSdkHelpers. Up to 5.2.10 the tarball's symbolic links
    // were dropped on Linux and macOS, so csc exited with code 1 and no diagnostic, while every other test here used
    // the installed SDK and passed.
    [Fact]
    public async Task DefaultSdk_CompilesAndReportsCompilerWarnings()
    {
        await using var project = new ProjectBuilder();

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .AddSource("A.cs", UnusedVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed().ShouldHaveWarning("CS0168");
        var sdkFolder = Path.GetDirectoryName(await DotNetSdkHelpers.Get(NetSdkVersion.Net110))!;
        File.Exists(Path.Combine(sdkFolder, ".ancplua-sdk-complete")).Should().BeTrue();
    }

    [Fact]
    public async Task SingleFramework_WritesTheSarifFileUnderItsFramework()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .AddSource("A.cs", UnusedVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed().ShouldHaveWarning("CS0168");
        File.Exists(project.RootFolder / "BuildOutput.net11.0.sarif").Should().BeTrue();
    }

    [Fact]
    public async Task PragmaSuppressedWarning_IsListedButNotReported()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .AddSource("A.cs", PragmaSuppressedVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed().ShouldNotHaveWarning("CS0168");
        result.GetWarnings().Should().BeEmpty();
        result.GetAllDiagnostics().Should().ContainSingle(d => d.RuleId == "CS0168")
            .Which.IsSuppressed.Should().BeTrue();
    }

    // The compiler writes the SARIF file; NuGet's and MSBuild's own warnings reach the result through the binary log.
    [Fact]
    public async Task NuGetAndMSBuildWarnings_AreReported_AndCompilerWarningsAreNotDoubled()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .WithPackage("Newtonsoft.Json", "12.0.4")
            .WithDirectoryBuildProps("""
                                     <Project>
                                       <Target Name="EmitCustomWarning" BeforeTargets="Build">
                                         <Warning Code="XMSB001" Text="Warning from an MSBuild target" />
                                       </Target>
                                     </Project>
                                     """)
            .AddSource("A.cs", UnusedVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed().ShouldHaveWarning("NU1603").ShouldHaveWarning("XMSB001");
        result.GetWarnings().Count(w => w.RuleId == "CS0168").Should().Be(1);
    }

    // The compiler task's own errors never reach the SARIF file, which the compiler writes.
    [Fact]
    public async Task CompilerTaskError_IsReported()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .WithProperty("CscToolPath", Path.Combine(project.RootFolder, "no-such-directory"))
            .AddSource("A.cs", UnusedVariable)
            .BuildAsync(BuildArguments);

        result.ShouldFail().ShouldHaveError("MSB6004");
        result.HasError().Should().BeTrue();
    }

    [Fact]
    public async Task ErrorLogFromDirectoryBuildProps_DoesNotHideCompilerWarnings()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .WithDirectoryBuildProps("""
                                     <Project>
                                       <PropertyGroup>
                                         <ErrorLog>custom.sarif,version=2.1</ErrorLog>
                                       </PropertyGroup>
                                     </Project>
                                     """)
            .AddSource("A.cs", UnusedVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed().ShouldHaveWarning("CS0168");
        File.Exists(project.RootFolder / "BuildOutput.net11.0.sarif").Should().BeTrue();
    }

    [Fact]
    public async Task RecordedProperties_KeepSemicolonsAndLineBreaks()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .WithProperty("MyList", "a;b;c")
            .WithProperty("MyTricky", "first;Injected=surprise")
            .WithProperty("MyMultiLine", "x;\n  y%z,w*'q'")
            .WithProperty("MyEmpty", "")
            .RecordProperties("MyList", "MyTricky", "MyMultiLine", "MyEmpty", "DefineConstants")
            .AddSource("A.cs", "public class A { }")
            .BuildAsync(BuildArguments);

        result.ShouldSucceed();
        result.GetRecordedProperty("MyList").Should().Be("a;b;c");
        result.GetRecordedProperty("MyTricky").Should().Be("first;Injected=surprise");
        result.GetRecordedProperty("MyMultiLine").Should().Be("x;\n  y%z,w*'q'");
        result.GetRecordedProperty("MyEmpty").Should().BeEmpty();
        result.GetRecordedProperty("Injected").Should().BeNull();
        result.GetRecordedProperty("DefineConstants").Should().StartWith("TRACE;").And.Contain("NET11_0");
    }

    [Fact]
    public async Task CrossTargeting_RecordsEachFramework_AndMergesTheirSarifFiles()
    {
        await using var project = new ProjectBuilder();
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithProperty(Prop.TargetFrameworks, "net10.0;net11.0").WithOutputType(Val.Library)
            .RecordProperties("TargetFramework")
            .AddSource("A.cs", PerFrameworkVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed();
        result.RecordedProperties.Keys.Should().BeEquivalentTo("net10.0", "net11.0");
        result.GetRecordedProperty("TargetFramework", "net10.0").Should().Be("net10.0");
        result.GetWarnings().Select(w => w.Message?.Text ?? "").Should().Contain(m => m.Contains("only_net10"))
            .And.Contain(m => m.Contains("only_net11"));
    }

    [Fact]
    public async Task RecordProperties_RejectsANameThatIsNotAPropertyName()
    {
        await using var project = new ProjectBuilder();

        var record = () => project.RecordProperties("Bad\" Include=\"x");

        record.Should().Throw<ArgumentException>();
    }

    // PackageProjectBuilder used to run its own copy of the command code: a fixed msbuild.binlog that was missing
    // when the command failed early, one SARIF file that cross-targeting builds overwrote, no recorded properties.
    [Fact]
    public async Task PackageProjectBuilder_ReturnsAFailedCommand_InsteadOfThrowing()
    {
        await using var packages = TemporaryDirectory.Create();
        await using var project = new PackageProjectBuilder(null, packages.FullPath, "Dummy.Package", "1.0.0",
            PackageImportStyle.Default);
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);

        var result = await project.WithTargetFramework(Tfm.Net110).WithOutputType(Val.Library)
            .AddSource("A.cs", "public class A { }")
            .BuildAsync(["--no-such-option-xyz"]);

        result.ShouldFail().ShouldContainOutput("MSB1001");
    }

    [Fact]
    public async Task PackageProjectBuilder_RecordsProperties_AndMergesCrossTargetingSarif()
    {
        await using var packages = TemporaryDirectory.Create();
        await using var project = new PackageProjectBuilder(null, packages.FullPath, "Dummy.Package", "1.0.0",
            PackageImportStyle.Default);
        project.WithDotnetSdkVersion(NetSdkVersion.Ambient);
        project.RecordProperties("TargetFramework");

        var result = await project.WithProperty(Prop.TargetFrameworks, "net10.0;net11.0").WithOutputType(Val.Library)
            .AddSource("A.cs", PerFrameworkVariable)
            .BuildAsync(BuildArguments);

        result.ShouldSucceed();
        result.GetRecordedProperty("TargetFramework", "net11.0").Should().Be("net11.0");
        result.GetWarnings().Select(w => w.Message?.Text ?? "").Should().Contain(m => m.Contains("only_net10"))
            .And.Contain(m => m.Contains("only_net11"));
    }
}
