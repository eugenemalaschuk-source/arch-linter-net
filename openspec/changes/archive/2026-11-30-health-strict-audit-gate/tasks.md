# Tasks

## 1. Health strict+audit exit gate

- [x] 1.1 Add `--validation-gate strict,audit` to Health, reject unsupported values or a non-`all` Health mode before analysis, and reuse the combined validation exit rules for the Health evaluation's strict/audit receipts; verify existing Health behavior remains unchanged without the option.
- [x] 1.2 Add CLI integration coverage for clean success, strict-only failure, audit-only failure, unassessable validation evidence, invalid mode combinations, canonical Health JSON, exact parity with the root `--mode strict,audit` validation invocation, and one snapshot/two evaluated modes; verify the focused Health tests pass.

## 2. Consumer documentation and benchmark

- [x] 2.1 Document the command, canonical artifact, independent Health and strict+audit verdicts, and exit codes; verify the reference docs build/lint and the CLI help names the option.
- [x] 2.2 Benchmark the legacy two-invocation workflow and the new invocation on the same multi-project workload and prepared-input mode; record elapsed time, strict/audit scope and outcome parity, preparation counters, workload identity, and environment in issue-scoped evidence.

## 3. Final validation and specification lifecycle

- [x] 3.1 Run risk-appropriate CLI tests, formatting, directly implicated lint, and OpenSpec validation; record exact commands and outcomes, and verify the working diff contains no unrelated artifacts.
- [x] 3.2 Synchronize the Health specification to the tested behavior, archive `health-strict-audit-gate`, run `openspec validate --all`, and inspect the synchronized and archived spec files.
