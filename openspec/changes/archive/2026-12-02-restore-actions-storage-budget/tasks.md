# Tasks

## 1. Consolidate Dependabot dependency updates

- [x] 1.1 Align `Microsoft.CodeAnalysis.CSharp` and `Microsoft.CodeAnalysis.VisualBasic` at 5.12.0 in the Core project and verify solution restore plus the Core test project.
- [x] 1.2 Apply every workflow pin update from Dependabot PR #1173; synchronize Qodana workflow contract expectations, setup-dotnet documentation examples, and badge registry workflow SHA; verify the affected Qodana/release Python tests and workflow lint.

## 2. Reduce transient artifact retention and add monitoring

- [x] 2.1 Set pull-request CI artifact retention to one day and Qodana evidence retention to two days; verify workflow contract tests cover same-run use and fail-closed exact-run recovery after expiry.
- [x] 2.2 Add the weekly/manual read-only Actions artifact inventory workflow and unit tests for pagination, expired artifacts, byte totals, threshold warning, and API failure; verify the inventory workflow has no upload/delete permission or pull-request trigger.

## 3. Record billing evidence and recover the storage budget

- [x] 3.1 Add internal storage guidance with account billing and package-visibility findings, manual verification steps, a retention/preservation table, and the measured pre-cleanup repository artifact inventory; verify values and timestamps against GitHub UI/API evidence.
- [x] 3.2 Recalculate the cleanup candidate set from live artifact and workflow-run metadata; delete only completed, older-than-TTL `CI` coverage/Checkpoint B/architecture artifacts and `Qodana Community` evidence; record and verify the resulting inventory total and row count.

## 4. Integrate and validate

- [x] 4.1 Review the complete branch diff and run risk-appropriate validation: restore, Core tests, affected Python tests, workflow lint/format checks, and OpenSpec validation; verify no release/fuzzing/Scorecard/package evidence policy changed.

Core test results on the local Windows checkout: solution restore passed; the full Core project ran 4,430 tests (4,410 passed, 18 skipped, 2 failed). `ProductionPartialDeclarations_DoNotSpanMultipleSourceFiles` passed on focused rerun. `Manifest_BudgetExhaustion_UsesOriginalBreadthFirstOrder` exceeded its 15-second guard (25.656 seconds in the suite and 38 seconds on focused rerun) while writing/scanning 10,000 fixture files. No tests or performance guards were changed. The local timing failure remains visible for PR CI to evaluate on its supported runners.

## Workflow follow-up

- Run `openspec archive restore-actions-storage-budget` and `openspec validate --all` after implementation and tests.
- Commit and push the issue branch, then open one PR against `main` with the exact issue title and required body sections; explain the expected fail-closed Qodana status for the protected workflow change.
- After the consolidated PR exists, close Dependabot PRs #1159 and #1173 without deleting their branches. Leave the new PR open and do not merge it.
