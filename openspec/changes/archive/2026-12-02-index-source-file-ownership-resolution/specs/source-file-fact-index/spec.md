## ADDED Requirements

### Requirement: Source file assembly ownership resolves exact and longest ancestor matches

The system SHALL use ordinal normalized-path matching, prefer a single exact ownership entry, and otherwise consider all matching segment-boundary ancestors whose normalized path strings have the greatest length; `.` represents the repository root. Equal-length ancestors participate together even when they have different path depths.

#### Scenario: Exact file ownership overrides directory ownership

- **WHEN** a source file has one exact ownership entry and one or more ancestor entries
- **THEN** the exact entry's assembly owns the source file

#### Scenario: Longest ancestor owns a file under nested project directories

- **WHEN** a source file has no exact ownership entry and multiple ancestor entries with different path depths
- **THEN** only entries at the longest matching ancestor path determine ownership

#### Scenario: Root and one-character nested roots tie by normalized path length

- **WHEN** ownership entries `.` and `a` both contain source file `a/Example.cs`
- **THEN** both entries participate in ownership resolution because their normalized path strings have equal length

#### Scenario: Discovered project roots retain historical trailing-space normalization

- **WHEN** a discovered project path is `src/App /Project.csproj` and its source file path is `src/App /Owned.cs`
- **THEN** the ownership key retains the baseline value `src/App` and does not own the file under `src/App `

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

Exact-path entry multiplicity and distinct assemblies among the longest matching ancestor paths determine ambiguity; unresolved ownership SHALL remain unknown instead of selecting an arbitrary assembly.

#### Scenario: Multiple exact entries remain ambiguous for the same assembly

- **WHEN** more than one ownership entry exactly matches a source file, even if all entries name the same assembly
- **THEN** the source file has unknown assembly ownership

#### Scenario: Multiple exact entries for different assemblies remain ambiguous

- **WHEN** more than one ownership entry exactly matches a source file and the entries name different assemblies
- **THEN** the source file has unknown assembly ownership

#### Scenario: Same-assembly entries among longest ancestors resolve to that assembly

- **WHEN** all ownership entries among the longest matching ancestor paths name the same assembly
- **THEN** that assembly owns the source file

#### Scenario: Different assemblies at equally longest ancestors remain ambiguous

- **WHEN** equally longest matching ancestor paths, including `.` and a one-character segment path, name different assemblies
- **THEN** the source file has unknown assembly ownership
