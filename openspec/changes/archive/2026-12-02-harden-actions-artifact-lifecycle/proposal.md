# Proposal

## Why

The storage remediation shortened Architecture Health badge artifacts even though the trusted publisher consumes them after merge, and its manual cleanup classification did not distinguish those artifacts from transient architecture output. The new inventory also needs to detect inconsistent pagination and surface storage growth early enough to act without gating CI.

## What Changes

- Give the two post-merge Architecture Health producer artifacts a distinct retention class, preserve them from transient cleanup, and document provenance-preserving recovery when publication cannot retrieve evidence.
- Run read-only inventory every three hours, show an informational annotation at 300 MiB and a warning at 400 MiB, and fail visibly if a complete stable inventory cannot be established.
- Follow GitHub REST pagination links, validate `total_count`, deduplicate by artifact ID, and make bounded retries when pages show a changing inventory.
- Document account-level billing attribution limits, included-usage alerts, the historical cleanup evidence gap, and an ID-level dry-run manifest procedure for future manual cleanup.

## Capabilities

### New Capabilities

### Modified Capabilities

- `github-actions-ci`: Define separate retention and cleanup classes, stable read-only inventory behavior, earlier warning levels, and auditable manual cleanup.

## Impact

- Updates `.github/workflows/ci.yml`, the inventory workflow, the inventory script and tests, the internal storage runbook, and the existing `github-actions-ci` OpenSpec capability spec.
- No cleanup write permission, package-visibility change, Qodana bypass, or weakening of badge provenance is introduced.
