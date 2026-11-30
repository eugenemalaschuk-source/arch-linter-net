# Authorized bypass evidence — Qodana gate vs. Sonar S8707 fix (2026-11-30)

This record prepares the maintainer action required to land the SonarCloud S8707 fix in PR [#1175](https://github.com/eugenemalaschuk-source/arch-linter-net/pull/1175). No merge, ruleset edit, gate weakening, or suppression is performed by this preparation.

## Why a bypass is required

The trusted Qodana publisher treats every file in `PROTECTED_SCAN_PATHS` (`tools/scripts/qodana_gate.py` among them) as a scan-policy input. A PR that changes such a file cannot be assessed by the scan it modifies, so the publisher correctly fails closed with `UNASSESSABLE` and the `qodana` check is red. The fix for `pythonsecurity:S8707` necessarily changes that file: the vulnerable CLI-path-to-`read_bytes()` sink lives there. Moving the fix elsewhere, adding `NOSONAR`, excluding the file, or weakening the gate would manufacture a clean baseline and is not acceptable.

`docs/internal/qodana-community-adoption.md` prescribes the legitimate route: separate trusted review, then merge with an authorized ruleset bypass.

## Exact facts at preparation time

| Item | Value |
| --- | --- |
| PR | #1175, head `e7fda908063673fd12880769d1190223fc9e230c`, base `main` `fe651770fdca1195b253f167620f8b9ad9415ad3` |
| CI checks | 52 `SUCCESS`, 1 `FAILURE` (`qodana`: "Qodana scanner policy changed in this PR"), 0 other failures |
| Publisher evidence | [run 46386916238](https://github.com/eugenemalaschuk-source/arch-linter-net/actions/runs/46386916238), issue comment `7274142622` |
| Changed protected path | `tools/scripts/qodana_gate.py` only |
| Main before fix | Sonar gate `ERROR`, `new_security_rating = 3 (C)`, issue `AaHgvLOYH6_68wC1--SA`, `pythonsecurity:S8707`, line 1101 |
| PR after fix | Sonar gate `OK`, `new_security_rating = 1 (A)`, `new_coverage = 100.0%`, 0 PR vulnerabilities |
| Local validation | `pytest tests/qodana/test_qodana_gate.py -q`: 32 passed, 28 subtests passed; `make lint`: passed |

## Bypass authority already exists (no ruleset edit needed)

The active branch ruleset `Main` (id `18790669`) has bypass actor `{ actor_id: 5, actor_type: RepositoryRole, bypass_mode: pull_request }`, i.e. repository admins may bypass pull-request checks. The acting account `eugenemalaschuk-source` has `admin` permission. Therefore the maintainer does **not** need to add a bypass actor or change ruleset configuration; only the one-time UI decision to use the existing bypass is required.

Read-only verification:

```bash
gh api repos/eugenemalaschuk-source/arch-linter-net/rulesets/18790669 --jq '.bypass_actors'
gh api repos/eugenemalaschuk-source/arch-linter-net/collaborators/eugenemalaschuk-source/permission --jq .permission
gh pr checks 1175 --json name,state
curl -s "https://sonarcloud.io/api/qualitygates/project_status?projectKey=eugenemalaschuk-source_arch-linter-net&pullRequest=1175"
curl -s "https://sonarcloud.io/api/issues/search?componentKeys=eugenemalaschuk-source_arch-linter-net&pullRequest=1175&types=VULNERABILITY&ps=100"
```

## Maintainer steps

1. Review the single production change: `--build-baseline` no longer accepts a path; bounded SARIF is read from stdin. Confirm no gate/profile/exclusion was weakened and the protected path change is exactly this fix.
2. Confirm the Sonar evidence above (`Quality Gate OK`, 0 vulnerabilities) and that no CI failure other than `qodana` remains.
3. In GitHub PR #1175, merge through the admin "bypass rules" option. Do not edit the ruleset, do not disable required checks, and do not merge any other PR as part of this action.
4. After merge, recheck main:

```bash
curl -s "https://sonarcloud.io/api/qualitygates/project_status?projectKey=eugenemalaschuk-source_arch-linter-net&branch=main"
curl -s "https://sonarcloud.io/api/issues/search?componentKeys=eugenemalaschuk-source_arch-linter-net&branch=main&statuses=OPEN,CONFIRMED,REOPENED&types=VULNERABILITY&ps=100"
gh run list --branch main --limit 5
```

Expected: `AaHgvLOYH6_68wC1--SA` is resolved/closed and main's Sonar gate returns `OK`.

## Scope limits

- This preparation does not authorize merging and does not merge anything.
- Main's `Publish trusted Qodana verdict` check has a separate, pre-existing finding set (latest run reported 5 new blocking findings). That debt is unrelated to this Sonar fix and is not addressed here.
- PR [#1174](https://github.com/eugenemalaschuk-source/arch-linter-net/pull/1174) (issue #1162) is independent and must be reviewed/merged on its own merits.
