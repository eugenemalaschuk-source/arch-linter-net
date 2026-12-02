# Spec Delta

## ADDED Requirements

### Requirement: Pull request validation artifacts have short, recoverable retention

Same-run pull-request CI artifacts SHALL be retained for one day after upload. When a downstream consumer cannot retrieve required evidence, the workflow SHALL fail closed and recovery SHALL use a complete rerun of the producing workflow.

#### Scenario: Consumers retrieve CI evidence during the same run

- **WHEN** a pull-request CI run completes its artifact producers
- **THEN** its coverage, Checkpoint B, and architecture-report artifacts remain available for one day
- **AND** same-run downstream jobs and completed-run publishers consume the exact run's artifact

#### Scenario: Required CI evidence is unavailable

- **WHEN** a downstream job cannot retrieve an artifact or a completed-run publisher observes that it expired
- **THEN** the consumer fails or publishes its existing explicit unavailable result
- **AND** recovery requires rerunning the complete producing workflow and never reuses another run's evidence

### Requirement: Actions storage inventory is read-only and warning-only

The repository SHALL provide a scheduled and manually dispatched inventory of non-expired Actions artifacts. The inventory SHALL have read-only artifact access, SHALL warn when usage reaches 400 MiB, and SHALL NOT upload artifacts, delete artifacts, or gate pull-request validation.

#### Scenario: Inventory reaches its warning threshold

- **WHEN** the current repository artifact inventory is at least 400 MiB
- **THEN** the inventory reports the measured bytes and emits a warning without failing due to the threshold

#### Scenario: Inventory cannot access the API

- **WHEN** the inventory API request fails
- **THEN** the inventory reports the error and does not attempt cleanup or modify repository state

### Requirement: Storage remediation preserves non-transient evidence boundaries

Storage remediation SHALL retain the existing policies for release candidate and provenance evidence, private fuzzing evidence, Scorecard evidence, and package publication cleanup. It SHALL NOT change GitHub package visibility.

#### Scenario: Non-transient evidence producers are inspected

- **WHEN** Actions artifact retention is reduced for pull-request CI and Qodana
- **THEN** release, fuzzing, Scorecard, and package-publication artifact policies remain unchanged
- **AND** all four NuGet packages retain their verified public visibility
