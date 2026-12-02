# GitHub Actions storage budget and monitoring

## Billing, ownership, and alerts

Verified in the signed-in GitHub Billing UI on 2026-12-02:

- The personal account is on GitHub Free ($0/month). The November 1–30, 2026 usage view showed 1,538.95 GB-hours of Actions storage at account level ($0.52 gross, $0 billed). With **Group by → Repositories**, `eugenemalaschuk-source/arch-linter-net` showed 1,166.94 GB-hours of Actions storage ($0.39 gross, $0 billed). For December 1–2, the same repository view showed 71.13 GB-hours ($0.02 gross, $0 billed); December is an incomplete period. These are accrued usage-meter values, not invoices.
- The repository-specific `Actions storage` line item confirms that this repository contributed Actions storage usage. The separate artifact inventory measured 1,471.96 MiB before cleanup and 153.48 MiB after cleanup. The report showed no repository `Packages storage` line item; the account Packages view separately showed no storage or transfer used. Do not equate gross meter values with billed charges or current artifact bytes.
- The account Packages tab showed 0 GB storage used out of 0.5 GB included and 0 GB transfer used out of 1 GB included. All four profile packages—`ArchLinterNet.Cli`, `ArchLinterNet.Testing`, `ArchLinterNet.Core`, and `ArchLinterNet.CEL`—showed **public** visibility. No visibility change is needed.
- GitHub account **Budgets and alerts** showed **Included usage alerts: On** when checked. The requested 90% and 100% included-usage email alerts were already enabled; no account setting change was needed.

The billing UI's repository grouping provides repository-level Actions storage attribution; the inventory below measures current non-expired artifact bytes. They are different measurements: GB-hours accrue over the billing period, and deleting current artifacts stops future accrual but does not reverse prior usage.

### Reproducible manual checks

1. Open **GitHub account Settings → Billing & licensing → Usage**. Select the relevant period, choose **Group by → Repositories**, expand the repository row, and record each product/SKU, gross usage, and billed amount. Inspect Packages separately. Do not infer repository storage usage from runner-minute charges or from the artifact API total.

1. Open the account **Packages** tab and inspect each package's settings page. Confirm the four package identities above each say `This package is currently public`; do not change visibility as part of storage remediation.

1. Run the read-only inventory workflow manually, or produce a local ID-level snapshot in Git Bash:

   ```bash
   GITHUB_REPOSITORY=eugenemalaschuk-source/arch-linter-net \
   GITHUB_TOKEN="$(gh auth token)" \
   python3 tools/scripts/actions_storage_inventory.py --json \
     > actions-artifact-inventory-$(date -u +%Y%m%dT%H%M%SZ).json
   ```

   The JSON contains the stable total and each artifact's ID, name, size, expiry/creation time, producer run ID, branch, and head SHA. The script writes only to stdout; shell redirection creates the local manifest. Do not put the token in the manifest or commit it.

