# Tasks

## 1. Mixed-source baseline and regression fixture

- [x] 1.1 Add a CLI SARIF fixture that composes native, imported, canonical-annotation, and applicability findings; vary finding count and distinct rule count independently, cover repeated and all-distinct IDs, and verify rule/result relationships, collision policy, namespaces, result order, and rule properties.
- [x] 1.2 Capture the pre-change baseline on the current implementation revision using the fixture; record the exact input/environment, deterministic legacy scan-work model, targeted phase share, allocation/retained-memory observations, expected local effect, phase-share bound, and issue-specific success/kill criteria in an issue evidence artifact. Mark unavailable measurements explicitly.

## 2. Indexed composition and comparison evidence

- [x] 2.1 Implement a shared per-run ordinal SARIF rule registry across imported, annotation, and applicability composition, then sort the final rule table once and remap emitted `ruleIndex` values; verify the focused mixed-source regression fixture passes.
- [x] 2.2 Rerun the same workload matrix on the indexed implementation and update the evidence artifact with actual-versus-expected work, renderer timing, allocation/retained-memory observations, canonical output parity, and any material variance.

## 3. Integration validation

- [x] 3.1 Run the focused and full CLI test project, `make fmt`, `make lint-architecture`, `make public-api-check`, and OpenSpec validation; inspect the final diff for unrelated files and confirm the documented output contract matches implementation.

## Workflow follow-up

- Archive this change after implementation and tests are complete, then run `openspec validate --all` and inspect the synchronized SARIF spec.
