# Design

## Context

See [proposal.md](proposal.md) for the problem statement. `StructuredReportRenderer.FormatSarifContent` composes a Core-produced native SARIF document with imported, canonical-annotation, and applicability results. Those stages currently parse and mutate the document separately. Native rules are already ordered by the Core formatter; imported and applicability additions each sort the rule table, while canonical annotations can attach `ruleIndex` before a later sort.

The change stays inside the CLI validation-reporting boundary. It does not alter Core formatting, source selection, report publication, or output sinks.

## Goals / Non-Goals

**Goals:**

- Make registration work proportional to findings and distinct rules, with final rule sorting as the only ordering cost.
- Preserve existing ID comparison, first-descriptor-wins collisions, source namespaces, result order, and rule properties.
- Keep every emitted `ruleIndex` valid against the final sorted table.
- Retain cancellation and output atomicity, and prove mixed-source semantics with deterministic tests.

**Non-Goals:**

- Consolidating the current JSON parse/mutate/serialize passes without separate measured evidence.
- Changing the SARIF schema, rule IDs, finding severity, diagnostic routing, or public APIs.
- Claiming a whole-CLI speedup from renderer-only measurements.

## Decisions

### Use one append-only per-run rule registry

Create an internal registry for one SARIF run. Seed it from the initial driver's rule array and use `StringComparer.Ordinal` for rule IDs. Imported, canonical-annotation, and applicability composition consult the same registry. Registration retains the first existing descriptor for a duplicate ID and appends a descriptor only for a new ID, matching current collision behavior. Imported IDs continue to use the `external-evidence:` namespace.

This replaces growing-array searches in each composition path. A separate local registry per source would preserve repeated scans across source boundaries; a process-wide registry would risk leaking rules between runs.

### Sort once after composition and remap indices

Keep registered rules in append order while results are composed, then stable-sort the final table by ordinal rule ID. Build an old-index-to-final-index map during that sort and update every result that already carries `ruleIndex`. Imported results with an index must first resolve through their namespaced rule ID to the retained descriptor, including first-descriptor-wins collisions.

Do not reorder results or add `ruleIndex` to results that previously lacked it. Rebuilding the table with the existing rule objects' contents preserves descriptor properties.

### Keep document assembly as-is

The existing passes also serialize heterogeneous finding payloads and preserve established projection boundaries. No evidence currently shows that combining them would provide enough benefit to offset the broader change. Measure the registry change through a reproducible mixed-source workload; treat parse/serialize consolidation as a separate decision only if that measurement supports it.

## Risks / Trade-offs

- **[Risk]** A final sort could invalidate indexes emitted by an earlier composition stage. → Remap indices from the exact pre-sort positions and test every result that carries an index.
- **[Risk]** Rule collisions could retain a different descriptor or namespace. → Seed from native rules, preserve first-descriptor-wins registration order, and cover same-ID collisions across sources.
- **[Risk]** The dictionary adds O(R) temporary memory. → Record allocations and retained-memory observations for same-rule and all-distinct workloads; do not expand into report-wide allocation redesign.
- **[Risk]** A synthetic renderer workload may overstate whole-command impact. → Label the environment and timer boundary; report renderer-phase results and any whole-command bound only when supported by a measured phase share.

## Migration Plan

No persisted data or migration is involved. The change is reversible by reverting the CLI implementation commit; the spec delta is archived with the change and can be reverted with it.

## Open Questions

None. The scope and behavior contract are fixed by issue #1136 and its parent evidence lane.
