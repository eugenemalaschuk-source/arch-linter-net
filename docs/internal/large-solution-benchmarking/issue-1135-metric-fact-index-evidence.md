# Issue #1135 metric fact indexing

The baseline is `1eab4f62d5476f10d6f3932f35954f62c3bb8c37`. The focused
fixture evaluates incoming and outgoing metrics on a directed ring of 16, 32
or 64 assembly subjects and edges, independently varying the metric count
between 1, 8 and 32. It measures the complete metric evaluation on an already
prepared topology. It does not measure a complete consumer analysis.

The baseline scans classifications per metric and rebuilds the classification
map and scans dependencies for each relation metric. For M relation definitions,
N classifications and E edges, this includes O(M(N+E)) preparation work.
The new operation-local indexes prepare requested node memberships and each
requested edge direction once. Repeated definitions share scope reasons and
raw evidence. Work to enumerate requested memberships, contributors and sort
results remains dependent on the actual output. External source identities
are resolved once per distinct type and grouped by requested node.

## Measurements

Windows, .NET SDK 10.0.402, Release, one warm invocation per cell after one
warmup. Allocation is the current thread's allocated bytes. The forced-GC
process heap delta was noisy, including negative values, and does not establish
retained or peak memory. These short single samples are directional observations.

| N = E | M | Before ms | After ms | Before bytes | After bytes |
|---:|---:|---:|---:|---:|---:|
| 16 | 1 | 0.217 | 0.286 | 8,832 | 23,408 |
| 16 | 8 | 0.195 | 0.180 | 46,840 | 65,512 |
| 16 | 32 | 0.413 | 0.253 | 167,984 | 151,376 |
| 32 | 1 | 0.166 | 0.093 | 9,904 | 34,976 |
| 32 | 8 | 0.207 | 0.148 | 55,416 | 82,840 |
| 32 | 32 | 0.554 | 0.271 | 202,288 | 191,368 |
| 64 | 1 | 0.090 | 0.153 | 11,880 | 57,944 |
| 64 | 8 | 0.249 | 0.206 | 71,224 | 117,328 |
| 64 | 32 | 0.736 | 0.291 | 265,520 | 225,856 |

The index has a cold allocation cost, especially for one metric. The acceptance
criterion is bounded full-input passes as M grows, with identical values and
contributors. Reconsider indexing if representative consumer measurements show
the cold cost outweighs the saved work. The complete-analysis phase share was
not measured, so no end-to-end speedup is claimed. If the measured phase share
is p, eliminating that phase entirely bounds overall speedup by 1/(1-p).

Run the deterministic scale tests with
`dotnet test tests/ArchLinterNet.Core.Tests --no-restore --filter FullyQualifiedName~ArchitectureMetricScaleTests`.
Run the environment-sensitive sample with
`dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter FullyQualifiedName~ArchitectureMetricScaleTests.MeasureMetricEvaluationScale --logger "console;verbosity=detailed" -- NUnit.ExplicitTests=true`.
