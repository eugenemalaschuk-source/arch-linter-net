# Spec Delta

## MODIFIED Requirements

### Requirement: Human, JSON, and Testing projections share one Core result

Core, CLI human output, CLI JSON output, and the NUnit Testing surface SHALL
project the same canonical health result and dimension states. JSON SHALL use
the `architecture-health/v1` schema identifier, stable ordering, and
machine-readable gate/health reasons. By default, the CLI SHALL use the
established Health gate exit contract: `pass` exits 0, `fail` exits 1, and
`unassessable` exits 2. When `--validation-gate strict,audit` is selected with
`--mode all`, the CLI SHALL instead use the combined strict+audit validation
outcomes from that same Health evaluation for its process exit code, with the
same pass/fail/unassessable precedence as the root `--mode strict,audit`
validation invocation.
Selecting this validation gate SHALL NOT change the Health gate, the canonical
Health JSON, or the validation findings and provenance recorded there. The
CLI SHALL distinguish valid-but-unassessable Health evidence from invalid
arguments, policy, or runtime failures that also exit 2.

#### Scenario: Projections agree on external unassessability
- **WHEN** required external evidence is missing or bound to the wrong revision
- **THEN** Core, human output, JSON, and the Testing surface expose the same
  `unassessable` gate and health states with the same dimension reasons

#### Scenario: Audit-only diagnostics do not become a gate failure
- **WHEN** the current analysis contains only audit diagnostics and every
  configured blocking authority passes
- **THEN** the summary retains the audit evidence without converting it into a
  failing gate state

#### Scenario: Repeated projection is deterministic
- **WHEN** equivalent canonical authority inputs are projected more than once
- **THEN** the resulting summary, dimension ordering, human output, and JSON
  output are equivalent

#### Scenario: Strict+audit exit gate blocks audit-only findings
- **WHEN** Health runs with `--mode all --validation-gate strict,audit` and
  strict passes while audit validation fails
- **THEN** stdout remains a valid `architecture-health/v1` document with the
  canonical Health gate and audit evidence
- **AND** the process exits with the same failure code as
  the root `--mode strict,audit` validation invocation on identical inputs

#### Scenario: Strict+audit exit gate preserves clean success
- **WHEN** Health runs with `--mode all --validation-gate strict,audit` and both
  validation outcomes pass
- **THEN** the process exits 0 and emits the canonical Health document

#### Scenario: Strict+audit exit gate preserves strict failure
- **WHEN** Health runs with `--mode all --validation-gate strict,audit` and the
  strict validation outcome fails
- **THEN** the process exits with the same failure code as the root
  `--mode strict,audit` validation invocation on identical inputs

#### Scenario: Strict+audit exit gate preserves unassessable validation
- **WHEN** Health runs with `--mode all --validation-gate strict,audit` and a
  validation outcome has unassessable completion evidence
- **THEN** the process exits with the same unassessable code as the root
  `--mode strict,audit` validation invocation on identical inputs

#### Scenario: Strict+audit exit gate uses one Health snapshot
- **WHEN** Health runs with `--mode all --validation-gate strict,audit`
- **THEN** Health, strict validation, audit validation, and the exit decision
  use the same immutable analysis snapshot
- **AND** the Health analysis profile reports one snapshot materialization and
  two evaluated modes

#### Scenario: Strict+audit exit gate requires both Health modes
- **WHEN** `--validation-gate strict,audit` is selected with `--mode strict` or
  `--mode audit`
- **THEN** the CLI rejects the arguments before starting analysis

#### Scenario: Strict+audit exit gate enforces stale ignored violations
- **WHEN** a version 1 policy sets `analysis.unmatched_ignored_violations` to
  `error` and has a stale ignored violation in either strict or audit, and
  Health runs with `--mode all --validation-gate strict,audit` with or without
  `--change-snapshot`
- **THEN** the process exits with the same failure code as the root
  `--mode strict,audit` validation invocation on identical inputs
- **AND** the Health gate and canonical Health JSON remain unchanged from a
  Health invocation without `--validation-gate`
