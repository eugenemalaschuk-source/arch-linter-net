# Proposal

## Why

The opt-in Health strict+audit exit gate must retain its promised `architecture-health/v1` artifact when prepared-receipt preflight blocks analysis. It must also reject malformed `analysis.unmatched_ignored_violations` values with the same invalid-policy result as combined Validate instead of treating unknown values as non-blocking.

## What Changes

- Preserve blocked validation outcomes and their preflight diagnostics when deriving the Health strict+audit process exit code.
- Apply the canonical unmatched-ignored-violations severity validation before selecting enforcement behavior.
- Add end-to-end coverage for a missing prepared receipt and an invalid monolithic policy severity.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `architecture-health-summary`: Require the strict+audit Health exit gate to preserve canonical JSON for blocked preflight and to reject unsupported unmatched-ignored-violations severities.

## Impact

Core validation severity checks, CLI Health gate exit selection, CLI integration tests, and the existing Architecture Health specification. No public API or dependency changes are intended.
