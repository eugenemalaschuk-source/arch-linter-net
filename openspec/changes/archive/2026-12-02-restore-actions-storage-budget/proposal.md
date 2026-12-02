# Proposal

## Why

On 2026-12-02, GitHub Billing showed no Packages usage and no billed amount, while the repository's live Actions artifact inventory was 1,524.08 MiB against the GitHub Free 500 MB allowance. Short-lived CI and Qodana evidence dominates the stored bytes; safe retention and cleanup can recover the zero-cost budget without relaxing required validation or release evidence.

## What Changes

- Set same-run pull-request CI artifacts to one-day retention and exact-run Qodana evidence to two days, with full workflow reruns as the recovery path after evidence expires.
- Add scheduled/manual read-only Actions artifact inventory and warning output; it will have no artifact upload or delete permission and will not gate pull requests.
- Record billing attribution, public NuGet visibility, retention rationale, and measured before/after footprint, while preserving release, fuzzing, Scorecard, and package-publishing evidence boundaries.
- In response to the user's follow-up, combine the two open Dependabot PR updates into this issue PR: align Roslyn CSharp and VisualBasic to 5.12.0 and include all seven GitHub Actions pin updates. Keep the existing Qodana fail-closed policy for changes to its workflow.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `github-actions-ci`: Define short retention for same-run CI evidence and read-only storage inventory.
- `qodana-community-ci`: Define short exact-run evidence retention and fail-closed recovery after expiry.

## Impact

Affected workflows include `.github/workflows/ci.yml`, `main-quality.yml`, `qodana.yml`, and a new scheduled/manual inventory workflow. A small Python inventory script and workflow-contract tests will be added. Internal storage guidance will document account billing findings and measurements. Dependency updates affect the Core project file and pinned workflow actions; no product API or package visibility changes are planned.
