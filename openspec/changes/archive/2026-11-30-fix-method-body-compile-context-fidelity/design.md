# Design

## Context

Third PR #1174 review: compile-inventory ownership was evaluated with MSBuild defaults although configuration and target frameworks were part of the session cache key. See proposal.md for motivation.

## Goals / Non-Goals

**Goals:** evaluate compile ownership for `analysis.configuration` and one selected TFM; fail closed with `Unknown` when the build context is indeterminate; regression-test configuration-scoped `Compile` items.

**Non-Goals:** change namespace selection, public API, policy schema, or the separate source-file-fact index.

## Decisions

- Extend the internal resolver interface with `configuration` and `targetFramework`; set both as MSBuild global properties, mirroring `ArchitectureFrameworkReferenceEvaluator`.
- Select the framework from `analysis.target_framework` when present, otherwise from a single declared TFM. Multiple declared TFMs without an explicit selection, a requested TFM absent from the project, or no declared TFM are hard failures that produce no owner and no directory fallback.
- Keep the legacy resolver overload for existing callers; production callers always pass the context explicitly.
- Cover the branch with fast fake-resolver unit tests and one real MSBuild fixture with Debug/Release conditional `Compile` items.

## Risks / Trade-offs

- [A multi-target project now needs `analysis.target_framework`] → Required for truthful compile evidence; explicit diagnostic replaces a silent arbitrary choice.
- [Additional MSBuild global properties] → Same design-time isolation and cached-resolver semantics as before.

## Migration Plan

None; unreleased PR follow-up.

## Open Questions

None.
