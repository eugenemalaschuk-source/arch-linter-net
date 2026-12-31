using ArchLinterNet.Core.Contracts.PolicyImports;
using ArchLinterNet.Core.Contracts.Validators;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Resolution;

namespace ArchLinterNet.Core.Contracts;

internal static partial class ArchitectureSourceSetExpander
{
    internal sealed class SourceSetResolver
    {
        private const int SmallUniverseMembershipThreshold = 32;

        private readonly ArchitectureContractDocument _document;
        private readonly IReadOnlyList<string>? _projectUniverse;
        private readonly ArchitectureSourceSetLookupWork? _work;
        private IReadOnlyList<string>? _layerUniverse;
        private HashSet<string>? _assemblyUniverseMembership;
        private HashSet<string>? _layerUniverseMembership;
        private HashSet<string>? _projectUniverseMembership;
        private readonly Dictionary<string, ArchitectureSourceSetResolution> _resolutions =
            new(StringComparer.Ordinal);
        private readonly Dictionary<(string Set, string Source), string> _selectors = new();
        private readonly Dictionary<(string Set, string Source), ArchitecturePolicySourceLocation?> _itemLocations = new();
        private readonly List<ArchitectureSourceSetResolution> _ordered = new();

        public SourceSetResolver(
            ArchitectureContractDocument document,
            IReadOnlyList<string>? projectUniverse = null,
            ArchitectureSourceSetLookupWork? work = null)
        {
            _document = document;
            _projectUniverse = projectUniverse;
            _work = work;

            // Every declared set is resolved eagerly, so an unusable or empty declaration is a
            // policy error whether or not a contract happens to reference it.
            foreach ((string name, ArchitectureSourceSet set) in document.SourceSets)
            {
                if (set.Kind == ArchitectureSourceSetKind.Project &&
                    HasDeferredProjectUniverse(document) && projectUniverse is null)
                {
                    continue;
                }
                // Point diagnostics at the authored `source_sets.<name>` node — including its
                // originating fragment for a composed policy — before it can throw.
                document.Provenance.SetValidationSubject(set);
                ArchitectureSourceSetResolution resolution = ResolveDeclaration(name, set);
                _resolutions[name] = resolution;
                _ordered.Add(resolution);
            }

            document.Provenance.ResetValidationSubject();
        }

        public IReadOnlyList<ArchitectureSourceSetResolution> Resolutions => _ordered;

        public string SelectorFor(string setName, string source) =>
            _selectors.TryGetValue((setName, source), out string? selector) ? selector : source;

        // The specific `members[i]`/`globs[i]` entry that resolved this source, falling back to the
        // set's own root location when the item-level path couldn't be resolved (e.g. a set with no
        // provenance, such as one built directly in a test rather than loaded from YAML).
        public ArchitecturePolicySourceLocation? LocationFor(string setName, string source)
        {
            if (_itemLocations.TryGetValue((setName, source), out ArchitecturePolicySourceLocation? location))
            {
                return location;
            }

            return _resolutions.TryGetValue(setName, out ArchitectureSourceSetResolution? resolution)
                ? resolution.PolicyLocation
                : null;
        }

        public ArchitectureSourceSetResolution Resolve(
            string contractName,
            string field,
            ArchitectureSourceSetKind kind,
            string setName)
        {
            if (!_resolutions.TryGetValue(setName, out ArchitectureSourceSetResolution? resolution))
            {
                throw new InvalidOperationException(
                    $"Contract '{contractName}' references unknown source set '{setName}' in " +
                    $"'{field}'. Declare it under the document-level 'source_sets' map.");
            }

            if (resolution.Kind != kind)
            {
                throw new InvalidOperationException(
                    $"Contract '{contractName}' references source set '{setName}' of kind " +
                    $"'{Describe(resolution.Kind)}' in '{field}', which selects sources of kind " +
                    $"'{Describe(kind)}'. Declare a set whose 'kind' matches the referencing field.");
            }

            return resolution;
        }

        public void ValidateExplicitSource(
            string contractName,
            string group,
            ArchitectureSourceSetKind kind,
            string source)
        {
            if (IsInUniverse(kind, source))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Contract '{contractName}' in '{group}' lists source '{source}' in 'sources' that is " +
                $"not declared in {UniverseName(kind)}. Every expanded source must be a declared " +
                "policy input.");
        }

