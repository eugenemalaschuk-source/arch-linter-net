# Tasks

## 1. Same-snapshot enforcement and shared exit semantics

- [x] 1.1 Retain each mode's enforcement-ready unmatched-ignore evidence and pre-enforcement pass state, then derive a gate-only outcome with recomputed completion and applicability; verify the existing focused Health gate tests still pass.
- [x] 1.2 Move combined validation exit-code precedence into `ArchLinterNet.Cli.Abstractions`, call it from Health and Validate, and verify the CLI architecture boundary lint passes.

## 2. Stale-ignore regression coverage

- [x] 2.1 Add strict and audit stale-ignore CLI cases proving Health gate exit parity with combined Validate both with and without `--change-snapshot`, while canonical Health JSON remains unchanged; run the focused test cases and CLI test project.

## Workflow follow-up

- Archive this completed change, run `openspec validate --all`, inspect the synchronized main spec and archive, then format and run the remaining risk-appropriate local checks.
