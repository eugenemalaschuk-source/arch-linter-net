# Design

## Context

The Health application service already evaluates the requested Health modes from one `ArchitectureAnalysisSnapshot`. With `--mode all`, the resulting Health outcome contains the strict and audit validation receipts used by the Health summary. The validation command separately defines the combined strict+audit exit precedence, including assessment-completion states.

## Goals / Non-Goals

**Goals:**
- Let a Health invocation use its same strict and audit receipts to produce the blocking combined-validation process status.
- Keep the canonical Health JSON and its `gate` semantics unchanged.
- Keep default Health exit behavior unchanged and reject an incomplete mode selection before analysis.

**Non-Goals:**
- Add a second JSON/SARIF verdict document or alter `architecture-health/v1`.
- Re-run policy composition, project discovery, artifact preparation, or validation to derive the selected exit code.
- Change the standalone `validate` or `health` command contracts when the new option is absent.

## Decisions

### Make the alternate exit gate explicit and Health-specific

Add `--validation-gate strict,audit` to the top-level `health` command. Require `--mode all`, which already requests both validation receipts. Reject unsupported gate values and mode combinations before creating an analysis snapshot. Keep the new option out of the shared `ArchitectureAnalysisCommandOptionSet` so unrelated CLI commands do not acquire a Health-specific option.

### Reuse the Health validation receipts and combined exit rules

After one Health evaluation, map its existing strict/audit receipts to the combined-validation exit resolver used by the root `--mode strict,audit` validation invocation. This preserves assessment-completion precedence and effective `ValidationOutcome.Passed` semantics, including attached external-evidence findings. Do not parse Health JSON or create another validation request. With the option absent, continue to map the Health summary gate to the current Health exit code.

### Keep the artifact and process verdict separate

Continue writing exactly the canonical `architecture-health/v1` document. Its `gate` describes the Health authorities as before; the process exit code describes the explicitly requested strict+audit blocking validation gate. Consumers use the command status for the validation decision and do not infer it from the Health summary. When profiling is requested, record completion for the selected process verdict.

### Benchmark equivalent analysis scopes

Compare the established two-invocation workflow (`health --mode all` plus the root `--mode strict,audit` validation invocation) with the new single Health invocation on the same multi-project input and prepared-input mode. Record wall time, snapshot/preparation counters, strict/audit result parity, workload identity/scope, and environment limits. The benchmark is manual evidence and does not become part of normal tests or acceptance.

## Risks / Trade-offs

- An opt-in Health invocation can return a process status that differs from the Health document's `gate`. The option name, help text, reference documentation, and unchanged default behavior make that distinction explicit.
- Shared Health receipts may diverge from combined validation semantics if the latter changes. Reusing the existing combined exit resolver and testing exit parity keeps the contract coupled.
- Benchmark timings vary by host and cache state. Report measured scope and preparation counters alongside time; do not treat the result as a universal performance target.

## Migration Plan

This is additive. Existing Health invocations and artifacts retain their current behavior. Consumers may replace separate Health and strict+audit invocations with `health --mode all --validation-gate strict,audit`, retaining the Health document and using the process exit code as the blocking strict+audit verdict.
