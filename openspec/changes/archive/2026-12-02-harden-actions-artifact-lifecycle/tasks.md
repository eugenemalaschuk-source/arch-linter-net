# Tasks

## 1. Preserve post-merge badge evidence

- [x] 1.1 Set only `architecture-health` and `architecture-health-badge-v1` uploads to 90-day retention; update the workflow contract test to verify exactly two 90-day uploads and fourteen one-day uploads.
- [x] 1.2 Update the storage runbook's retention table and recovery instructions; verify it describes the exact-run publisher and fail-closed recovery path.
- [x] 1.3 Refresh the reviewed producer workflow digest after editing `ci.yml`; verify both trusted registry configurations still match the exact workflow blob.

## 2. Make inventory complete and auditable

- [x] 2.1 Follow validated GitHub `Link` pagination, validate `total_count`, de-duplicate by artifact ID, and require two consecutive identical complete scans within three attempts; add tests for changing pagination, duplicate IDs, malformed metadata, retries, and exhaustion.
- [x] 2.2 Add stdout-only JSON manifest mode with artifact/run provenance and tests for its required fields; verify default human output remains read-only.
- [x] 2.3 Set the three-hour schedule and 300/400 MiB notice/warning behavior; add workflow and threshold tests proving the inventory remains non-gating with read-only permissions.
- [x] 2.4 Update the manual cleanup runbook to require an explicit transient allowlist and pre-deletion ID manifest, document the unreproducible historical manifest gap, and distinguish account billing observations from repository artifact measurements; verify the JSON CLI returns a parseable live manifest.
- [x] 2.5 Replace the ambiguous workflow-step regex flagged by SonarCloud; verify focused tests and that the inventory module remains above the new-code coverage threshold.

## 3. Integrate and verify

- [x] 3.1 Run the focused inventory and producer-pin tests, workflow lint, and documentation lint; verify pagination, retention, alert thresholds, registry provenance, and read-only workflow contracts pass.

## Workflow follow-up

- Archive `harden-actions-artifact-lifecycle` and run `openspec validate --all`; verify the main `github-actions-ci` spec has no delta headers.
- After implementation, review the final diff, push the changes to the existing PR #1181, and verify its required CI checks. Do not merge the PR.
