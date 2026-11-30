# Design

## Context

PR #1174 introduced compile-inventory ownership but kept a directory fast path, skipped failed evaluations, and deferred the source-assembly hint until after MSBuild resolution. Review identified those as correctness/identity regressions. See the change proposal for motivation.

## Goals / Non-Goals

**Goals:**

- Make evaluated compile ownership authoritative whenever any project can be evaluated, including linked files that physically live in another project's directory.
- Represent each candidate project as `Owner`, `NotOwner`, or `Unknown` and refuse uniqueness when an `Unknown` candidate remains.
- Preserve the exact pre-PR identity for the one case where directory fallback is still allowed.

**Non-Goals:**

- Changing namespace selection, ignore/baseline matching rules, payloads, or public API.
- Reworking the separate source-file-fact index or introducing a new cross-session index.

## Decisions

### 1. Always consult cached compile inventories when any exists

`ResolveCompileOwner` resolves every discovered project through the existing `ProjectContextKey -> Lazy<ArchitectureProjectRoslynResolution>` cache and uses `SourceFilePaths` as the authority. Repeated contracts reuse the same cached evaluations, so no per-contract repeated builds are introduced. Directory containment is consulted only when every evaluation failed; it is a compatibility fallback, never proof of exclusivity.

### 2. Three-valued project evidence

Each candidate gets a set of normalized compile paths (`Owner`/`NotOwner` by membership) or `null` (`Unknown` when evaluation failed). Positive membership plus any `Unknown` candidate is not unique ownership and yields an explicit diagnostic. All `Unknown` is the legacy directory-only fallback.

### 3. Restore legacy identity on directory-only fallback

The source-assembly hint is captured from the resolved owner before MSBuild evaluation, as on the base commit, and remains set when that evaluation fails. Compile-inventory ambiguity still leaves no hint. Reference paths are used only when evaluation succeeds.

### 4. CI bucket registration

The build-subprocess fixture is added to both `TEST_E2E_FIXTURES` and the negated `TEST_UNIT_FILTER` in `make/test.mk`, matching repository topology rules.

## Risks / Trade-offs

- [Every method-body preparation now evaluates all discovered projects] → Accepted for correctness; evaluations are session-cached and only discovered projects are considered. Benchmark counters are updated accordingly.
- [A failed evaluation now blocks uniqueness] → Intentional fail-closed behavior; unrelated single-project unrestored fallback still works via the all-unknown directory rule.

## Migration Plan

None. This is a follow-up correction to an unreleased PR.

## Open Questions

None.
