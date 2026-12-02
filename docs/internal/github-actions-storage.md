# GitHub Actions storage budget and monitoring

## Verified billing and ownership

Verified in the signed-in GitHub Billing UI on 2026-12-02:

- The account is on GitHub Free ($0/month).
- For November 1–30, 2026, the Actions usage view showed `Actions storage` at 1,538.95 GB-hours, $0.52 gross and $0 billed. The December 1–31 usage view showed $7.36 gross metered use and $7.36 included usage when inspected; these are usage-meter values, not an invoice.
- The Packages tab showed 0 GB storage used out of 0.5 GB included and 0 GB transfer used out of 1 GB included. All four profile packages—`ArchLinterNet.Cli`, `ArchLinterNet.Testing`, `ArchLinterNet.Core`, and `ArchLinterNet.CEL`—showed **public** visibility. No visibility change is needed.
- `gh repo list eugenemalaschuk-source --limit 1000` returned this repository as the only owned repository. The artifact API snapshots below are repository-scoped and should not be confused with the account billing meter.

The account can show $0 billed while artifact storage is above its included allowance: Actions storage accrues over time, and public package usage is free. Deleting current artifacts reduces current and future storage accrual; it does not reverse previously accrued usage.

### Reproducible manual checks

1. Open **GitHub account Settings → Billing & licensing → Usage**. Select the relevant billing period, inspect Actions and Packages separately, and record SKU, gross usage, included usage, and billed amount. Compare the Actions storage line; do not infer storage from runner-minute charges.
1. Open the account **Packages** tab and inspect each package's settings page. Confirm the four package identities above each say `This package is currently public`; do not change visibility as part of this remediation.
1. For the live repository artifact snapshot, run `gh api --paginate repos/eugenemalaschuk-source/arch-linter-net/actions/artifacts?per_page=100` and sum `size_in_bytes` only where `expired` is false. Use each artifact's `workflow_run.id` to verify its producer run status before any manual deletion. The repository's scheduled/manual inventory workflow reports the same current non-expired byte total without mutation.

References: [GitHub Actions limits](https://docs.github.com/en/actions/reference/limits), [GitHub Actions billing](https://docs.github.com/en/billing/concepts/product-billing/github-actions), [GitHub Packages billing](https://docs.github.com/en/billing/concepts/product-billing/github-packages), and [viewing product usage](https://docs.github.com/en/billing/how-tos/products/view-productlicense-use).

## Retention and preservation policy

| Evidence | Retention | Consumer and recovery |
| --- | ---: | --- |
| PR CI coverage, Checkpoint B, and architecture report artifacts | 1 day | Same-run consumers and the completed-CI publisher; if unavailable or expired, rerun the complete CI workflow. Consumers remain fail-closed and never use another run's evidence. |
| Main Quality coverage evidence | 1 day (existing) | Coverage inventory and Sonar jobs in the same workflow run. |
| Qodana evidence | 2 days | Exact-run default-branch publisher; if unavailable or expired, the required Qodana result remains failed/unassessable and the PR scan must be rerun. |
| Release candidate, package, provenance, and audit evidence | Existing policy, unchanged | Release validation and publication; retained under release workflow rules. |
| Private Git-parser fuzzing bundle | 14 days (existing) | Security triage; remains encrypted and only the encrypted artifact is retained. |
| OpenSSF Scorecard results | 5 days (existing) | Code-scanning import and review. |
| Package publication cleanup | Five complete builds (existing) | `main-packages.yml`; package smoke and retention logic remain unchanged. |

The inventory workflow is weekly and manually dispatched. Its token has `actions: read` and `contents: read`; a 400 MiB threshold emits a warning only. The workflow does not upload an inventory artifact, delete artifacts, or run for pull requests.

## Measured repository footprint

The issue-evidence inventory and the cleanup measurements below are GitHub Actions artifact API snapshots. Sizes sum `size_in_bytes` for non-expired repository artifacts and are shown in MiB (1 MiB = 1,048,576 bytes); these are not account billing invoices.

| Workflow group | Historical live artifacts at 2026-12-02 09:44 UTC | Historical size | Live artifacts after cleanup at 2026-12-02 10:29 UTC | Size after cleanup |
| --- | ---: | ---: | ---: | ---: |
| CI | 1,953 | 1,304.55 MiB | 52 | 32.45 MiB |
| Qodana Community | 56 | 166.45 MiB | 24 | 67.94 MiB |
| Main Quality | 0 active; its cited issue run had 4 artifacts | 0 active; cited run was ~32.5 MB with 1-day retention | 0 | 0 MiB |
| Release NuGet packages and docs | 203 | 49.01 MiB | 203 | 49.01 MiB |
| OpenSSF Scorecard | 12 | 0.21 MiB | 12 | 0.21 MiB |
| Other/unclassified historical workflows | 785 | 3.86 MiB | 785 | 3.86 MiB |
| **Total** | **3,009** | **1,524.08 MiB** | **1,076** | **153.48 MiB** |

For an immediate before/after comparison around the targeted cleanup, the live repository inventory measured **2,928 artifacts / 1,471.96 MiB at 2026-12-02 10:21:34 UTC** and **1,076 artifacts / 153.48 MiB at 2026-12-02 10:29:25 UTC**. The measured reduction was **1,318.48 MiB**. GitHub accepted deletion requests for 1,853 exact artifact IDs totaling 1,318.49 MiB; one request was retried individually and returned HTTP 204. A small byte/count difference between requested and net inventory reflects concurrent expiry or artifact activity between snapshots.

The final cleanup allowlist contained only completed producer runs with one uniquely matched completed publisher within two minutes: CI artifacts older than 24 hours named `dotnet-coverage-*`, `checkpoint-b-pr-*`, or `architecture-*`, and Qodana evidence older than 48 hours named `qodana-evidence-*`. Four ambiguous publisher groups and 724 candidate-name artifacts whose workflow was outside the latest 1,000 indexed runs were preserved. No incomplete producer, unmatched publisher, release, security, Scorecard, package, or other workflow artifact was deleted.

| Measurement | Live artifacts | Stored size | Timestamp |
| --- | ---: | ---: | --- |
| Immediately before targeted cleanup | 2,928 | 1,471.96 MiB | 2026-12-02 10:21:34 UTC |
| After targeted cleanup | 1,076 | 153.48 MiB | 2026-12-02 10:29:25 UTC |

The account Packages view remained 0 GB used / 0.5 GB included with 0 GB transfer / 1 GB included, and all four NuGet packages remained public. The issue's cited Main Quality run had four ~32.5 MB coverage artifacts with one-day retention; none were active in the final inventory, consistent with the existing TTL.
