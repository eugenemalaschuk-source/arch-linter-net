# Tasks

## 1. Ownership correctness

- [x] 1.1 Remove the directory fast path and resolve compile ownership across all discovered projects using the existing evaluation cache; verify both linked-file variants with focused tests.
- [x] 1.2 Preserve unknown evaluation candidates and report unverifiable ownership without claiming a unique owner; verify with a partial-evaluation fixture.
- [x] 1.3 Restore the pre-PR source-assembly hint for the unambiguous directory-only fallback and verify the unrestored single-project scenario through live identity.

## 2. CI topology and validation

- [x] 2.1 Register the build-bound fixture in `TEST_E2E_FIXTURES` and `TEST_UNIT_FILTER`; verify shard-membership target passes.
- [x] 2.2 Update affected benchmark-counter expectations and run method-body/project-context/ownership suites, `make fmt`, relevant lints and OpenSpec validation.
- [x] 2.3 Synchronize the updated spec and archive the change; verify `openspec validate --all`.

## Workflow follow-up

- Push review fixes as new commits on the existing issue branch; do not rewrite shared history or merge the PR.
