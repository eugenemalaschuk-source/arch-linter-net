# Tasks

## 1. Core Health gate parity

- [x] 1.1 Extract the canonical `error` / `warn` / `off` validation rule and use it in both policy composition and Health gate projection; verify existing severity-validation tests pass.
- [x] 1.2 Preserve `PreflightBlocked` outcomes before enforcement-projection requirements; verify the blocked result remains negative and retains its diagnostics.

## 2. CLI regressions and Qodana cleanup

- [x] 2.1 Add a real missing-prepared-receipt Health scenario and verify strict+audit exit parity, blocked diagnostics, and `architecture-health/v1` JSON.
- [x] 2.2 Add a monolithic invalid-severity parity scenario and verify Health and combined Validate both exit with invalid-policy code 2.
- [x] 2.3 Resolve the 14 new blocking Qodana findings from this branch; verify focused CLI tests and reviewed public API checks pass.

## 3. Validation

- [x] 3.1 Run the complete CLI test project, C# formatting checks, architecture lint, public API check, and OpenSpec validation; record exact results for the PR.

## Workflow follow-up

- Archive this change after implementation and specification synchronization, then run `openspec validate --all`.
- Commit and push the fixes to the existing issue branch, update PR #1177, and monitor all check runs and the separate `qodana` commit status without merging.
