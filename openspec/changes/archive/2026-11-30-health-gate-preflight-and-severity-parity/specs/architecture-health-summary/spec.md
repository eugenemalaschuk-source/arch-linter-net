# Spec Delta

## ADDED Requirements

### Requirement: Health strict+audit gate preserves blocked-preflight reports
When prepared-receipt preflight blocks validation during a Health strict+audit gate, the CLI SHALL retain the canonical Health document and preflight diagnostics while using the combined validation failure exit code.

#### Scenario: Missing prepared receipt retains Health JSON
- **WHEN** Health runs with `--mode all --validation-gate strict,audit --use-prepared-receipts` and a selected project has no current prepared receipt
- **THEN** stdout contains `schema_id: architecture-health/v1`, the Health document retains the blocked-preflight diagnostics, and the process exits with the combined validation failure code

### Requirement: Health strict+audit gate rejects invalid unmatched-ignore severity
Before selecting unmatched-ignored-violations enforcement behavior, the Health strict+audit gate SHALL accept only the canonical `error`, `warn`, and `off` severity values.

#### Scenario: Typo in monolithic policy severity is rejected
- **WHEN** a monolithic policy sets `analysis.unmatched_ignored_violations` to an unsupported value such as `erorr` and Health runs with `--mode all --validation-gate strict,audit`
- **THEN** Health exits with the same invalid-policy code as combined Validate and does not pass the validation gate
