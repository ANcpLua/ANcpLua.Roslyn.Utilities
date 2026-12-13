# ANcpLua.Roslyn.Utilities engineering contract

This is the repository's single policy + navigation file for AI agents and
contributors. Keep findings in issues,
PRs, and tests, not in this document. Downstream: other ANcpLua repositories reference its packages, so
a broken restore or a signature change here reaches them. `ANcpLua.Analyzers`, which bundled this repo's
assembly, counts as archived since 2026-12-12 (Ward replaced it and does not depend on this repo).

## Release versions

`VERSION` holds MAJOR.MINOR. CI adds the number of commits since `VERSION` last changed as the patch,
so each commit on `main` has one version: `echo "$(cat VERSION).$(git rev-list --count "$(git log -1
--format=%H -- VERSION)..HEAD")"`. Raise `VERSION` for a new minor or major; the same push ships it. A
local build is `VERSION.0-local`. Since 2026-12-10; before that an explicit `ReleaseVersion` had to be
bumped by hand for each release.

## Project index

1. [AOT reflection generator](src/ANcpLua.AotReflection/CLAUDE.md)
2. [AOT reflection attributes](src/ANcpLua.AotReflection.Attributes/CLAUDE.md)
3. [Extensible enum mirror generator](src/ANcpLua.ExtensibleEnumMirror/CLAUDE.md)
4. [Core Roslyn utilities](src/ANcpLua.Roslyn.Utilities/CLAUDE.md)
5. [Polyfills package](src/ANcpLua.Roslyn.Utilities.Polyfills/CLAUDE.md)
6. [Source-only package](src/ANcpLua.Roslyn.Utilities.Sources/CLAUDE.md)
7. [Testing utilities](src/ANcpLua.Roslyn.Utilities.Testing/CLAUDE.md)
8. [AOT testing utilities](src/ANcpLua.Roslyn.Utilities.Testing.Aot/CLAUDE.md)

## Nearby repos

