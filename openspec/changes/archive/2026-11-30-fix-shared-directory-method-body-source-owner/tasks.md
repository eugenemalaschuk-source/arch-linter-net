# Tasks

## 1. Ownership resolution

- [x] 1.1 Extend method-body preparation to collect all equal-specificity directory candidates instead of silently keeping the first, and verify existing single-owner tests still pass.
- [x] 1.2 Prefer evaluated `Compile` inventories for ownership: unique owner wins, shared or missing inventory yields no owner, and no evaluated evidence falls back to directory containment; verify with a shared-directory fixture that reverses project order.
- [x] 1.3 Validate the resolved owner's evaluated source inventory against all matched files and emit an explicit fallback reason on ambiguity or missing compile ownership; verify the exact diagnostic text with a focused test.

## 2. Regression coverage

- [x] 2.1 Add a reproducible fixture with runtime and Editor projects in one directory, disjoint explicit `Compile` items, and a namespace overlapping the runtime layer; verify method-body evidence carries the Editor assembly for both project orders.
- [x] 2.2 Cover linked/shared and absent compile ownership; verify no arbitrary assembly is attributed and the fallback diagnostic is explicit.
- [x] 2.3 Verify namespace selector semantics, dependency/coverage contracts, and existing method-body preparation reuse/cancellation tests remain green.

## 3. Validation and synchronization

- [x] 3.1 Run focused Core tests, `make fmt`, relevant lint checks, and `openspec validate`; verify all pass.
- [x] 3.2 Synchronize specs with the implemented behavior and archive the change; verify the archived spec contains the updated ownership requirement.

## Workflow follow-up

- Open one PR targeting `main` with `Closes #1162` after tasks and archive complete.
