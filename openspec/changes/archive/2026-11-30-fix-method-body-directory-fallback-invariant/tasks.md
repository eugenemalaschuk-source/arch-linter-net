# Tasks

## 1. Fallback invariant and coverage

- [x] 1.1 Require one nearest owner per matched file and a common owner across all files in the directory-only fallback; verify with a mixed owned+orphan regression.
- [x] 1.2 Add fast unit regressions with deterministic fake compile inventories for shared, linked, partial-evaluation and cold-session cases.
- [x] 1.3 Move linked/shared E2E fixtures to physically separate project directories and fix the five Qodana style findings.

## 2. Validation and synchronization

- [x] 2.1 Run focused unit/E2E suites, `make fmt`, `make lint`, `make public-api-check`, `openspec validate`.
- [x] 2.2 Synchronize the spec and archive the change.
- [x] 2.3 Update PR description with the measured cold-session evaluation count and corrected performance wording.

## Workflow follow-up

- Push new commits on the issue branch without rewriting history or merging.
