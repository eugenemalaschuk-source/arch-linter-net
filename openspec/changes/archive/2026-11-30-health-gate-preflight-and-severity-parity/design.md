# Design

## Context

See proposal.md for motivation. The Health validation-gate projection shares `ValidationOutcome` results with combined Validate but runs after Health has already built its canonical report. A blocked prepared-receipt preflight is a valid negative receipt without contract-evaluation enforcement evidence; malformed unmatched-ignore severity is currently validated only when the ordinary enforcement flag is enabled.

## Goals / Non-Goals

**Goals:**

- Keep blocked-preflight outcomes eligible for combined exit-code resolution without replacing their diagnostics or Health report.
- Make the Health gate and ordinary validation use one severity contract.
- Remove the branch's 14 new blocking Qodana findings without changing unrelated analyzer policy.

**Non-Goals:**

- Change the canonical Health gate, dimensions, JSON, or validation receipts.
- Change prepared-receipt preflight behavior or the ordinary Validate command's policy.
- Refresh or weaken the reviewed Qodana baseline.

## Decisions

- Extract the existing `error` / `warn` / `off` check into one internal Core validation helper. Call it from policy composition and the Health gate-only outcome projection so both paths produce the same invalid-severity exception.
- Validate the severity before gate branching. Then return an already `PreflightBlocked` outcome unchanged; only an evaluated `error` outcome requires unmatched-ignore enforcement evidence.
- Keep the Qodana repair scoped to findings introduced by this pull request. Preserve public `ValidationOutcome.UnmatchedIgnoredViolations` API shape and document its intentional public setter visibility with a local analyzer suppression rather than narrowing the API.
- Exercise missing prepared-receipt behavior with a small real project build and actual CLI invocations. Compare gated and default Health JSON while asserting the gate-specific failure exit code.

## Risks / Trade-offs

- **The prepared-receipt test invokes a local .NET build for its fixture** → Keep the fixture dependency-free and isolated under a unique temporary directory; use it only to create an assembly without publishing a receipt.
- **Analyzer suppression could hide a future visibility issue** → Scope it to the one stable public receipt property and explain the reviewed public-API constraint inline.

## Migration Plan

No migration is required. Existing policies using `error`, `warn`, or `off` retain their behavior. Invalid severity values continue to fail validation and now fail consistently through the Health exit gate.
