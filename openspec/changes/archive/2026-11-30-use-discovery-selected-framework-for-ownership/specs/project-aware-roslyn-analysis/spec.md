# Spec Delta

## MODIFIED Requirements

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
