# Issue #1163: Health strict+audit gate evidence

## Result

On one prepared multi-project Unity workload, the existing two-command path took
**187.710 seconds** total. One Health command using `--validation-gate strict,audit` took
**93.940 seconds**, a **50.0% reduction** in this single measured sequence. Both paths returned
exit `1` for the same failing strict+audit assessment. The new command emitted a valid
`architecture-health/v1` document whose selected Health fields and validation receipts matched
the legacy Health output exactly.

This is one host-specific end-to-end sample, not a general performance target or a statistical
claim. It includes CLI startup, input loading, prepared-receipt validation, analysis and JSON
output. It does not include the one-time preparation run described below.

## Workload and preparation

The workload is a private local Unity workspace, anonymized in this evidence to avoid retaining
consumer identity or project topology. The selected architecture policy declared ten target
assemblies. All ten were discovered, selected and loaded; both validation modes ran over the
same policy, baseline, build configuration and prepared receipts. The Health pass scanned 1,016
source files in one source-scan pass. No raw findings, assembly names, local paths or consumer
repository identifiers are retained here.

An initial `health --mode all --ensure-built` invocation prepared the graph once in **199.361
seconds**. Its profile recorded one policy composition, one project-graph evaluation, ten loaded
assemblies, two evaluated modes and one snapshot. That preparation time is excluded from both
measured workflows. Every measured invocation used `--use-prepared-receipts`; no build or restore
was requested during measurement. The consumer checkout was clean before measurement and remained
clean afterward.

Environment: macOS 15.8.3, x86_64, .NET SDK 10.0.402 for the CLI build and .NET runtime 10.0.14.
The exact policy, baseline, workspace and binary fingerprints were captured with the local run;
their values are omitted here to avoid creating a fingerprint of the private consumer inputs.

## Paired workflow

The commands ran serially against the same prepared workspace and inputs. The legacy workflow
ran Health first, then the root combined validation command. The new workflow ran Health with the
opt-in process gate. Each command wrote a machine profile outside the consumer repository.

| Workflow step | Wall time | Exit | Scope/result |
| --- | ---: | ---: | --- |
| Legacy `health --mode all` | 94.387 s | `1` | Canonical Health JSON; strict and audit receipts present. |
| Legacy root `--mode strict,audit` | 93.323 s | `1` | Strict failed with 2 violations; audit failed with 1; both completion states were `fail`. |
| **Legacy total** | **187.710 s** | `1` | Two separate analysis snapshots. |
| New `health --mode all --validation-gate strict,audit` | **93.940 s** | **1** | Canonical Health JSON and strict/audit receipts from one snapshot. |

For the old and new Health documents, a deterministic digest over `schema_id`, `gate`, `health`,
dimensions, repository metrics, and report evidence's validation outcomes and debt gate was
identical (`97a7b6ef474ccf40a3c33891ac88db96b2498fc0a59bfa5ac8c1626d0a978c9c`). The validation
receipts included both `audit` and `strict`; the new Health process exit matched the separate
root validation exit. `--execution-context` was supplied so receipts were included in the Health
JSON under `report_evidence.validation_outcomes`.

| Profile counter | Legacy Health | Legacy strict+audit | New Health gate |
| --- | ---: | ---: | ---: |
| Policy compositions | 1 | 1 | 1 |
| Project-graph evaluations | 1 | 1 | 1 |
| Selected / loaded assemblies | 10 / 10 | 10 / 10 | 10 / 10 |
| Modes evaluated | 2 | 2 | 2 |
| Snapshot materializations | 1 | 1 | 1 |
| Fact-index materializations | 1 | 0 | 1 |
| Source-scan passes / files | 1 / 1,016 | 0 / 0 | 1 / 1,016 |

The legacy total therefore composed policy and evaluated the graph twice and materialized two
snapshots. The new invocation composed policy and evaluated the graph once, materialized one
snapshot, and evaluated both modes from it. This profile evidence establishes that the measured
Health and strict/audit receipts share the selected current input snapshot; the matching Health
digest and exit code establish artifact and gate parity for this workload.

## Limits

The comparison is one ordered legacy-then-new sample on one local host. It does not quantify
run-to-run variance, cold-start effects, or performance on other Unity workspaces. The strict and
audit finding counts are a property of this sampled revision, not an expected clean-workspace
result. Raw profiles and CLI documents were kept under the host temporary directory and were not
committed.
