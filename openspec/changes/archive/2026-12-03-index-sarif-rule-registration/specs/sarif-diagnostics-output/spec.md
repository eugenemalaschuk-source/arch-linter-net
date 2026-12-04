# Spec Delta

## MODIFIED Requirements

### Requirement: SARIF output is deterministically ordered
The SARIF formatter SHALL order `results` by contract ID, then source identifier, then forbidden namespace, and SHALL order `tool.driver.rules` alphabetically by rule ID. When a result carries `ruleIndex`, the final rule at that index SHALL have an ID equal to the result's `ruleId`.

#### Scenario: Stable ordering across repeated runs
- **WHEN** the same validation outcome is formatted as SARIF twice
- **THEN** both outputs are byte-identical

#### Scenario: Mixed violation kinds are ordered together
- **WHEN** the validation outcome contains a mix of dependency, external-dependency, and cycle diagnostics
- **THEN** the SARIF `results` array is sorted by `(ruleId, sourceIdentifier, category)` regardless of diagnostic kind

#### Scenario: Composed rule indices remain valid after final ordering
- **WHEN** a validation report composes native, applicability, imported, and canonical-annotation diagnostics and orders its rule table
- **THEN** every result with a `ruleIndex` resolves to the rule whose ID matches that result's `ruleId`
- **AND** result order and diagnostic properties are preserved
