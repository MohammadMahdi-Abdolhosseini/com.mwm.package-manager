using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;

namespace Mwm.PackageManager.Editor
{
    [InitializeOnLoad]
    internal static class PackageOperation
    {
        private const string StatePath = "ProjectSettings/MwmPackageManager.json";
        private const string JournalPath = "ProjectSettings/MwmPackageManager.pending.json";
        internal const string PackageId = "com.mwm.package-manager";
        internal const string ReleaseUrl = "https://github.com/MohammadMahdi-Abdolhosseini/com.mwm.package-manager/releases";

        private static ListRequest list;
        private static AddAndRemoveRequest mutation;
        private static Journal journal;
        internal static bool Busy => list != null || mutation != null;
        internal static string Message { get; private set; }
        internal static bool HasError { get; private set; }
        internal static bool Ready { get; private set; }
        internal static ProjectSelection Selection { get; private set; }
        internal static Dictionary<string, InstalledPackage> Installed { get; private set; }
        internal static Dictionary<string, string> Direct { get; private set; }
        internal static event Action Changed;

        static PackageOperation()
        {
            EditorApplication.update += Poll;
            EditorApplication.delayCall += Refresh;
        }

        internal static void Refresh()
        {
            if (Busy)
                return;
            Ready = false;
            HasError = false;
            try
            {
                Selection = File.Exists(StatePath) ? Read<ProjectSelection>(StatePath) : new ProjectSelection { schema = 1 };
                Validate(Selection);
                journal = File.Exists(JournalPath) ? Read<Journal>(JournalPath) : null;
                if (journal != null)
                {
                    Validate(journal.Plan.Next);
                    if (journal.Schema != 1 || journal.Plan.Add == null || journal.Plan.Remove == null)
                        throw new InvalidOperationException("The pending package change is unreadable.");
                }
                list = Client.List(offlineMode: true, includeIndirectDependencies: true);
            }
            catch (Exception exception)
            {
                Message = exception.Message;
                HasError = true;
            }
            Changed?.Invoke();
        }

        internal static void Apply(PackagePlan plan)
        {
            if (Busy || !Ready || journal != null)
                return;
            HasError = false;
            try
            {
                var current = ReadDirect();
                if (current.Count != Direct.Count || current.Any(pair =>
                    !Direct.TryGetValue(pair.Key, out var previous) || previous != pair.Value))
                    throw new InvalidOperationException("Project packages changed. Refresh and review the changes again.");

                if (plan.Add.Count == 0 && plan.Remove.Count == 0)
                {
                    Write(StatePath, plan.Next);
                    Selection = plan.Next;
                    Message = "Package selection saved.";
                }
                else
                {
                    var pending = new Journal { Schema = 1, Plan = plan };
                    Write(JournalPath, pending);
                    journal = pending;
                    Ready = false;
                    mutation = Client.AddAndRemove(plan.Add.Values.ToArray(), plan.Remove.ToArray());
                    Message = "Applying package changes…";
                }
            }
            catch (Exception exception)
            {
                Message = exception.Message;
                HasError = true;
            }
            Changed?.Invoke();
        }

        internal static void UpdateManager(Version version)
        {
            if (Busy || !Ready || journal != null)
                return;
            if (!CanReviewUpdate(PackageId, version.ToString()))
            {
                Message = "Install the manager from its Git URL before using this update action.";
                HasError = true;
                Changed?.Invoke();
                return;
            }
            string url = ReleaseIndex.GitUrl(PackageId, new PublishedRelease { tag = "v" + version });
            var plan = new PackagePlan { Next = Selection };
            plan.Add.Add(PackageId, url);
            Apply(plan);
        }

        internal static bool CanReviewUpdate(string id, string availableVersion) =>
            Installed?.TryGetValue(id, out var installed) == true && !installed.Embedded &&
            PackageChangePlanner.IsNewerRelease(installed.Version, availableVersion) &&
            Direct?.TryGetValue(id, out var source) == true && ReleaseIndex.IsCanonicalPin(id, source);

        private static void Poll()
        {
            try
            {
                if (mutation != null && mutation.IsCompleted)
                {
                    Message = mutation.Status == StatusCode.Success ? null : mutation.Error?.message;
                    mutation = null;
                    list = Client.List(offlineMode: true, includeIndirectDependencies: true);
                }
                if (list == null || !list.IsCompleted)
                    return;

                var request = list;
                list = null;
                if (request.Status != StatusCode.Success)
                    throw new InvalidOperationException(request.Error?.message ?? "Could not list Unity packages.");

                Direct = ReadDirect();
                Installed = request.Result.ToDictionary(package => package.name, package => new InstalledPackage
                {
                    Version = package.version,
                    Dependencies = package.dependencies.Select(dependency => new Requirement
                    {
                        id = dependency.name,
                        version = dependency.version
                    }).ToArray(),
                    Embedded = package.source == PackageSource.Embedded
                });
                if (journal != null)
                    Reconcile();
                Ready = true;
                Changed?.Invoke();
            }
            catch (Exception exception)
            {
                Ready = false;
                Message = exception.Message;
                HasError = true;
                Changed?.Invoke();
            }
        }

        private static void Reconcile()
        {
            var plan = journal.Plan;
            bool Present(KeyValuePair<string, string> item) =>
                Direct.TryGetValue(item.Key, out var source) && source == item.Value &&
                Installed.TryGetValue(item.Key, out var package) && !package.Embedded;
            bool completed = plan.Add.All(Present) && plan.Remove.All(id => !Direct.ContainsKey(id));
            var next = new ProjectSelection
            {
                schema = 1,
                roots = completed ? plan.Next.roots : Selection.roots,
                owned = Selection.owned.Concat(plan.Next.owned).Where(Present)
                    .GroupBy(entry => entry.Key).ToDictionary(group => group.Key, group => group.Last().Value)
            };
            Write(StatePath, next);
            Selection = next;
            File.Delete(JournalPath);
            journal = null;
            Message = completed ? "Packages updated." :
                (Message ?? "Some changes did not complete.") + " Review the installed packages and retry.";
            HasError = !completed;
        }

        private static Dictionary<string, string> ReadDirect()
        {
            var manifest = JObject.Parse(File.ReadAllText("Packages/manifest.json"));
            return manifest["dependencies"].ToObject<Dictionary<string, string>>();
        }

        private static T Read<T>(string path) => JsonConvert.DeserializeObject<T>(File.ReadAllText(path));

        private static void Validate(ProjectSelection state)
        {
            if (state == null || state.schema != 1 || state.roots == null || state.owned == null)
                throw new InvalidOperationException("MWM package state is invalid. Restore the ProjectSettings state file before applying changes.");
        }

        private static void Write(string path, object value)
        {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(value, Formatting.Indented));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }

        private sealed class Journal
        {
            public int Schema;
            public PackagePlan Plan;
        }
    }
}
