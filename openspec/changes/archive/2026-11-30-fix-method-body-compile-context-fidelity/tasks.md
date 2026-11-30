# Tasks

## 1. Build-context fidelity

- [x] 1.1 Pass `analysis.configuration` and the selected target framework into MSBuild; verify with a fake-resolver unit test and a real conditional-Compile fixture.
- [x] 1.2 Treat indeterminate target frameworks as `Unknown` without directory fallback; verify with a multi-target unit regression.

## 2. Validation and synchronization

- [x] 2.1 Run focused unit/E2E suites, `make fmt`, `make lint`, `make public-api-check`, `openspec validate`.
- [x] 2.2 Synchronize the spec and archive the change.
- [x] 2.3 Update PR description with the configuration/TFM guarantee and reply to the new review comment.

## Workflow follow-up

- Push new commits on the issue branch without rewriting history or merging.
