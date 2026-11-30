# Design

## Context

The Health snapshot evaluates strict and audit with Health's canonical unmatched-ignore projection, which omits unmatched ignored violations from its public validation receipts. Combined Validate enables enforcement, so the Health exit gate currently sees a different `Passed` and assessment-completion result for stale ignores. Health's JSON and default exit behavior must remain canonical.

## Goals / Non-Goals

**Goals:**

- Derive a gate-only strict/audit result from evidence collected during each existing snapshot mode evaluation.
- Recompute applicability completion and pass state using the same unmatched-ignore enforcement rule as combined validation.
- Keep canonical Health receipts and serialization unchanged, including when `--change-snapshot` is requested.
- Share combined exit-code precedence from a neutral CLI boundary outside command modules.

**Non-Goals:**

- Re-run contract execution, create another analysis snapshot, or add a public Core API.
- Include the debt gate or other Health-only dimensions in the strict+audit validation exit decision.

## Decisions

1. **Retain an enforcement-ready mode projection during the existing Core evaluation.** The snapshot projector already reads the mode's unmatched-ignore evidence to produce waiver lifecycle receipts. It will retain the same coverage-filtered, provenance-enriched list and the mode's ordinary pass state before unmatched-ignore enforcement. Health continues to publish its current outcome. The opt-in CLI gate creates a separate internal `ValidationOutcome` projection that applies the configured unmatched-ignore failure rule and recomputes completion evidence and applicability from the same records.

   Re-running an evaluator or setting enforcement on the whole Health snapshot could alter Health receipts or repeat mode execution, so neither preserves the established one-snapshot and canonical-output contracts. Adding `DebtGate.Passed` would also include authorities outside ordinary combined validation.

2. **Keep combined exit precedence in CLI abstractions.** A named resolver under `ArchLinterNet.Cli.Abstractions` will own the existing combined-validation precedence. Validate and Health will call it directly, avoiding a dependency from one command module to another.

## Risks / Trade-offs

- **The gate-only projection could diverge from Health's normal filtering or applicability rules.** Build it from the snapshot projector's existing filtered and enriched evidence and reuse the Core completion evaluator; cover strict and audit cases through both normal Health and `--change-snapshot` CLI paths.
- **Future validation blockers could be omitted from the retained ordinary-pass state.** Keep the retained value adjacent to the existing ordinary-pass calculation so it includes every current non-unmatched blocker before completion is derived.

## Migration Plan

No persisted or public format changes. The behavior is opt-in and applies immediately to `--validation-gate strict,audit`.
