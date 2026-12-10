# ANcpLua.Roslyn.Utilities engineering contract

This is the repository's single policy + navigation file for AI agents and
contributors. Keep findings in issues,
PRs, and tests, not in this document. Downstream chain: this repo → `ANcpLua.NET.Sdk` (GitHub-only) →
`ANcpLua.Agents` → qyl agent runtime, so a broken restore or a signature change
here propagates the whole way down.

## Release versions

`Version.props` owns the explicit stable `ReleaseVersion` on `main`. Bump it for each
release; `scripts/release_version.py` rejects stale versions and tags belonging to a
different commit before publication. Builds read the same source version without authorizing a release,
so a documentation-only change can still run checks without publishing. A rerun of the same tagged commit is supported. There is no implicit
patch increment or version override. `main` is the only release line; CI no longer
publishes `release/**` branches.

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
- [ANcpLua.Analyzers](https://github.com/ANcpLua/ANcpLua.Analyzers): analyzer consumer of the source-only utilities.
- [ANcpLua.Agents](https://github.com/ANcpLua/ANcpLua.Agents): successor location for agent workflow/test helpers; do not describe this repo as the MAF runtime home.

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
a package count or a version in prose — `Version.props` owns the version line and git
tags (`v*`) own what is published. State the source of truth, not a snapshot.

## Framework conventions

Branch protection, auto-merge, CodeRabbit posture, release flow, dependency graph,
and the cross-repo bootstrap rules for the four ANcpLua framework repos live in one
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
set. `Directory.Packages.props` references the package `ANcpLua.NET.Sdk` (its version is in
`Version.props`); referenced as a package it brings its rule files and four analysis properties
(`EnableNETAnalyzers`, `EnforceCodeStyleInBuild`, `AnalysisLevel` `latest`, `AnalysisMode` `None`)
and nothing else of the SDK. The set's spec is `docs/specs/shared-rule-set.md` in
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
- CI builds treat warnings as errors (`Directory.Build.props`, when `CI` is `true`), so a compiler
  or analyzer warning also fails the `build` job on Linux and Windows.

## Publishing

Publication is GitHub Actions OIDC trusted publishing (`nuget-publish.yml`) on pushes
to `main` or a manual run. It validates `ReleaseVersion`, builds and tests on Linux and
Windows, and publishes only when the diff since the tag touches a shipped surface.
It then creates the matching tag and GitHub release. A new package ID needs its own
NuGet trusted-publisher policy. Keep release work local until the consuming release
wave is ready, since a shipped-surface main push can publish. Never print credentials
or bypass a failed native gate with a manual package push. A failed release corrected
before publication keeps its intended version; an already published version must be bumped.
