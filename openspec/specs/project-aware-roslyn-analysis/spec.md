# project-aware-roslyn-analysis Specification

## Purpose
Resolves accurate per-project Roslyn compilation context (real project/package/framework references, via an MSBuild design-time build) for method-body source analysis, with an explicit fallback and diagnostic when project-aware resolution isn't available.

## Requirements

### Requirement: Resolve project-aware compilation context via MSBuild design-time build
The system SHALL, for a discovered project (from `analysis.solution`/`analysis.projects`), run an MSBuild design-time build (without invoking the compiler) to resolve that project's real `Compile`-item source files and its fully resolved reference assembly paths (project references' build outputs, package references, and framework references for its actual target framework), without invoking `dotnet build` or `dotnet restore` itself. The evaluation SHALL use the configuration declared by `analysis.configuration` (default `Debug`) and a single target framework selected in this order: `analysis.target_framework`, the framework of the project's unique discovered build output, or the project's only declared framework. The selected framework SHALL be passed to MSBuild as a global property. When no single target framework can be determined, the system SHALL return a failure result naming the project and the reason instead of using an arbitrary evaluation result; directory containment SHALL NOT replace an indeterminate build context. The evaluation SHALL use an isolated MSBuild `CleanFile` manifest and SHALL NOT delete or rewrite an existing selected primary build output at any time. Every returned reference assembly path SHALL remain available after the resolver returns.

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

#### Scenario: Configuration-scoped compile items
- **WHEN** a policy sets `analysis.configuration: Release` and a project's `Compile` items differ between Debug and Release
- **THEN** the resolver evaluates the Release inventory and method-body ownership uses only that inventory

#### Scenario: Explicit target framework selection
- **WHEN** `analysis.target_framework` is set to a framework declared by the project
- **THEN** the resolver evaluates that framework's compile inventory and references only

#### Scenario: Multi-targeted project with a unique discovered output
- **WHEN** a multi-targeted project has exactly one discovered build output and `analysis.target_framework` is not set
- **THEN** the resolver evaluates the framework of that output and method-body ownership uses its compile inventory

#### Scenario: Multi-targeted project without a selected framework
- **WHEN** a project declares several target frameworks, `analysis.target_framework` is not set, and discovery has no unique build output
- **THEN** resolution fails with a diagnostic naming the project and the missing selection, and no source assembly is attributed

#### Scenario: Selected framework not declared by the project
- **WHEN** `analysis.target_framework` names a framework the project does not declare
- **THEN** resolution fails with a diagnostic naming the project and the requested framework, and no source assembly is attributed

### Requirement: Map matched source files to an owning discovered project
The system SHALL determine a method-body contract's owning discovered project from evaluated project `Compile` inventories whenever any inventory is available: exactly one distinct verified owner yields that owner; several verified owners, no verified owner, or a verified owner combined with an unevaluated potential owner yields no owner. Project-directory containment SHALL be used only when no evaluated compile inventory can be consulted for any candidate project, and physical location SHALL NOT be treated as proof of exclusive compile ownership. A directory fallback SHALL be valid only when every matched source file has exactly one nearest project and that project is the same for all matched files.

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
- **THEN** the existing nearest-ancestor directory containment rule applies only if every matched source file has exactly one nearest project and all files share that owner; otherwise the contract has no owner and a diagnostic explains the missing or ambiguous directory ownership

#### Scenario: Mixed owned and orphan sources without inventories
- **WHEN** no inventory can be evaluated, one matched file lies under a discovered project directory and another lies outside every discovered project directory
- **THEN** the contract has no owner and no source assembly is attributed to its method-body evidence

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
