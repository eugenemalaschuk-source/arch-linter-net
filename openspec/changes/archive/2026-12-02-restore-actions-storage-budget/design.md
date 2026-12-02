# Design

## Context

See `proposal.md` for the verified billing findings and user-directed dependency scope. The existing CI artifacts are consumed by jobs in the same run and completed-run publishers; the observed publisher delay is under one minute. Main Quality already retains its canonical coverage evidence for one day. Qodana evidence is exact-run evidence consumed by a default-branch publisher and currently retains for fourteen days. Release/provenance, fuzzing, Scorecard, badge bootstrap, and package publication artifacts have distinct consumers or audit purposes.

## Goals / Non-Goals

**Goals:**

- Reduce ongoing Actions storage while preserving fail-closed consumers and a documented rerun path.
- Detect repository artifact growth before reaching the free-tier limit without introducing a privileged cleanup workflow.
- Consolidate the requested Roslyn and GitHub Actions Dependabot changes into the issue branch and PR.
- Remove only completed, consumed CI/Qodana artifacts after a fresh metadata-backed dry run.

**Non-Goals:**

- Changing package visibility, publishing behavior, release evidence TTL, or quality-gate semantics.
- Automatically deleting artifacts from any workflow.
- Making Qodana treat a change to its own protected workflow as assessable.

## Decisions

1. **One-day retention for same-run CI evidence.** Change the `ci.yml` upload TTLs from two days to one day. Keep Main Quality at its existing one-day TTL. The measured consumers run in the same workflow or publish within seconds; once the exact artifact expires, rerun the complete producer workflow. Do not create a delayed consumer path or cross-run evidence reuse.

1. **Two-day Qodana evidence retention.** Change only Qodana's evidence TTL from fourteen to two days. The publisher runs within seconds. Existing exact-run identity and fail-closed missing/expired behavior remain authoritative; retry by rerunning that PR's scan.

1. **Read-only, non-gating inventory.** Add a weekly and manual workflow with `actions: read` and contents checkout only. A small standard-library script pages through the repository Actions artifacts API, sums non-expired artifact sizes, prints the total and emits an annotation at 400 MiB. The threshold is warning-only. The workflow uploads no inventory artifact and has no delete permission or cleanup logic. API errors are visible as workflow failures but never cause a mutation.

1. **Preserve evidence with separate purposes.** Leave release-NuGet, Scorecard, Git-parser fuzzing, badge promotion, and main package cleanup policies unchanged. Keep all four NuGet packages public; no visibility write is required.

1. **Use a one-time, allowlisted cleanup.** Immediately before cleanup, enumerate artifacts and their owning workflow run status, age, name, and size again. Delete only artifacts whose producer run is completed and which match either (a) CI workflow artifacts older than 24 hours named `dotnet-coverage-*`, `checkpoint-b-pr-*`, or `architecture-*`, or (b) Qodana Community evidence older than 48 hours named `qodana-evidence-*`. Exclude release, security, unknown, and all other artifacts. Capture before/after API totals and row counts. This narrow deletion is not encoded in repository automation.

1. **Consolidate dependency updates without weakening Qodana trust.** Align both Core Roslyn package references to 5.12.0 to resolve NU1107. Apply all seven pinned action updates from the two open Dependabot PRs. Update the Qodana workflow contract expectation and the CI workflow SHA entries in the badge registry; update the two user-facing setup-dotnet examples to the new v6.1 pin. Qodana's trusted reporter intentionally treats any `qodana.yml` change as a protected scanner-policy change, so the Qodana status is expected to remain fail-closed on this consolidated PR. Do not alter its protected path list to manufacture a pass.

## Risks / Trade-offs

- [Artifact expires before an unusual delayed consumer or manual retry] → Consumers fail closed and recovery reruns the complete producer workflow; current publisher latency is under one minute and TTL is at least one day.
- [Inventory total differs from account billing meter due aggregation timing or other accounts] → State that the API value is a repository snapshot; retain the account UI evidence separately and provide the exact manual Billing path for verification.
- [Qodana action pin update prevents its required PR status from passing] → Preserve the protected-workflow boundary, explain the expected status in the PR, and require maintainer review of the workflow pin before any trusted default-branch run.
- [Roslyn 5.12.0 introduces compatibility or restore issues] → Restore the solution and run the complete Core test project locally; PR CI remains the cross-platform authority.

## Migration Plan

1. Land retention, monitoring, documentation, tests, and dependency updates together in the single #1168 branch.
1. Recalculate and review the exact cleanup allowlist against current repository API state, delete only matching completed artifacts, then record the measured post-cleanup inventory.
1. Run focused local validation and open one PR against `main`. After it exists, close Dependabot PRs #1159 and #1173 without deleting their branches. Do not merge this PR.

Rollback restores the prior artifact TTL values and removes the inventory workflow/script if their behavior is faulty. Previously deleted ephemeral artifacts cannot be restored; the cleanup predicate excludes evidence with release, security, or other audited purpose.

## Open Questions

None. Billing, ownership, package visibility, consumers, and the Qodana trust behavior were verified before design.
