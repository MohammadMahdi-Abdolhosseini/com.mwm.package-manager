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
        internal bool keepInstalled;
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
        public Requirement[] Dependencies = Array.Empty<Requirement>();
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
            string approvedUpdateId = null, string actionRootId = null)
        {
            var rootList = roots.Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
            if (approvedUpdateId != null && (!catalog.TryGetValue(approvedUpdateId, out var update) ||
                    !direct.TryGetValue(approvedUpdateId, out var externalSource) ||
                    !ReleaseIndex.IsCanonicalPin(approvedUpdateId, externalSource) ||
                    !installed.TryGetValue(approvedUpdateId, out var externalPackage) || externalPackage.Embedded ||
                    !IsNewerRelease(externalPackage.Version, update.version)))
                throw new InvalidOperationException($"{approvedUpdateId} no longer has an eligible Git update. Refresh and review it again.");

            var desired = new Dictionary<string, Entry>();
            var visiting = new HashSet<string>();
            string focus = approvedUpdateId ?? actionRootId;
            IEnumerable<string> affected = focus == null ? rootList.Except(current.roots) : new[] { focus };
            foreach (var id in affected)
                Visit(id, desired, visiting, entry => SelectTarget(entry, allowUpdate: true));
            foreach (var id in rootList)
                Visit(id, desired, visiting, entry => SelectTarget(entry, allowUpdate: false));

            Entry SelectTarget(Entry entry, bool allowUpdate)
            {
                if (entry.bundle || !installed.TryGetValue(entry.id, out var package))
                    return entry;
                direct.TryGetValue(entry.id, out var source);
                bool independent = (source != null || package.Embedded) && !IsOwned(current, entry.id, source, package);
                if (allowUpdate && IsNewerRelease(package.Version, entry.version) &&
                    (!independent || entry.id == approvedUpdateId))
                    return entry;
                return new Entry
                {
                    id = entry.id,
                    version = package.Version,
                    keepInstalled = true,
                    requires = package.Dependencies.Where(dependency => catalog.ContainsKey(dependency.id) &&
                        ReleaseIndex.TryStableVersion(dependency.version, out _)).ToArray()
                };
            }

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
                bool owned = IsOwned(current, entry.id, source, package);

                if (entry.keepInstalled)
                {
                    if (owned)
                        plan.Next.owned.Add(entry.id, source);
                    continue;
                }

                if (!owned && entry.id == approvedUpdateId)
                {
                    plan.Add.Add(entry.id, entry.url);
                    continue;
                }
                if (!owned && (source != null || package?.Embedded == true))
                    throw new InvalidOperationException($"The existing installation of {entry.id} could not be resolved. Review its source first.");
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
                        changed |= removals.Remove(dependency.id);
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

        internal IEnumerable<Entry> GetBundleMembers(Entry bundle)
        {
            var result = new Dictionary<string, Entry>();
            Visit(bundle.id, result, new HashSet<string>());
            return result.Values.Where(entry => !entry.bundle);
        }

        private static bool IsOwned(ProjectSelection current, string id, string source, InstalledPackage package) =>
            source != null && package?.Embedded != true && current.owned.TryGetValue(id, out var previous) && previous == source;

        internal static bool IsNewerRelease(string installed, string available) =>
            ReleaseIndex.TryStableVersion(installed, out var current) &&
            ReleaseIndex.TryStableVersion(available, out var target) && target > current;

        internal static bool Satisfies(string actual, string minimum)
        {
            return Version.TryParse(actual, out var version) &&
                Version.TryParse(minimum, out var required) && version >= required;
        }

        private void Visit(string id, Dictionary<string, Entry> result, HashSet<string> visiting, Func<Entry, Entry> choose = null)
        {
            if (result.ContainsKey(id))
                return;
            if (!visiting.Add(id))
            {
                if (choose != null)
                    throw new InvalidOperationException($"Circular catalog dependency at {id}.");
                return;
            }
            if (!catalog.TryGetValue(id, out var available))
                throw new InvalidOperationException($"Invalid catalog entry for {id}.");
            var package = choose?.Invoke(available) ?? available;
            if (choose != null && !package.bundle && !package.keepInstalled && !Version.TryParse(package.version, out _))
                throw new InvalidOperationException($"No compatible published release of {id} is available for this Unity version.");
            foreach (var dependency in package.requires)
            {
                Visit(dependency.id, result, visiting, choose);
                if (choose != null && !result[dependency.id].bundle && !Satisfies(result[dependency.id].version, dependency.version))
                    throw new InvalidOperationException($"{id} requires {dependency.id} {dependency.version}.");
            }
            visiting.Remove(id);
            result.Add(id, package);
        }
    }
}
