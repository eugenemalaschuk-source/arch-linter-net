# Tasks

## 1. Establish the current ownership baseline

- [x] 1.1 Add optional ownership work observations and a reproducible fixture with independently scaled project entries (`P = 2/8/24`) and source files (`F = 8/32/96`); verify current no-exact-match work is `2FP` entry examinations and record the pinned revision, phase timing/share, allocation, retained-memory status, and expected-effect gate before replacing the resolver.

## 2. Index ownership and preserve its behavior

- [x] 2.1 Build the ordinal exact-path/nearest-ancestor index once per lazy traversal, hoist normalized source-root preparation, check exact paths before per-root directory caching, and skip generated files before ownership lookup; verify the focused traversal and generated-input tests.
- [x] 2.2 Add exact-path, duplicate-multiplicity, longest-ancestor, root, segment-boundary, case, and independent `P`/`F` scale assertions; rerun the same measurements, verify canonical ownership/output parity, and update the #1123 evidence ledger with timing, per-file allocations, retained index memory, and limitations.

## 3. Validate integration

- [x] 3.1 Run focused Core ownership tests, format changed C# files, validate the OpenSpec change, and run relevant architecture/public-API checks; inspect the final diff for unrelated files.

## Workflow follow-up

- Archive this change after implementation and measurement evidence are complete.
- Run `openspec validate --all` and inspect the synchronized main spec and archive.