        private ArchitectureSourceSetResolution ResolveDeclaration(string name, ArchitectureSourceSet set)
        {
            RequireUsableDeclaration(name, set);

            SortedSet<string> resolved = new(StringComparer.Ordinal);
            AddMembers(name, set, resolved);
            AddGlobMatches(name, set, resolved);

            if (resolved.Count == 0 && !set.Optional)
            {
                throw new InvalidOperationException(
                    $"Source set '{name}' resolved to no source. Declare at least one usable member " +
                    "or glob, or declare the set 'optional: true' with a reason.");
            }

            return new ArchitectureSourceSetResolution(
                name,
                set.Kind,
                resolved.ToArray(),
                set.Optional,
                set.Reason)
            {
                PolicyLocation = _document.Provenance.LocationForSourceSet(name)
            };
        }

        private static void RequireUsableDeclaration(string name, ArchitectureSourceSet set)
        {
            if (set.Members.Count == 0 && set.Globs.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Source set '{name}' declares neither 'members' nor 'globs'. A set with nothing " +
                    "to resolve cannot expand any contract.");
            }

            if (set.Optional && string.IsNullOrWhiteSpace(set.Reason))
            {
                throw new InvalidOperationException(
                    $"Source set '{name}' declares 'optional: true' without a 'reason'. An " +
                    "intentionally empty set must record why it is empty.");
            }

        }

        private void AddMembers(string name, ArchitectureSourceSet set, SortedSet<string> resolved)
        {
            int index = 0;
            foreach (string member in set.Members)
            {
                int memberIndex = index++;
                if (string.IsNullOrWhiteSpace(member))
                {
                    continue;
                }

                if (!IsInUniverse(set.Kind, member))
                {
                    throw new InvalidOperationException(
                        $"Source set '{name}' lists member '{member}' that is not declared in " +
                        $"{UniverseName(set.Kind)}. A set must not introduce sources the policy does " +
                        "not analyze.");
                }

                resolved.Add(member);
                _selectors.TryAdd((name, member), member);
                _itemLocations.TryAdd((name, member), ItemLocation(name, "members", memberIndex));
            }
        }

        private void AddGlobMatches(string name, ArchitectureSourceSet set, SortedSet<string> resolved)
        {
            IReadOnlyList<string> universe = Universe(set.Kind);

            int globIndex = 0;
            foreach (string glob in set.Globs)
            {
                int currentGlobIndex = globIndex++;
                if (string.IsNullOrWhiteSpace(glob))
                {
                    continue;
                }

                AddGlobMatch(name, set, glob, currentGlobIndex, universe, resolved);
            }
        }

        private void AddGlobMatch(
            string name,
            ArchitectureSourceSet set,
            string glob,
            int globIndex,
            IReadOnlyList<string> universe,
            SortedSet<string> resolved)
        {
            string[] matches = FindGlobMatches(name, set, glob, universe);
            EnsureRequiredGlobMatched(name, set, glob, matches);

            ArchitecturePolicySourceLocation? globLocation = ItemLocation(name, "globs", globIndex);
            foreach (string candidate in matches)
            {
                resolved.Add(candidate);
                _selectors.TryAdd((name, candidate), glob);
                _itemLocations.TryAdd((name, candidate), globLocation);
            }
        }

        private string[] FindGlobMatches(
            string name,
            ArchitectureSourceSet set,
            string glob,
            IReadOnlyList<string> universe)
        {
            EnsureGlobUniverseIsAvailable(name, set, glob, universe);

            return set.Kind == ArchitectureSourceSetKind.Project
                ? universe.Where(candidate => ProjectPathGlob.IsMatch(candidate, glob)).ToArray()
                : FindNamespaceGlobMatches(glob, universe);
        }

        private void EnsureGlobUniverseIsAvailable(
            string name,
            ArchitectureSourceSet set,
            string glob,
            IReadOnlyList<string> universe)
        {
            if (universe.Count == 0 && !(set.Kind == ArchitectureSourceSetKind.Project && _projectUniverse is not null))
            {
                throw new InvalidOperationException(
                    $"Source set '{name}' declares glob '{glob}' but {UniverseName(set.Kind)} is " +
                    "empty. Declare the inputs the glob may resolve against.");
            }
        }

        private string[] FindNamespaceGlobMatches(string glob, IReadOnlyList<string> universe)
        {
            var pattern = NamespaceGlobPattern.Parse(glob);
            if (_work is not null)
            {
                _work.NamespaceGlobParses++;
            }

            return universe.Where(candidate =>
            {
                if (_work is not null)
                {
                    _work.NamespaceGlobCandidateChecks++;
                }

                return pattern.Match(candidate).Matched;
            }).ToArray();
        }

        private static void EnsureRequiredGlobMatched(
            string name,
            ArchitectureSourceSet set,
            string glob,
            IReadOnlyCollection<string> matches)
        {
            if (matches.Count == 0 && !set.Optional)
            {
                throw new InvalidOperationException(
                    $"Source set '{name}' declares glob '{glob}' that matches nothing in " +
                    $"{UniverseName(set.Kind)}. Fix the glob, or declare the set " +
                    "'optional: true' with a reason if the absence is intentional.");
            }
        }

        // The set's own root location (source_sets.<name>) with "/<field>/<index>" appended - the
        // authored member/glob entry that actually produced a given resolved source, rather than
        // just the set it came from.
        private ArchitecturePolicySourceLocation? ItemLocation(string setName, string field, int index)
        {
            ArchitecturePolicySourceLocation? setLocation = _document.Provenance.LocationForSourceSet(setName);
            if (setLocation is null)
            {
                return null;
            }

            string path = ArchitecturePolicyProvenancePath.AppendIndex(
                ArchitecturePolicyProvenancePath.AppendProperty(setLocation.YamlPath, field), index);
            return _document.Provenance.TryGetLocation(path, out ArchitecturePolicySourceLocation? location)
                ? location
                : setLocation with { YamlPath = path };
        }

        private bool IsInUniverse(ArchitectureSourceSetKind kind, string value)
        {
            IReadOnlyList<string> universe = Universe(kind);
            if (_work is not null)
            {
                _work.ExplicitMemberMembershipQueries++;
            }

            // A policy that declares no targets or no projects is a small policy that names its
            // sources directly; there is nothing to check the member against in that case.
            if (universe.Count == 0 && !(kind == ArchitectureSourceSetKind.Project && _projectUniverse is not null))
            {
                return true;
            }

            if (universe.Count <= SmallUniverseMembershipThreshold)
            {
                foreach (string candidate in universe)
                {
                    if (_work is not null)
                    {
                        _work.ExplicitMemberUniverseEntriesScanned++;
                    }

                    if (StringComparer.Ordinal.Equals(candidate, value))
                    {
                        return true;
                    }
                }

                return false;
            }

            HashSet<string> membership = UniverseMembership(kind, universe);
            if (_work is not null)
            {
                _work.ExplicitMemberMembershipProbes++;
            }

            return membership.Contains(value);
        }

        private IReadOnlyList<string> Universe(ArchitectureSourceSetKind kind)
        {
            if (kind == ArchitectureSourceSetKind.Layer)
            {
                if (_layerUniverse is null)
                {
                    string[] layers = _document.Layers.Keys.ToArray();
                    _layerUniverse = layers;
                    if (_work is not null)
                    {
                        _work.LayerUniverseMaterializations++;
                        _work.LayerUniverseEntriesMaterialized += layers.Length;
                    }
                }

                return _layerUniverse;
            }

            return kind == ArchitectureSourceSetKind.Assembly
                ? _document.Analysis.TargetAssemblies
                : _projectUniverse ?? _document.Analysis.Projects;
        }

        private HashSet<string> UniverseMembership(ArchitectureSourceSetKind kind, IReadOnlyList<string> universe)
        {
            return kind switch
            {
                ArchitectureSourceSetKind.Assembly => _assemblyUniverseMembership ??= CreateUniverseMembership(universe),
                ArchitectureSourceSetKind.Layer => _layerUniverseMembership ??= CreateUniverseMembership(universe),
                _ => _projectUniverseMembership ??= CreateUniverseMembership(universe)
            };
        }

        private HashSet<string> CreateUniverseMembership(IReadOnlyList<string> universe)
        {
            if (_work is not null)
            {
                _work.ExplicitMemberUniverseEntriesIndexed += universe.Count;
            }

            return new HashSet<string>(universe, StringComparer.Ordinal);
        }

        private static string UniverseName(ArchitectureSourceSetKind kind) => kind switch
        {
            ArchitectureSourceSetKind.Assembly => "'analysis.target_assemblies'",
            ArchitectureSourceSetKind.Layer => "'layers'",
            _ => "'analysis.projects'"
        };

        private static string Describe(ArchitectureSourceSetKind kind) => kind switch
        {
            ArchitectureSourceSetKind.Assembly => "assembly",
            ArchitectureSourceSetKind.Layer => "layer",
            _ => "project"
        };
    }
}
