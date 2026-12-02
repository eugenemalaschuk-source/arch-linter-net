# Spec Delta

## MODIFIED Requirements

### Requirement: Pull request validation artifacts have short, recoverable retention

Same-run pull-request CI artifacts SHALL be retained for one day after upload, except the canonical `architecture-health` and bound `architecture-health-badge-v1` artifacts required by the post-merge publisher, which SHALL be retained for 90 days. When a downstream consumer cannot retrieve required evidence, the workflow SHALL fail closed. Before merge, recovery SHALL use a complete producing-workflow run bound to the exact PR head. After merge, a transient publisher retry SHALL use the original publisher run only while its required source artifacts remain available and the current `main` SHA still matches that run.

#### Scenario: Consumers retrieve CI evidence during the same run

- **WHEN** a pull-request CI run completes its transient artifact producers
- **THEN** coverage, Checkpoint B, and other transient architecture-report artifacts remain available for one day
- **AND** same-run downstream jobs and completed-run publishers consume the exact run's artifact

#### Scenario: Post-merge badge publisher consumes retained evidence

- **WHEN** pull-request CI uploads the canonical Health and bound badge artifacts for a successful Architecture Coverage producer
- **THEN** both named artifacts remain available for up to 90 days
- **AND** the trusted publisher consumes only the exact producer run after the matching PR is merged

#### Scenario: Manual cleanup preserves post-merge badge evidence

- **WHEN** a maintainer prepares a manual transient-artifact cleanup plan
- **THEN** `architecture-health` and `architecture-health-badge-v1` are excluded from its deletion allowlist
- **AND** artifacts for open pull requests remain protected until the post-merge consumer has completed or the artifacts expire naturally

#### Scenario: Required CI evidence is unavailable

- **WHEN** a downstream job cannot retrieve an artifact or a completed-run publisher observes that it expired
- **THEN** the consumer fails or publishes its existing explicit unavailable result
- **AND** recovery reruns complete CI for the same open PR head and never reuses another run's evidence

#### Scenario: Post-merge publisher fails transiently while exact evidence remains

- **WHEN** the post-merge publisher fails transiently, both required source artifacts remain available, and `main` still has the publisher run's SHA
- **THEN** a maintainer may rerun that exact publisher run
- **AND** the publisher continues to consume only the artifact from its recorded Architecture Coverage source run

#### Scenario: Post-merge evidence expires or source identity changes

- **WHEN** required evidence is expired or the current source identity no longer matches the publisher run
- **THEN** the publisher fails closed and does not use artifacts from another run
- **AND** fresh evidence requires a new reviewed PR cycle

### Requirement: Actions storage inventory is read-only and warning-only

The repository SHALL provide a scheduled, manually dispatched inventory of non-expired Actions artifacts at least every three hours. It SHALL show an informational notice at 300 MiB and a warning at 400 MiB without failing or gating pull-request validation. It SHALL use GitHub pagination links, artifact-ID deduplication, and `total_count` checks, and SHALL report an error rather than a partial total when a stable complete inventory cannot be established within three attempts. It SHALL NOT upload or delete artifacts.

#### Scenario: Inventory reaches its warning threshold

- **WHEN** active storage reaches at least 300 MiB but remains below 400 MiB
- **THEN** the inventory reports the measured bytes and emits an informational notice
- **WHEN** active storage reaches at least 400 MiB
- **THEN** the inventory reports the measured bytes and emits a warning without failing due to the threshold

#### Scenario: Pagination changes while the inventory is being collected

- **WHEN** the artifact set changes between page requests or between complete inventory passes
- **THEN** the inventory deduplicates records by artifact ID, validates stable `total_count` values, and retries the complete scan at most three times
- **AND** it reports a collection error without presenting a partial or inconsistent total if two consecutive complete scans do not match

#### Scenario: Inventory cannot access the API

- **WHEN** a GitHub artifact API request fails
- **THEN** the inventory reports the error and does not attempt cleanup or modify repository state

## ADDED Requirements

### Requirement: Manual artifact cleanup is auditable and preserves deferred evidence

A manual cleanup plan SHALL emit a pre-deletion manifest with exact artifact IDs, names, sizes, expiry and creation times, producer run IDs, branches, and head SHAs. It SHALL use an explicit transient-artifact allowlist, validate producer and publisher metadata, and exclude the two post-merge badge evidence names. No scheduled or pull-request workflow SHALL delete artifacts.

#### Scenario: Maintainer reviews a cleanup plan

- **WHEN** a maintainer prepares a manual artifact cleanup
- **THEN** the read-only inventory can emit an ID-level JSON manifest before any delete request
- **AND** the cleanup record can bind each requested deletion and response to an ID from that manifest
- **AND** any historical cleanup whose full ID manifest is unavailable is documented as not independently reproducible rather than inferred from aggregate counts
