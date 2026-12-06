using System;
using System.Collections.Generic;
using System.Linq;

namespace Mwm.PackageManager.Editor
{
    internal sealed class Catalog
    {
        public Entry[] entries;
    }

    internal class Requirement
    {
        public string id;
        public string version;
    }

    internal sealed class Entry : Requirement
    {
        public string title;
        public string url;
        public bool bundle;
        public bool dotween;
        public Requirement[] requires;
    }

    internal sealed class ProjectSelection
    {
        public int schema;
        public List<string> roots = new List<string>();
        public Dictionary<string, string> owned = new Dictionary<string, string>();
    }

    internal sealed class InstalledPackage
    {
        public string Version;
        public string[] Dependencies;
        public bool Embedded;
    }

    internal sealed class PackagePlan
    {
        public ProjectSelection Next;
        public Dictionary<string, string> Add = new Dictionary<string, string>();
        public List<string> Remove = new List<string>();
    }

    internal sealed class PackageChangePlanner
    {
        private readonly Dictionary<string, Entry> catalog;

        public PackageChangePlanner(IEnumerable<Entry> entries)
        {
            catalog = entries.ToDictionary(entry => entry.id);
            foreach (var entry in catalog.Values)
            {
                if (entry.bundle || (entry.version == null && entry.url == null))
                    continue;
                if (!Uri.TryCreate(entry.url, UriKind.Absolute, out var url) ||
                    url.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(url.Fragment))
                    throw new InvalidOperationException($"Missing pinned HTTPS source for {entry.id}.");
            }
        }

        public PackagePlan Build(ProjectSelection current, IEnumerable<string> roots,
            IReadOnlyDictionary<string, string> direct, IReadOnlyDictionary<string, InstalledPackage> installed,
            string approvedUpdateId = null)
        {
            var rootList = roots.Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
            var desired = Resolve(approvedUpdateId == null ? rootList : rootList.Append(approvedUpdateId));
            if (approvedUpdateId != null && (!direct.TryGetValue(approvedUpdateId, out var externalSource) ||
                    !ReleaseIndex.IsCanonicalPin(approvedUpdateId, externalSource) ||
                    !installed.TryGetValue(approvedUpdateId, out var externalPackage) || externalPackage.Embedded ||
                    !IsNewerRelease(externalPackage.Version, desired[approvedUpdateId].version)))
                throw new InvalidOperationException($"{approvedUpdateId} no longer has an eligible Git update. Refresh and review it again.");

            var minimums = desired.Values.SelectMany(entry => entry.requires)
                .GroupBy(requirement => requirement.id)
                .ToDictionary(group => group.Key, group => group.Max(requirement => Version.Parse(requirement.version)));

            var plan = new PackagePlan
            {
                Next = new ProjectSelection { schema = 1, roots = rootList }
            };

            foreach (var entry in desired.Values)
            {
                if (entry.bundle)
                    continue;
                direct.TryGetValue(entry.id, out var source);
                installed.TryGetValue(entry.id, out var package);
                bool owned = source != null && current.owned.TryGetValue(entry.id, out var previous) &&
                    previous == source && package?.Embedded != true;

                if (!owned && entry.id == approvedUpdateId)
                {
                    plan.Add.Add(entry.id, entry.url);
                    continue;
                }
                if (!owned && (source != null || package?.Embedded == true))
                {
                    if (minimums.TryGetValue(entry.id, out var minimum) && !Satisfies(package?.Version, minimum.ToString()))
                        throw new InvalidOperationException($"{entry.id} needs {minimum} or newer. Review its existing installation first.");
                    continue;
                }

                if (owned && Version.TryParse(package?.Version, out var installedVersion) &&
                    installedVersion > Version.Parse(entry.version))
                {
                    plan.Next.owned.Add(entry.id, source);
                    continue;
                }
                if (source == null || source != entry.url)
                    plan.Add.Add(entry.id, entry.url);
                plan.Next.owned.Add(entry.id, entry.url);
            }

            var removals = new HashSet<string>(current.owned.Keys.Where(id =>
                (!desired.TryGetValue(id, out var entry) || entry.bundle) && direct.TryGetValue(id, out var source) &&
                source == current.owned[id] && installed.TryGetValue(id, out var package) && !package.Embedded));
            bool changed;
            do
            {
                changed = false;
                foreach (var item in installed)
                {
                    if (removals.Contains(item.Key))
                        continue;
                    foreach (var dependency in item.Value.Dependencies)
                        changed |= removals.Remove(dependency);
                }
            } while (changed);

            plan.Remove.AddRange(removals.OrderBy(id => id, StringComparer.Ordinal));
            foreach (var entry in current.owned)
            {
                if ((!desired.TryGetValue(entry.Key, out var desiredEntry) || desiredEntry.bundle) &&
                    !removals.Contains(entry.Key) &&
                    direct.TryGetValue(entry.Key, out var source) && source == entry.Value &&
                    installed.TryGetValue(entry.Key, out var package) && !package.Embedded)
                    plan.Next.owned.Add(entry.Key, source);
            }
            return plan;
        }

        internal IEnumerable<Entry> GetBundleMembers(Entry bundle) =>
            Resolve(new[] { bundle.id }, checkVersions: false).Values.Where(entry => !entry.bundle);

        internal static bool IsNewerRelease(string installed, string available) =>
            ReleaseIndex.TryStableVersion(installed, out var current) &&
            ReleaseIndex.TryStableVersion(available, out var target) && target > current;

        internal static bool Satisfies(string actual, string minimum)
        {
            return Version.TryParse(actual, out var version) &&
                Version.TryParse(minimum, out var required) && version >= required;
        }

        private Dictionary<string, Entry> Resolve(IEnumerable<string> roots, bool checkVersions = true)
        {
            var result = new Dictionary<string, Entry>();
            var visiting = new HashSet<string>();
            foreach (var root in roots)
                Visit(root, result, visiting, checkVersions);
            return result;
        }

        private void Visit(string id, Dictionary<string, Entry> result, HashSet<string> visiting, bool checkVersions)
        {
            if (result.ContainsKey(id))
                return;
            if (!visiting.Add(id))
            {
                if (checkVersions)
                    throw new InvalidOperationException($"Circular catalog dependency at {id}.");
                return;
            }
            if (!catalog.TryGetValue(id, out var package))
                throw new InvalidOperationException($"Invalid catalog entry for {id}.");
            if (checkVersions && !package.bundle && !Version.TryParse(package.version, out _))
                throw new InvalidOperationException($"No compatible published release of {id} is available for this Unity version.");
            foreach (var dependency in package.requires)
            {
                Visit(dependency.id, result, visiting, checkVersions);
                if (checkVersions && !result[dependency.id].bundle && !Satisfies(result[dependency.id].version, dependency.version))
                    throw new InvalidOperationException($"{id} requires {dependency.id} {dependency.version}.");
            }
            visiting.Remove(id);
            result.Add(id, package);
        }
    }
}
