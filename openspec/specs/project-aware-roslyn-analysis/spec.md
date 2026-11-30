# project-aware-roslyn-analysis Specification

## Purpose
Resolves accurate per-project Roslyn compilation context (real project/package/framework references, via an MSBuild design-time build) for method-body source analysis, with an explicit fallback and diagnostic when project-aware resolution isn't available.

## Requirements

### Requirement: Resolve project-aware compilation context via MSBuild design-time build
The system SHALL, for a discovered project (from `analysis.solution`/`analysis.projects`), run an MSBuild design-time build (without invoking the compiler) to resolve that project's real `Compile`-item source files and its fully resolved reference assembly paths (project references' build outputs, package references, and framework references for its actual target framework), without invoking `dotnet build` or `dotnet restore` itself. The evaluation SHALL use an isolated MSBuild `CleanFile` manifest and SHALL NOT delete or rewrite an existing selected primary build output at any time. Every returned reference assembly path SHALL remain available after the resolver returns.

#### Scenario: Successful design-time build
- **WHEN** a discovered project has already been restored (its assets file is present) and its MSBuild design-time build succeeds
- **THEN** the resolver returns that project's resolved source file paths and resolved reference assembly paths

#### Scenario: Design-time build preserves existing primary outputs
- **WHEN** project-aware analysis evaluates an already-built selected project
- **THEN** its assembly, PDB, and other primary outputs remain present and unchanged by that evaluation

#### Scenario: Design-time build is safe for concurrent primary-output readers
- **WHEN** project-aware analysis evaluates an already-built selected project while another process reads its assembly and PDB
- **THEN** the reader can continuously access the original bytes without observing a missing, partial, or changed primary output

#### Scenario: Design-time build leaves unrelated outputs alone
- **WHEN** an unrelated file below the project's output directory changes while project-aware analysis evaluates the project
- **THEN** the evaluation does not restore or otherwise overwrite that unrelated file

#### Scenario: Returned project-reference path remains consumable
- **WHEN** project-aware resolution returns a reference assembly for a project reference
- **THEN** that path exists after `Resolve()` returns and can be loaded into the subsequent Roslyn compilation

#### Scenario: Design-time build fails due to missing restore
- **WHEN** a discovered project has not been restored and its design-time build fails as a result
- **THEN** the resolver returns a failure result naming the project and the failure reason, instead of throwing

#### Scenario: Design-time build fails for other MSBuild reasons
- **WHEN** a discovered project's design-time build fails for a reason other than missing restore (e.g. invalid project XML, missing SDK)
- **THEN** the resolver returns a failure result naming the project and the failure reason, instead of throwing

#### Scenario: Resolution is not attempted without project discovery
- **WHEN** `analysis.solution` and `analysis.projects` are both unset
- **THEN** the resolver is never invoked and no MSBuild evaluation occurs

### Requirement: Map matched source files to an owning discovered project
The system SHALL determine a method-body contract's owning discovered project from evaluated project `Compile` inventories when those inventories are available: exactly one distinct owning project yields that owner; several distinct owners, or none, yield no owner. Project-directory containment SHALL be used only when no evaluated compile inventory can be consulted for the candidate projects, and equal-specificity directory ties SHALL NOT select a first project arbitrarily.

#### Scenario: Single owning project
- **WHEN** all of a contract's matched source files are in the evaluated `Compile` inventory of exactly one discovered project
- **THEN** that project is used as the sole candidate for project-aware resolution

#### Scenario: Same-directory projects with disjoint compile items
- **WHEN** several discovered projects share the source file's directory and only one evaluated inventory contains that source file
- **THEN** that project is the owner regardless of project order or directory-path ties

#### Scenario: Linked/shared source file
- **WHEN** a matched source file appears in the evaluated `Compile` inventories of two or more distinct discovered projects
- **THEN** the contract has no owner and no arbitrary assembly is attributed to its method-body evidence

#### Scenario: Missing compile ownership
- **WHEN** evaluated compile inventories are available but none contains a matched source file
- **THEN** the contract has no owner and no arbitrary assembly is attributed to its method-body evidence

#### Scenario: No evaluated compile inventory available
- **WHEN** none of the candidate projects can be evaluated for their compile items
- **THEN** the existing single nearest-ancestor directory containment rule remains in effect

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

#### Scenario: No diagnostic when discovery is not configured
- **WHEN** `analysis.solution` and `analysis.projects` are both unset
- **THEN** no project-aware fallback diagnostic is produced; behavior matches the pre-existing lightweight-only analysis exactly

#### Scenario: No diagnostic on successful project-aware resolution
- **WHEN** project-aware resolution succeeds for a contract's owning project
- **THEN** no fallback diagnostic is produced for that contract