- [ANcpLua.NET.Sdk](https://github.com/ANcpLua/ANcpLua.NET.Sdk): shared SDK/version truth for the ANcpLua repos.
- [Ward](https://github.com/ANcpLua/Ward): the analyzer package of the ANcpLua repositories since 2026-12-12; it does not reference this repo. [ANcpLua.Analyzers](https://github.com/ANcpLua/ANcpLua.Analyzers), the earlier consumer of the source-only utilities, counts as archived.
- [ANcpLua.Agents](https://github.com/ANcpLua/ANcpLua.Agents): agent workflow and test helpers, archived on 2026-12-10 (its packages stay on NuGet); do not describe this repo as the MAF runtime home.

## Purpose

Foundation Roslyn helpers, source generators, and `netstandard2.0` utilities shared
across the ANcpLua framework. Two families ship from `src/`:

- **`ANcpLua.Analyzers.*` generators** — AOT reflection (`AotReflection` +
  `AotReflection.Attributes` runtime metadata types) and the extensible-enum mirror.
  These are the product.
- **`ANcpLua.Roslyn.Utilities.*` helpers** — the core analyzer/generator utility
  library, its `.Polyfills`, the source-only `.Sources` package, and the `.Testing`
  / `.Testing.Aot` harnesses.

The authoritative package set is the packable projects under `src/`; do not hardcode
a package count or a version in prose — `VERSION` owns the version line and the `v*` tags mark what was
published. State the source of truth, not a snapshot.

## Framework conventions

Branch protection, auto-merge, CodeRabbit posture, release flow, dependency graph,
and the cross-repo bootstrap rules for the three ANcpLua framework repos live in one
place at
[ANcpLua/renovate-config](https://github.com/ANcpLua/renovate-config#ancplua-framework-conventions--renovate-config).
This file documents only what is specific to this repo.

## Hot-path invariants

These are correctness-critical and easy to regress. Each is guarded by a named test;
keep the test green rather than trusting the prose.

- `OperationExtensions.IsConstantZero` matches every built-in numeric zero (`0`,
  `0L`, `0u`, `0uL`, `0.0f`, `0.0`, `0m`). The `Value: 0` shortcut matches `int 0`
  only and was the AL1010 (then AL0014) regression — keep the full alternation, guarded by
  `OperationExtensionsConstantsTests`.
- Symbol identity beats `ToDisplayString()` on hot paths. `IsTaskType` / `IsSpanType`
  / `IsMemoryType` / `IsCancellationTokenType` compare namespace + name via
  `INamespaceSymbol.GetMetadataName()` through one shared walker in
  `SymbolExtensions.cs`; do not re-introduce per-file copies.
- `IsEnumerableType` / `GetElementType` consult `OriginalDefinition.SpecialType`
  because closed generics like `IEnumerable<int>` carry `SpecialType.None` — the
  marker lives on the open generic only.
- `TryExtensions.TryParse*` is pinned to `CultureInfo.InvariantCulture` with explicit
  `NumberStyles` / `DateTimeStyles`; do not regress to current-culture overloads.
- `ParallelAsyncExtensions` uses a linked CTS so a single selector exception cancels
  every sibling worker, and `DisposeAsync` returns only after the producer and workers
  have stopped; a consumer that disposes early never sees secondary worker errors.
  Guarded by `ParallelAsyncExtensionsTests`.
- `ExpiringCache<TKey,TValue>` is access-order LRU + single-flight via
  `Lazy<TValue?>`; the factory runs outside the `_lock` so cache reads never block on
  the factory. The in-flight `Lazy` re-checks the cache before it runs the factory and
  the owner releases it only after publishing, so while an entry is live a miss never
  starts a second factory run and concurrent callers return the one published instance.
  Guarded by `ExpiringCacheTests`.
- `ClassMetadata.InvokeMethod` / `CreateInstance` disambiguate same-name, same-arity
  overloads by matching each argument's runtime type against `ParameterMetadata.Type`:
  the parameter-type-exact overload wins, with the first name+arity match as the
  fallback when no exact match exists (e.g. all-null arguments). Guarded by
  `ClassMetadataDispatchTests`.
- No public extension method repeats the name and parameter types of a BCL or Roslyn
  one: consumers import this namespace next to `System.Linq` and
  `Microsoft.CodeAnalysis.Operations`, so a duplicate makes every call CS0121. Guarded
  by `PublicSurfaceTests`.
- `.Sources` and `.Polyfills` compile side by side (the `.Sources` polyfill copy
  steps aside), and an `Inject*=false` switch removes only that package's files. The
  removal runs in a target because MSBuild applies per-item conditions only there.
  Guarded by `PackageConsumptionTests`.

## Conventions

The analyzer and code-style rules come from the shared rule set (see "Warnings"). Repo-specific
points that are deliberate (not oversights — earlier review flagged them and they resolved to
these choices):

- Generator projects set `ImplicitUsings=disable` and pin analyzer/CodeAnalysis
  `PackageReference`s and the utilities `ProjectReference` with `PrivateAssets="all"`
  so nothing leaks transitively into consumers.
- Public-surface visibility is gated by the `ANCPLUA_ROSLYN_PUBLIC` compilation
  symbol; the source-only `.Sources` package collapses those guards to `internal` at
  pack time (inline MSBuild task in its csproj), so it is always internal to its
  consumer.

## Build and test

`global.json` pins the .NET 11 SDK and `Version.props` the Roslyn packages (C# 15).
The `.Sources` package keeps compiling against Microsoft.CodeAnalysis 4.14 (guarded by
`PackageConsumptionTests`), so its files name newer Roslyn enum members by value, not by name.

```bash
dotnet build -c Release
dotnet test  -c Release   # xUnit v3 + Microsoft Testing Platform
dotnet tool restore && dotnet tool run ref warnings --gate -c Release   # see "Warnings"
```

Tests live under `tests/` across per-generator suites and the `Testing.Tests`
utility suite; the projects are the source of truth for what is covered. A public-API
change updates the analyzer-managed shipped/unshipped baselines in the same commit.

## Warnings

What the compiler, the .NET analyzers and Rider report as a warning comes from the shared rule
set. The root `Directory.Build.props` names `ANcpLua.NET.Sdk` as an MSBuild SDK
(`<Sdk Name="ANcpLua.NET.Sdk" />`) and `global.json` pins its version under `msbuild-sdks`. Since
6.0 (2026-12-11) it brings the rule files, four analysis properties (`EnableNETAnalyzers`,
`EnforceCodeStyleInBuild`, `AnalysisLevel` `latest`, `AnalysisMode` `None`), build and restore
defaults, `LangVersion`, `Nullable`, `ImplicitUsings`, `GenerateDocumentationFile` and warnings as
errors in CI and Release builds, each only where a project leaves it empty. Since 6.1 (2026-12-12) it also
installs ANcpLua.Ward (WD rules for mistakes coding agents make; `dotnet ward explain <ID>`, or
`dnx -y ANcpLua.Ward.Cli explain <ID>` without the tool, prints a rule's fix); `<Ward>off</Ward>` turns it off.
Since 6.2 (2026-12-13) it adds its banned-API list again (RS0030, Microsoft.CodeAnalysis.BannedApiAnalyzers, which
the SDK ships), so tests take a culture from `CultureInfo.GetCultureInfo`, not `new CultureInfo(name)`.
Until 6.0 it came in as a `GlobalPackageReference` that brought the rule set only. The set's spec is `docs/specs/shared-rule-set.md` in
`ANcpLua/ANcpLua.NET.Sdk`. Before 2026-12-10 the rule files came from a sibling checkout of that
repository, which CI did not have, so a laptop and CI built under different rules.

- `dotnet tool run ref warnings --gate -c Release` is the third gate command above and the
  `warnings` job of `nuget-publish.yml`, which `publish` needs. It fails on each warning or error
  of the build and of Rider's inspections. `.config/dotnet-tools.json` pins both tools: `ref`
  (RefTrace) and `jb`, which `ref` runs for Rider's part. Without `--gate` the command lists each
  finding with its engine and a link to the rule, and `--files <file>...` limits the list to the
  files you changed.
- Fix a finding by a text edit where it is reported, then run again: the set holds only rules whose
  fix is such an edit, and the second run shows whether the fix brought a new finding.
- A rule that is wrong for this repository is switched once, in the root `.editorconfig` under
  `[*.cs]` with the reason in a comment above the key, so the decision stands in one place. On
  2026-12-10 there is no such deviation, and no project file has a `NoWarn`: the lists that 13
  project files and `Directory.Build.props` had until then named rules the set turns off, rules
  that reported nothing, and two real findings that were fixed instead (four unresolved `cref`s,
  and `IsTrimmable` on a netstandard2.0 project, which the SDK ignores with NETSDK1212).
- CI and `-c Release` builds treat warnings as errors (the SDK's default since 6.0; before it,
  `Directory.Build.props` did so in CI only), so a compiler or analyzer warning fails the gate's
  build on a laptop and the `build` job on Linux and Windows.

## Publishing

Publication is GitHub Actions OIDC trusted publishing (`nuget-publish.yml`, environment
`nuget`) on pushes to `main` or a manual run. It builds and tests on Linux and Windows, runs the
warnings gate, and publishes when the diff since the last release touches anything outside
`tests/`, `.github/`, `.claude/`, `.config/`, `CHANGELOG.md`, `coverage.runsettings`,
`renovate.json`, `nuget.config` and the agent instruction files; a push that changes nothing shipped ends with the
notice "Nothing to publish". A change of the `ANcpLua.NET.Sdk` line in `global.json` alone ships
nothing either: the SDK is a build-time MSBuild SDK and no package depends on it. If its bump published, SDK →
Roslyn.Utilities → Analyzers → SDK would release in a loop, as seen on 2026-12-10, so the bump rides
along with the next shipped change. It then tags the built commit `vX.Y.Z` and creates a GitHub release
whose notes come from the commits. A push needs no tag and no wait for a running publish. The run
fails with the fix in its message when `VERSION` is below the highest release or the version's tag
belongs to another commit. A new package ID needs its own NuGet trusted-publisher policy. A manual
`dotnet nuget push` would skip the gate and the tag, so packages leave through the workflow only.
To see what a push shipped, read the run's notice ("Published X.Y.Z from …" or "Nothing to
publish"; `gh run list --commit "$(git rev-parse <sha>)" --workflow nuget-publish.yml`; a short SHA matches no run, measured 2026-12-12), or `git tag --contains <sha>`
for the first release that carries the commit. nuget.org's flat-container index lists a new version
some minutes after the push (ANcpLua.NET.Sdk 5.1.1 was not listed ten minutes after, 2026-12-10). A
cancelled run on `main` is one that a newer push replaced, not a failure.
