# Design

## Context

See `proposal.md` for the motivation and `specs/github-actions-ci/spec.md` for the behavior contract. The CI workflow uploads 16 artifacts with explicit one-day retention. Two named artifacts are read later by the trusted publisher after a PR merge. The inventory currently requests numbered pages until it receives a short page, and the runbook describes a broad artifact-name cleanup pattern.

## Goals / Non-Goals

**Goals:**

- Keep post-merge publisher evidence available through the supported public-repository retention window.
- Make the storage report a complete, stable snapshot and provide exact artifact identity for future manual review.
- Keep all inventory and cleanup preparation read-only.

**Non-Goals:**

- Add a new event or privilege path to the badge publisher.
- Automatically delete or upload artifacts from the inventory workflow.
- Infer repository-specific billing from the account-level billing meter.

## Decisions

### Retain only the two post-merge inputs for 90 days

Set `architecture-health` and `architecture-health-badge-v1` to the public repository retention maximum of 90 days. Keep the remaining CI artifacts at one day. The badge publisher remains bound to its current trusted `push` on `main` and exact producer-run metadata; no publisher workflow trigger or permission change is needed.

If evidence is missing while the PR is open, a new full PR CI run on the exact head can regenerate it before merge. If the post-merge publishing run fails transiently, rerun that same publisher run only while its source evidence remains available and `main` still has the expected SHA. If evidence has expired or identity no longer matches, fail closed and use a new reviewed PR cycle to produce fresh evidence; never substitute artifacts from another run. This avoids adding `workflow_dispatch` to a privileged publisher.

### Follow `Link` pagination and require a stable complete snapshot

Use the API response's `Link` header as the only page-navigation authority. GitHub currently returns numeric `/repositories/{id}/actions/artifacts` aliases in its next links, so accept only the GitHub API origin and either that artifact endpoint shape or the requested owner/repository endpoint. Copy the link's query onto the original owner/repository path before the next request, keeping the bearer token and inventory on the requested repository. Reject repeated URLs. Validate each non-negative integer `total_count`, require it to remain equal across pages, validate positive artifact IDs, and deduplicate by ID. Conflicting copies of one ID or a unique-record count different from `total_count` makes that scan incomplete.

An incomplete scan is retried as a whole, at most three times. A report is accepted only after two consecutive complete scans have the same normalized artifact records. This catches page-boundary drift even when a changing set happens to keep the same count. API transport/authentication errors remain visible failures; they are not converted into partial totals.

### Keep the JSON manifest as stdout-only output

Retain the human-readable report and add an opt-in JSON mode. It emits the complete validated snapshot with a generation timestamp and each artifact's ID, name, size, expiry status, expiry/creation timestamps, producer run ID, branch, and head SHA. The script does not create files. A maintainer can redirect the JSON output to a reviewed local file during a future dry run, inspect each producer run and allowlisted artifact name, and then record any deletion response against the manifest ID. Cleanup remains a separate manual action.

### Use a three-hour schedule with non-gating thresholds

Schedule the inventory every three hours. At 300 MiB, emit a notice; at 400 MiB, emit a warning. Neither threshold changes the exit code. API completeness failures do fail the inventory run so a broken measurement cannot look like success.

### Record account-level alert state without asserting repository attribution

The signed-in Billing settings page showed **Included usage alerts: On** when checked on 2026-12-02. Preserve this as a dated observation. Billing usage is account-scoped, so the runbook separates those values from repository-scoped artifact API measurements and does not attribute a precise billed amount to this repository without a repository-level breakdown.

## Risks / Trade-offs

- [More API requests] → Each accepted inventory requires two full scans, and unstable pagination may use all three attempts; the schedule and API remain read-only and bounded.
- [A changing artifact set may prevent a report] → Fail visibly with no partial total; a later scheduled or manual run can produce a stable snapshot.
- [The complete historical deletion set cannot be reconstructed] → Document the missing pre-delete ID manifest and preserve complete manifests for any future cleanup.
- [A publisher failure may outlive its evidence] → Retention is set to the supported maximum, while expired or mismatched evidence continues to fail closed and requires a fresh reviewed PR cycle.

## Migration Plan

1. Change only the two named post-merge CI artifact TTLs; preserve one-day TTLs for all other CI uploads.
1. Deploy the inventory parser, manifest mode, thresholds, cadence, tests, and runbook together in the existing PR.
1. Confirm the scheduled/manual workflow remains read-only and non-gating, then archive this change after validation.

Rollback restores the previous weekly inventory schedule, single-pass page-number collector, 400 MiB warning, and one-day artifact retention. It does not delete or rewrite any artifact.