References: [GitHub Actions limits](https://docs.github.com/en/actions/reference/limits), [GitHub Actions billing](https://docs.github.com/en/billing/concepts/product-billing/github-actions), [GitHub Packages billing](https://docs.github.com/en/billing/concepts/product-billing/github-packages), [viewing product usage](https://docs.github.com/en/billing/how-tos/products/view-productlicense-use), and [billing budgets and alerts](https://docs.github.com/en/billing/how-tos/set-up-budgets).

## Retention and preservation policy

| Evidence | Retention | Consumer and recovery |
| --- | ---: | --- |
| PR CI coverage, Checkpoint B, and transient architecture-report artifacts | 1 day | Same-run consumers. Preserve while the PR remains open; otherwise remove only after same-run consumers and required publishers have completed. If required evidence is unavailable before merge, run complete CI again for the exact PR head. |
| `architecture-health` and `architecture-health-badge-v1` | 90 days | The trusted publisher on `push` to `main` consumes the exact merged PR's Architecture Coverage run. If that PR is still open and evidence is missing, a new full CI run on the exact head can regenerate it. If publication fails transiently, rerun the same publisher run only while the source evidence is present and `main` still has the expected SHA. Missing, expired, or mismatched evidence fails closed; use a new reviewed PR cycle to produce fresh evidence. Never reuse another run's artifact. |
| Main Quality coverage evidence | 1 day (existing) | Coverage inventory and Sonar jobs in the same workflow run. |
| Qodana evidence | 2 days | Exact-run default-branch publisher; if unavailable or expired, the required Qodana result remains failed/unassessable and the PR scan must be rerun. |
| Release candidate, package, provenance, and audit evidence | Existing policy, unchanged | Release validation and publication; retained under release workflow rules. |
| Private Git-parser fuzzing bundle | 14 days (existing) | Security triage; remains encrypted and only the encrypted artifact is retained. |
| OpenSSF Scorecard results | 5 days (existing) | Code-scanning import and review. |
| Package publication cleanup | Five complete builds (existing) | `main-packages.yml`; package smoke and retention logic remain unchanged. |

The inventory workflow runs every three hours and can also be dispatched manually. Its token has only `actions: read` and `contents: read`. It emits a notice at 300 MiB and a warning at 400 MiB; neither threshold gates pull-request CI. Pagination must produce two consecutive identical complete snapshots within three attempts. Incomplete or unstable collection reports an error instead of a partial total. The workflow does not upload or delete artifacts and has no pull-request trigger.

## Manual cleanup procedure

Artifact deletion is a separate, manual action. Before any deletion:

1. Generate and retain the complete JSON manifest above. Record its generation time and repository.
1. Select candidates only from this explicit transient-name allowlist: `dotnet-coverage-core-1`, `dotnet-coverage-core-2`, `dotnet-coverage-other`, `checkpoint-b-pr-candidate`, `checkpoint-b-pr-windows-x64-*`, `checkpoint-b-pr-macos-arm64-*`, `checkpoint-b-pr-platform-windows-x64`, `checkpoint-b-pr-platform-macos-arm64`, `architecture-candidate-v1`, `architecture-ci-dag-v1`, `architecture-strict`, `architecture-audit`, `architecture-coverage-report`, `architecture-health-analysis-profile`, `architecture-change`, `architecture-pr-report-v1`, and `qodana-evidence-*`. Prefix entries are limited to the exact matrix/run-specific names emitted by the current workflows. Do not use a broad `architecture-*` pattern.
1. Require a completed successful producer run and validate each artifact's `workflow_run_id`, branch, and head SHA against GitHub's run metadata. For merged PR artifacts, also verify that the trusted post-merge publisher completed successfully for that exact source run and merge SHA. Preserve every artifact from an open PR and every artifact with missing, ambiguous, or mismatched provenance. Keep `architecture-health` and `architecture-health-badge-v1` out of the deletion allowlist under all circumstances; allow them to expire naturally.
1. Review the exact artifact IDs and sizes to be deleted, then record each requested ID and GitHub's deletion response alongside the pre-deletion manifest. Do not delete on the basis of names, aggregate counts, or age alone.

No scheduled or pull-request workflow has artifact deletion permission. Package visibility, package cleanup policy, release artifacts, fuzzing evidence, Scorecard results, and ambiguous producer/publisher groups remain outside this procedure.

## Measured repository footprint

The inventory and cleanup measurements below are repository-scoped GitHub Actions artifact API snapshots. Sizes sum `size_in_bytes` for non-expired artifacts and are shown in MiB (1 MiB = 1,048,576 bytes); these are not billing invoices.

| Workflow group | Historical live artifacts at 2026-12-02 09:44 UTC | Historical size | Live artifacts after cleanup at 2026-12-02 10:29 UTC | Size after cleanup |
| --- | ---: | ---: | ---: | ---: |
| CI | 1,953 | 1,304.55 MiB | 52 | 32.45 MiB |
| Qodana Community | 56 | 166.45 MiB | 24 | 67.94 MiB |
| Main Quality | 0 active; its cited issue run had 4 artifacts | 0 active; cited run was ~32.5 MB with 1-day retention | 0 | 0 MiB |
| Release NuGet packages and docs | 203 | 49.01 MiB | 203 | 49.01 MiB |
| OpenSSF Scorecard | 12 | 0.21 MiB | 12 | 0.21 MiB |
| Other/unclassified historical workflows | 785 | 3.86 MiB | 785 | 3.86 MiB |
| **Total** | **3,009** | **1,524.08 MiB** | **1,076** | **153.48 MiB** |

For an immediate before/after comparison around the targeted cleanup, the live repository inventory measured **2,928 artifacts / 1,471.96 MiB at 2026-12-02 10:21:34 UTC** and **1,076 / 153.48 MiB at 2026-12-02 10:29:25 UTC**. The measured reduction was **1,318.48 MiB**. GitHub accepted deletion requests for 1,853 exact artifact IDs totaling 1,318.49 MiB; one request was retried individually and returned HTTP 204. A small byte/count difference between requested and net inventory reflects concurrent expiry or artifact activity between snapshots.

The historical cleanup used a broad `architecture-*` name pattern and did not retain a complete pre-deletion ID manifest. That pattern is not approved for future cleanup. The available record identifies the one retried deletion as artifact ID `15421361519`, named `architecture-change`, from run `46506447162` on PR #1177. PR #1177 had merged on 2026-11-30, and its post-merge badge publication run `46511000029` succeeded before cleanup. This known deletion therefore followed publication, but it does not reconstruct the other 1,852 IDs.

PRs #1159 and #1173 were open during cleanup. The available API audit found no live badge evidence for either that could have been removed: #1159's source CI artifacts had expired under their previous two-day TTL before cleanup; #1173's CI and Qodana source runs had no artifacts in the API snapshot. Because the complete deletion manifest was not retained, this is a bounded audit from available run metadata, not an independently reproducible ID-by-ID proof that no other evidence was deleted.

| Measurement | Live artifacts | Stored size | Timestamp |
| --- | ---: | ---: | --- |
| Immediately before targeted cleanup | 2,928 | 1,471.96 MiB | 2026-12-02 10:21:34 UTC |
| After targeted cleanup | 1,076 | 153.48 MiB | 2026-12-02 10:29:25 UTC |

The account Packages view remained 0 GB used / 0.5 GB included with 0 GB transfer / 1 GB included, and all four NuGet packages remained public. The issue's cited Main Quality run had four ~32.5 MB coverage artifacts with one-day retention; none were active in the final inventory, consistent with the existing TTL.
