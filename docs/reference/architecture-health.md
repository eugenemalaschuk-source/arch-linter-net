# Architecture Health

`architecture-health/v1` is ArchLinterNet's canonical non-compensating summary of current architecture-governance evidence. It projects existing validation, applicability/completion, coverage, topology, metric, external-evidence, policy-inventory, baseline-debt, waiver-lifecycle, new-debt and weakening authorities; it does not invent a second scoring system.

Run it with:

```bash
arch-linter-net health \
  --policy architecture/arch.yml \
  --baseline architecture/baseline.arch.yml \
  --base-context artifacts/policy-base.json \
  --current-context artifacts/policy-current.json \
  --mode strict \
  --ensure-built \
  --execution-context local-review \
  --format json
```

`--baseline` is required because reviewed finding debt is one of the canonical Health authorities. If a repository has no reviewed baseline file, supply an explicit workflow-local empty v3 baseline instead of treating missing input as zero debt:

```yaml
version: 3
baseline: {}
metric_baselines: []
```

That empty file is explicit zero-debt evidence for the invocation; `health` does not create it or mutate repository state. The [complete workflow](../guides/single-tool-workflow.md) shows a Bash setup that selects the reviewed repository baseline when present and otherwise writes this empty artifact outside the policy tree.

`--base-context` and `--current-context` are optional as a pair. Supply both when Health must include policy-weakening evidence. When the policy declares required external evidence, also pass the same `--external-evidence` and `--evidence-*` bindings used for current validation; evidence held by another CLI process is not reused automatically.

## Gate and Health are different

The output keeps two decisions separate:

- `gate`: `pass`, `fail`, or `unassessable`;
- `health`: `healthy`, `debt`, `degrading`, `failing`, or `unassessable`.

A passing gate does not imply zero debt. A repository may be allowed to continue development while still carrying reviewed architecture debt.

| Gate | Health | Meaning |
| --- | --- | --- |
| `pass` | `healthy` | All required evidence is assessable, configured current authorities pass, and no reviewed finding debt, explicit waiver debt, new debt, weakening, or metric regression exists. |
| `pass` | `debt` | Blocking controls pass but reviewed finding debt and/or valid explicit waiver debt remains. |
| `pass` or `fail` | `degrading` | Current evidence shows architectural regression such as new debt, weakening, a new/broadened waiver, reportable warning coverage, audit-only diagnostics, or metric regression. The owning authority still determines whether that regression blocks the gate. |
| `fail` | `failing` | A current blocking architecture requirement fails. |
| `unassessable` | `unassessable` | Required evidence cannot be trusted as complete or current. |

The deterministic non-compensating precedence is:

```text
unassessable > failing > degrading > debt > healthy
```

For example, an unassessable required evidence dimension dominates an otherwise current strict failure, while both dimensions remain available for drill-down.

The CLI maps gate outcomes to exit codes: `pass -> 0`, `fail -> 1`, and `unassessable -> 2`. Exit `1` or `2` can accompany a valid `architecture-health/v1` document; distinguish that from an invalid invocation by reading the structured output.

## Use strict and audit as the process gate

When a workflow needs the canonical Health artifact and the same blocking result as
`arch-linter-net --mode strict,audit`, use Health's opt-in validation gate:

```bash
arch-linter-net health \
  --policy architecture/dependencies.arch.yml \
  --baseline architecture/baseline.arch.yml \
  --mode all \
  --validation-gate strict,audit \
  --use-prepared-receipts \
  --execution-context local-review \
  --format json > artifacts/architecture-health.json
```

`--validation-gate strict,audit` requires `--mode all`. Health evaluates both validation
modes from its one analysis snapshot, writes the usual canonical
`architecture-health/v1` document, and chooses the process exit code with the same combined
validation rules as the root validation command. With `--execution-context`, the document also
contains the strict and audit receipts under
`report_evidence.validation_outcomes`.

The option changes the process exit gate only. The JSON `gate` and `health` fields keep their
Architecture Health meanings, so the process status can differ from `gate`. Use the process
status for the strict+audit blocking decision and the document for Health and its dimensions.
Without `--validation-gate`, Health keeps its existing exit behavior.

