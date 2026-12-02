## ADDED Requirements

### Requirement: Source file assembly ownership resolves exact and nearest path matches

The system SHALL use ordinal normalized-path matching, prefer a single exact ownership entry, and otherwise consider only the nearest segment-boundary ancestor; `.` represents the repository root.

#### Scenario: Exact file ownership overrides directory ownership

- **WHEN** a source file has one exact ownership entry and one or more ancestor entries
- **THEN** the exact entry's assembly owns the source file

#### Scenario: Nearest ancestor owns a file under nested project directories

- **WHEN** a source file has no exact ownership entry and multiple ancestor entries with different path depths
- **THEN** only entries at the longest matching ancestor path determine ownership

#### Scenario: Ancestor matching respects path segment boundaries

- **WHEN** an ownership path is `src/App` and a source file path begins with `src/App2/`
- **THEN** that ownership path does not match the source file

#### Scenario: Root-level ownership contains configured source files

- **WHEN** a source file has no exact match and an ownership entry is rooted at `.`
- **THEN** the root-level entry participates as an ancestor of that file

#### Scenario: Path matching is ordinal and case-sensitive

- **WHEN** a source file path differs from an ownership path only by character casing
- **THEN** the paths do not match

### Requirement: Ambiguous ownership remains unknown

Exact-path entry multiplicity and distinct assemblies at the nearest ancestor determine ambiguity; unresolved ownership SHALL remain unknown instead of selecting an arbitrary assembly.

#### Scenario: Multiple exact entries remain ambiguous for the same assembly

- **WHEN** more than one ownership entry exactly matches a source file, even if all entries name the same assembly
- **THEN** the source file has unknown assembly ownership

#### Scenario: Multiple exact entries for different assemblies remain ambiguous

- **WHEN** more than one ownership entry exactly matches a source file and the entries name different assemblies
- **THEN** the source file has unknown assembly ownership

#### Scenario: Same-assembly entries at the nearest ancestor resolve to that assembly

- **WHEN** the nearest matching ancestor has multiple ownership entries that all name the same assembly
- **THEN** that assembly owns the source file

#### Scenario: Different assemblies at the nearest ancestor remain ambiguous

- **WHEN** the nearest matching ancestor has entries naming multiple assemblies
- **THEN** the source file has unknown assembly ownership, regardless of entries at shorter ancestor paths
