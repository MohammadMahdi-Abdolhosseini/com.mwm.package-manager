using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Mwm.PackageManager.Editor
{
    internal sealed class ReleaseIndex
    {
        internal const string PoolakeyId = "com.mwm.poolakey.unity";
        private const string PoolakeyTag = "mwm-upm-v0.1.0";
        private const string GitPrefix = "https://github.com/MohammadMahdi-Abdolhosseini/";
        private static readonly Regex PackageId = new(@"\Acom\.mwm\.[a-z0-9]+(?:[.-][a-z0-9]+)*\z");
        private static readonly Regex UnityVersion = new(
            @"\A(?<major>[0-9]{1,4})\.(?<minor>[0-9]{1,4})(?:\.(?<patch>[0-9]{1,4})(?<stage>[abfp])(?<build>[0-9]{1,4}))?\z");

        [JsonProperty] private int schema;
        [JsonProperty] private string generatedAtUtc;
        [JsonProperty] private ReleasePackage[] packages;
        [JsonProperty] private Entry[] bundles;

        internal static ReleaseIndex Parse(string json)
        {
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            var data = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read())
                throw new JsonException("Unexpected data after the release index.");
            var index = data.ToObject<ReleaseIndex>();
            if (index.schema != 1 || index.packages == null || index.packages.Length == 0 || index.bundles == null ||
                !DateTimeOffset.TryParse(index.generatedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidOperationException("The MWM release index format is unsupported.");
            index.Validate();
            return index;
        }

        internal static bool TryStableVersion(string text, out Version version) =>
            Version.TryParse(text, out version) && version.Build >= 0 && version.Revision < 0 && version.ToString() == text;

        internal static string GitUrl(string id, PublishedRelease release) => id == PoolakeyId
            ? GitPrefix + "PoolakeyUnitySdk.git?path=/Packages/com.mwm.poolakey.unity#" + PoolakeyTag
            : GitPrefix + id + ".git#" + release.tag;

        internal static bool IsCanonicalPin(string id, string url)
        {
            if (id == PoolakeyId || url == null || !PackageId.IsMatch(id))
                return false;
            string prefix = GitPrefix + id + ".git#v";
            return url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                TryStableVersion(url.Substring(prefix.Length), out _);
        }

        internal PublishedRelease SelectRelease(string packageId, string unityVersion)
        {
            if (!TryUnityVersion(unityVersion, out var current))
                return null;
            return packages.FirstOrDefault(package => package.id == packageId)?.releases
                .Where(release => TryUnityVersion(release.minimumUnity, out var floor) && current.CompareTo(floor) >= 0)
                .OrderByDescending(release => Version.Parse(release.version)).FirstOrDefault();
        }

        internal Entry[] BuildEntries(string unityVersion)
        {
            var entries = packages.Where(package => package.id != PackageOperation.PackageId).Select(package =>
            {
                var release = SelectRelease(package.id, unityVersion);
                return new Entry
                {
                    id = package.id,
                    title = package.title,
                    version = release?.version,
                    url = release == null ? null : GitUrl(package.id, release),
                    requires = release?.requires ?? Array.Empty<Requirement>(),
                    dotween = package.id == "com.mwm.motion.dotween"
                };
            });
            return entries.Concat(bundles.Select(bundle => new Entry
            {
                id = bundle.id,
                title = bundle.title,
                bundle = true,
                requires = bundle.requires
            })).ToArray();
        }

        private void Validate()
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var package in packages)
            {
                if (package == null || !IsId(package.id) || package.id.StartsWith("com.mwm.bundle.", StringComparison.Ordinal) ||
                    !ids.Add(package.id) || string.IsNullOrWhiteSpace(package.title) || package.releases == null)
                    throw new InvalidOperationException("The release index contains an invalid or duplicate package.");
            }
            foreach (var package in packages)
            {
                var versions = new HashSet<string>(StringComparer.Ordinal);
                foreach (var release in package.releases)
                {
                    if (release == null || !TryStableVersion(release.version, out _) || !versions.Add(release.version) ||
                        !TryUnityVersion(release.minimumUnity, out _) || (package.id == PoolakeyId
                            ? release.version != "0.1.0" || release.tag != PoolakeyTag || release.minimumUnity != "6000.0" ||
                                release.requires?.Length != 0
                            : release.tag != "v" + release.version))
                        throw new InvalidOperationException($"The release index contains an invalid release for {package.id}.");
                    ValidateRequirements(release.requires, ids, package.id);
                }
            }
            var bundleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var bundle in bundles)
            {
                if (bundle == null || !IsId(bundle.id) || !bundle.id.StartsWith("com.mwm.bundle.", StringComparison.Ordinal) ||
                    !bundleIds.Add(bundle.id) || string.IsNullOrWhiteSpace(bundle.title) || bundle.requires?.Length == 0)
                    throw new InvalidOperationException("The release index contains an invalid or duplicate bundle.");
                ValidateRequirements(bundle.requires, ids, bundle.id);
            }
        }

        private static bool IsId(string id) => id != null && PackageId.IsMatch(id);

        private static void ValidateRequirements(Requirement[] requirements, HashSet<string> ids, string owner)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (requirements == null || requirements.Any(requirement => requirement == null || requirement.id == owner ||
                    requirement.id == PackageOperation.PackageId || !ids.Contains(requirement.id) ||
                    !seen.Add(requirement.id) || !TryStableVersion(requirement.version, out _)))
                throw new InvalidOperationException($"The release index contains invalid dependencies for {owner}.");
        }

        private static bool TryUnityVersion(string text, out (int, int, int, int, int) version)
        {
            var match = UnityVersion.Match(text ?? "");
            version = default;
            if (!match.Success)
                return false;
            int Number(string group) => int.TryParse(match.Groups[group].Value, out var value) ? value : 0;
            string stage = match.Groups["stage"].Value;
            version = (Number("major"), Number("minor"), Number("patch"), stage.Length == 0 ? -1 : "abfp".IndexOf(stage, StringComparison.Ordinal), Number("build"));
            return true;
        }
    }

    internal sealed class ReleasePackage
    {
        public string id;
        public string title;
        public PublishedRelease[] releases;
    }

    internal sealed class PublishedRelease
    {
        public string version;
        public string tag;
        public string minimumUnity;
        public Requirement[] requires;
    }
}