| Selected process gate | Exit code | Meaning |
| --- | ---: | --- |
| Both strict and audit pass | `0` | Combined validation passed. |
| Either validation fails, or assessment completion fails | `1` | Combined validation failed. |
| Required assessment is unassessable, or the command is invalid | `2` | No passing combined validation result is available. |

## Canonical dimensions

The model exposes a fixed set of separately authoritative dimensions. The summary stores them deterministically sorted by dimension name; consumers should key by `name`, never by array position:

- `applicability`;
- `audit_evidence`;
- `coverage`;
- `current_evaluation`;
- `external_evidence`;
- `history`;
- `metrics`;
- `new_architecture_debt`;
- `policy_inventory`;
- `policy_weakening`;
- `reviewed_finding_debt`;
- `topology`;
- `waiver_debt`.

A dimension can be `pass`, `debt`, `degrading`, `fail`, `unassessable`, `not_applicable`, or `not_configured` according to its owning authority. `history` is currently advisory/not configured in the canonical projection; it does not silently become a release gate.

Dimensions do not offset one another. A healthy topology dimension cannot compensate for missing required external evidence; a strong metric cannot compensate for a current blocking dependency violation; a resolved finding cannot erase unrelated new debt.

This is why Architecture Health exposes no weighted score, letter grade or universal percentage. Counts and ratios are transparency evidence, not substitutes for the owning architecture semantics.

## Debt categories remain distinct

Architecture Health preserves the source of debt instead of collapsing everything into one count.

### Finding baseline debt

A migration baseline records reviewed existing normalized findings. It is a debt ledger for known occurrences and supports no-new-debt comparison. Removing a baseline entry only makes sense when its finding has actually been resolved or deliberately re-reviewed.

### Explicit waiver debt

A structured waiver is a policy-authored exception with an exact target fingerprint, stable waiver ID and lifecycle metadata. It is counted separately from finding baseline debt. A valid active waiver can coexist with `gate: pass`, but its presence prevents `health: healthy`.

### New debt and weakening

A new finding outside the reviewed baseline, a new or broadened waiver, or a policy edit that relaxes governance is change evidence. Health can therefore become `degrading` even when much of the current repository remains valid. When the owning weakening/debt gate is configured as blocking, the independent gate remains `fail`.

### Metric regression

Metric budgets consume canonical measurements. Absolute breaches and baseline-relative regressions are metric evidence, not finding- or waiver-debt counts. Incomplete metric scope is unassessable rather than an artificially low value.

## Waiver lifecycle effects

Structured waiver states are not equally harmless:

- `active` — complete structured metadata, still within its review window, and tied to the intended live occurrence;
- `stale` — the governed finding no longer matches the waiver target; the waiver should be removed;
- `expired` — the review window has elapsed;
- `metadata_incomplete` — legacy compatibility entry without complete structured lifecycle metadata;
- `invalid` — malformed or unsupported lifecycle metadata; this fails closed instead of suppressing a finding.

When more than one predicate could apply, canonical lifecycle classification uses this precedence:

```text
invalid > expired > stale > active > metadata_incomplete
```

Under strict waiver-lifecycle semantics, stale, expired, metadata-incomplete, or invalid evidence follows the selected profile's blocking state and cannot be flattened into ordinary reviewed debt. See [Structured waivers](../policy-format/structured-waivers.md).

## Applicability and completeness

Health consumes applicability/completion evidence from the same analysis rather than guessing from a lack of findings. Required empty, missing, ambiguous or stale inputs can make the result `unassessable`.

Important examples:

- exhaustive topology with a new required unmapped or ambiguous first-party subject;
- a contract-surface exposure rule whose selected source universe cannot be evaluated completely;
- a metric whose required contributor scope is incomplete;
- a required external SARIF artifact that is absent, failed, malformed, or bound to the wrong repository/revision/scope;
- a missing required applicability record that prevents the denominator from being trusted.

A valid zero-result external SARIF artifact is different: if the trust proof succeeds and the selected run explicitly completed successfully with zero selected diagnostics, the evidence is evaluable.

