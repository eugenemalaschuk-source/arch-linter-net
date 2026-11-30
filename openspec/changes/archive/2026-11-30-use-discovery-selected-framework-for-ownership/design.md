# Design

## Context

Fourth PR #1174 review: the compile-ownership resolver rejected multi-targeted projects without a global `analysis.target_framework`, although discovery already selects a unique framework when exactly one build output is present. See proposal.md for motivation.

## Goals / Non-Goals

**Goals:** reuse the discovery-selected framework for each project; preserve `analysis.target_framework` as override; keep `Unknown` for genuinely indeterminate contexts.

**Non-Goals:** change discovery's output-selection rules, public API, policy schema, or Qodana/CI gates.

## Decisions

- Derive the selected TFM from `ProjectDiscoveryResult.ResolvedAssemblyPathsByNormalizedProjectPath`: the segment following the configuration segment in the resolved assembly path must match a declared framework.
- Framework priority: policy override, discovery-selected output, single declared framework, then failure.
- Both the ownership pass and the reference-resolution pass use the same selection helper, so one project cannot be evaluated under a different TFM than the one used for ownership.

## Risks / Trade-offs

- [Multiple discovered outputs with no override] → Still `Unknown`, matching existing discovery behavior.
- [Stale output path recorded by discovery] → The path is evidence only for framework selection; ownership still requires a successful design-time build.

## Migration Plan

None; unreleased PR follow-up.

## Open Questions

None.
