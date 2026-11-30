# Spec Delta

## MODIFIED Requirements

### Requirement: Map matched source files to an owning discovered project
The system SHALL determine a method-body contract's owning discovered project from evaluated project `Compile` inventories whenever any inventory is available: exactly one distinct verified owner yields that owner; several verified owners, no verified owner, or a verified owner combined with an unevaluated potential owner yields no owner. Project-directory containment SHALL be used only when no evaluated compile inventory can be consulted for any candidate project, and physical location SHALL NOT be treated as proof of exclusive compile ownership.

#### Scenario: Single owning project
- **WHEN** all of a contract's matched source files are in the evaluated `Compile` inventory of exactly one discovered project and every candidate project was evaluated
- **THEN** that project is used as the sole candidate for project-aware resolution

#### Scenario: Same-directory projects with disjoint compile items
- **WHEN** several discovered projects share the source file's directory and only one evaluated inventory contains that source file
- **THEN** that project is the owner regardless of project order or directory-path ties

#### Scenario: Linked file physically inside another project's directory
- **WHEN** a matched source file physically lies in one project's directory but that project's evaluated inventory excludes it and exactly one other project's evaluated inventory links it
- **THEN** the including project is the owner and the physical directory is not used as ownership evidence

#### Scenario: Linked/shared source file
- **WHEN** a matched source file appears in the evaluated `Compile` inventories of two or more distinct discovered projects
- **THEN** the contract has no owner and no arbitrary assembly is attributed to its method-body evidence

#### Scenario: Partially unavailable compile inventories
- **WHEN** one candidate's evaluated inventory contains a source file but another candidate sharing that file could not be evaluated
- **THEN** the contract has no owner and the uncertainty is reported explicitly rather than claiming a unique owner

#### Scenario: Missing compile ownership
- **WHEN** all candidate projects were evaluated but none contains a matched source file
- **THEN** the contract has no owner and no arbitrary assembly is attributed to its method-body evidence

#### Scenario: No evaluated compile inventory available
- **WHEN** none of the candidate projects can be evaluated for their compile items
- **THEN** the existing single nearest-ancestor directory containment rule remains in effect and preserves the directory owner's source-assembly identity

#### Scenario: Matched files span multiple projects
- **WHEN** a contract's matched source files resolve to more than one distinct owning project
- **THEN** project-aware resolution is not attempted for that contract; the existing fallback compilation is used

#### Scenario: No owning project found
- **WHEN** a contract's matched source files resolve to zero owning projects
- **THEN** project-aware resolution is not attempted for that contract; the existing fallback compilation is used

### Requirement: Explicit diagnostics distinguish project-aware from fallback analysis
The system SHALL emit a Configuration diagnostic naming the project and the failure reason whenever project discovery is configured but project-aware resolution could not be used for a method-body contract check, so ambiguity is visible rather than silently degrading to the fallback compilation.

#### Scenario: Fallback diagnostic on resolution failure
- **WHEN** project discovery is configured and the owning project's design-time build fails
- **THEN** a Configuration diagnostic is produced naming the project and the failure reason, and the contract's check falls back to the existing lightweight compilation

#### Scenario: Fallback diagnostic on ambiguous or missing compile ownership
- **WHEN** project discovery is configured and evaluated compile inventories yield several owners or no owner for a contract's source files
- **THEN** a Configuration diagnostic is produced stating that compile ownership is ambiguous or missing, and the contract's check falls back without attributing an arbitrary source assembly

#### Scenario: Fallback diagnostic on unverifiable compile ownership
- **WHEN** a verified owner exists but at least one other candidate project's compile inventory could not be evaluated
- **THEN** a Configuration diagnostic is produced stating that compile ownership cannot be verified, and no unique source assembly is attributed

#### Scenario: No diagnostic when discovery is not configured
- **WHEN** `analysis.solution` and `analysis.projects` are both unset
- **THEN** no project-aware fallback diagnostic is produced; behavior matches the pre-existing lightweight-only analysis exactly

#### Scenario: No diagnostic on successful project-aware resolution
- **WHEN** project-aware resolution succeeds for a contract's owning project
- **THEN** no fallback diagnostic is produced for that contract