## Policy inventory and applicability are not the same count

The Health projection consumes the canonical `architecture-policy-inventory/v1` object when available. `effective_rule_count` counts every effective authored control once after imports and conditions, rather than counting findings, YAML lines, or source-set/runtime fan-out. Explicit ignore/waiver debt is projected from the same selected effective policy scope.

The applicability/evaluability denominator contains only controls that require applicability proof. It may therefore be smaller than `effective_rule_count`. A missing required applicability record cannot shrink that denominator or be represented as complete. Neither count is a quality score.

A missing policy inventory is missing evidence. Consumers must not turn it into `0 rules` or `0 ignores`.

## Badge projection

Generate the canonical Shields endpoint payload from a Health artifact:

```bash
arch-linter-net badge architecture-health \
  --input architecture-health.json \
  --output architecture-health-badge.json
```

The badge message combines canonical Health with explicit ignore debt and effective rule count, for example:

```text
architecture | HEALTHY · 0 ignores · 42 rules
architecture | DEBT · 3 ignores · 42 rules
```

The exact values and badge color are CLI-owned. CI may validate transport metadata and publish the finished JSON, but it must not reconstruct Health, recount waivers/rules, or invent zeroes. Missing or mismatched trusted promotion evidence must publish `UNASSESSABLE · ? ignores · ? rules` rather than retain an older healthy badge as current.

The Architecture Health badge is distinct from the legacy `badge architecture-policy` projection and from GitHub Actions, SonarCloud or Codecov status badges.

The default-branch Source lines badge is a separate informational projection of the same
repository_metrics evidence. It is published beside the canonical Health payload and never
contains pull-request deltas or affects Health, findings, budgets, or exit status.

## PR report projection

`report pr` consumes canonical Health and architecture-change JSON and renders reviewer Markdown without re-running analysis:

```bash
arch-linter-net report pr \
  --health architecture-health.json \
  --change architecture-change.json \
  --repository-url https://github.com/example/repository \
  --head-sha "$GITHUB_PR_HEAD_SHA" \
  --artifact-url https://github.com/example/repository/actions/runs/123456789 \
  --output architecture-pr-report.md
```

The Health reporting evidence and change report must carry the same non-empty execution context and selected mode. Because a failing or unassessable Health gate exits `1` or `2` while still producing a valid document, a CI report producer should retain and schema-check the JSON before a separate required gate blocks the pull request. It must not convert the underlying architecture decision into a pass.

The report keeps Gate and Health independent. Gate is the architecture acceptance decision
(`pass`, `fail`, or `unassessable`); Health describes the overall state (`healthy`, `debt`,
`degrading`, `failing`, or `unassessable`). A passing Gate can therefore have debt-bearing or
degrading Health. `Blockers` contains only canonical blocking reasons, while the Health explanation
section describes every non-healthy dimension, including advisory waiver or finding debt, without
turning advisory state into a blocker.

Use `--max-details <positive-count>` to bound each ordinary report section independently. The
report retains canonical totals and deterministic shown/omitted counts for blockers, debt,
applicability, topology, external evidence, change, remediation, and navigation. The full report
bundle link is not one of those bounded rows: when the producer supplies a validated transport set
of repository URL, current head SHA, and HTTPS GitHub Actions run/artifact URL, the report keeps
that link visible regardless of the detail bound. This URL is display-only transport context; it
cannot change Gate, Health, evidence availability, or any canonical report section.

The transport set is optional for local and historical artifacts. If it is absent, the source
artifact has no compatible context, or the producer cannot prove the link's repository/run binding,
the report labels full bundle navigation `unavailable` rather than fabricating a link. A malformed
supplied transport value fails closed. The sticky publisher still validates the manifest, current
PR head, producer run/attempt, report shape, size, and hash, then moves the exact inert Markdown
bytes; it does not interpret or regenerate navigation.

A publisher may carry the inert Markdown to one sticky pull-request comment only after validating its repository/PR/head/run/schema/size/hash transport evidence. The publisher must not execute PR content, compute report sections, or infer Architecture Health from arbitrary workflow status.
