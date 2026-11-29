namespace ArchLinterNet.Core.Discovery;

// One project's source view at the moment discovery began processing that project. Friend facts
// and the latest source write time come from the same verified directory inventory, so a file
// changed between two projects on a shared root cannot give the second project stale facts or a
// stale stale-output decision.
internal sealed record ArchitectureProjectSourceSnapshot(
    IReadOnlyList<ArchitectureDiscoveredFriendAssembly> FriendAssemblies,
    DateTime? LatestSourceWriteTimeUtc);
