# Proposal

## Why

The opt-in Health strict+audit gate can currently pass stale ignored violations that ordinary combined validation rejects, so consumers can receive a false success when replacing two commands with one.

## What Changes

- Preserve Health's canonical result while deriving the selected strict+audit exit verdict with the same unmatched-ignore enforcement as ordinary combined validation.
- Keep the enforcement projection on the existing analysis snapshot and exercise strict and audit stale-ignore cases, including `--change-snapshot`.
- Move combined validation exit-code precedence into a neutral CLI abstraction used by Health and Validate.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `architecture-health-summary`: require strict+audit gate parity for stale ignored violations without changing canonical Health evidence.

## Impact

Affected areas are the Core validation outcome projection, Health and Validate CLI boundaries, CLI integration tests, and the Architecture Health specification. No public API, schema, persisted format, or policy syntax changes are required.
