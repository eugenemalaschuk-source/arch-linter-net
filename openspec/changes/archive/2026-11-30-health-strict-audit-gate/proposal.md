# Proposal

## Why

Consumers that need both `architecture-health/v1` and a blocking strict+audit verdict currently run Health and combined validation independently, repeating preparation and analysis. Health's own gate does not substitute for strict+audit validation because audit findings can degrade Health while still needing to block the combined validation gate.

## What Changes

- Add an explicit Health CLI option that derives the blocking strict+audit process exit from Health's strict and audit validation receipts in the same immutable snapshot.
- Preserve the canonical `architecture-health/v1` JSON shape and Health gate meaning; the new option changes only which existing verdict controls the CLI exit code.
- Cover clean, strict-only failure, audit-only failure, unassessable evidence, and single-preparation behavior with CLI tests.
- Document the supported invocation and output/exit contract, and record a paired multi-project benchmark with elapsed time and scope-parity evidence.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `architecture-health-summary`: define the opt-in strict+audit exit gate over the same Health snapshot while preserving the canonical Health document and default behavior.

## Impact

The change is limited to the Health CLI option parsing, Health command exit/profile selection, CLI integration tests, the Architecture Health reference, and issue-scoped benchmark evidence. It reuses the existing strict/audit `ValidationOutcome` receipts and combined-validation exit rules; it adds no Core API, schema, dependency, or persisted-state changes.
