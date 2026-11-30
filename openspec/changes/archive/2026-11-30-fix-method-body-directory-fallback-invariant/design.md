# Design

## Context

Second PR #1174 review identified a false-attribution path in the directory-only fallback: one matched file could establish a single owner while another orphan file outside all project directories was ignored. See proposal.md for motivation.

## Goals / Non-Goals

**Goals:** enforce both directory-fallback invariants (one nearest owner per file, same owner for all files); cover the algorithm with fast unit tests; make linked/shared E2E regressions use physically separate project directories.

**Non-Goals:** change compile-inventory ownership, public API, policy, or CI topology.

## Decisions

- Track an `unverifiable` flag in the directory pass when any matched file has zero or multiple nearest projects, and require a single distinct owner path plus a clean flag for the fallback.
- Add an optional internal `IArchitectureProjectRoslynContextResolver` seam to the preparation cache so deterministic fake inventories cover every ownership branch without MSBuild subprocesses; production still uses the real resolver.
- Keep the build-bound fixture for end-to-end evidence but place linked/shared projects in physically separate `Runtime/` and `Editor/` directories.
- Cold-session work is measured by deterministic evaluation counts (10 discovered projects → 10 evaluations, then cached), not by unlabelled wall-clock claims.

## Risks / Trade-offs

- [Fake resolver seam widens an internal constructor] → Internal-only, no public API or snapshot impact.
- [More evaluations in cold session] → Accepted for correctness; cached for the rest of the session and documented in the PR.

## Migration Plan

None; unreleased follow-up to PR #1174.

## Open Questions

None.
