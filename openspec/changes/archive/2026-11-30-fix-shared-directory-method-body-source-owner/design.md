# Design

## Context

`ArchitectureMethodBodyPreparationCache` currently resolves a method-body contract's assembly hint by comparing each matched source file's directory against discovered project directories, keeping the longest prefix and the first project on equal length. The project-aware Roslyn resolution that follows already exposes each project's evaluated `Compile` files (`ArchitectureProjectRoslynContext.SourceFilePaths`), but only its reference paths are consumed. See proposal.md for the false-attribution this causes in shared-directory Unity layouts.

## Goals / Non-Goals

**Goals:**

- Use evaluated compile ownership as the authority for `SourceAssemblyHint` wherever an evaluated inventory exists.
- Keep results independent of project discovery order and normalize paths consistently with the existing ownership code ( OrdinalIgnoreCase, slash-normalized directories).
- Report unresolved ownership through the existing explicit fallback diagnostic instead of inventing an owner.

**Non-Goals:**

- Changing namespace-based source selection, ignore/baseline identity rules, the fallback compilation, or IL scanning.
- Adding new public API, diagnostic payload types, policy schema fields, or benchmark counter properties.
- Reworking the separate source-file-fact ownership index (issue #1131).

## Decisions

### 1. Compile inventories decide ownership only when they can be consulted

When directory containment yields exactly one nearest project, keep the existing path and validate the resulting design-time build's `SourceFilePaths` against all matched source files (the resolution is already required for references, so this adds no extra build). When containment is tie-ambiguous or finds no project, resolve the candidate projects through the existing cached `ArchitectureProjectRoslynResolution` seam and use their evaluated source paths: one distinct owner wins, several or none produce no owner.

Alternatives: resolving every discovered project for every contract was rejected because each resolution is a design-time MSBuild build; using directory ties unchanged was rejected because it is the reported bug.

### 2. Reuse the existing per-project resolution cache

The `ProjectContextKey -> Lazy<ArchitectureProjectRoslynResolution>` cache is the single place that performs design-time builds. Compile ownership consults the same cache, so repeated contracts over the same project do not rebuild it. If a project's evaluation fails, it contributes no compile evidence; if no candidate has evidence, the pre-existing directory rule remains in effect and preserves earlier behavior for unrestored projects.

### 3. Evidence and uncertainty use existing seams

`SourceAssemblyHint` continues to flow into `ArchitectureContractExecutionContext.IsIgnored`, so a resolved owner appears as `source-assembly` on method-body finding identities without any payload/API change. For ambiguous or missing ownership the preparation returns no hint and a fallback reason; `MethodBodyChecker` emits its existing Configuration diagnostic with a reason that names compile ownership explicitly.

### 4. Preserve cancellation and work counters

All new scans keep per-file and per-project cancellation checks. Benchmark counters stay unchanged: the directory candidate pass records the same ownership lookups/comparisons and the compile-owner pass records the same build-context resolution counter it already uses.

## Risks / Trade-offs

- [A file is selected by namespace but excluded from every evaluated `Compile` item] → Ownership becomes unknown and a fallback diagnostic is emitted; this is deliberate, because claiming a directory-based owner would reproduce the reported false evidence.
- [A linked file is compiled into two projects] → No single owner is reported; consumers who need per-project evidence must scope source roots/selectors per project (non-goal here).
- [Design-time build unavailable for some candidate projects] → Directory evidence is used only when no candidate could be evaluated; partial evidence never creates an arbitrary owner.
- [Path normalization mismatch between scanner paths and evaluated paths] → Both are canonicalized with full paths and slash normalization before comparison, matching the existing ownership comparer.

## Migration Plan

No configuration or data migration. The change is a behavior-preserving fix for incorrect evidence plus an explicit diagnostic for previously silent ambiguity; existing baselines keyed by `source-assembly` remain valid, while reports that relied on the wrong owner will legitimately change.

## Open Questions

None.
