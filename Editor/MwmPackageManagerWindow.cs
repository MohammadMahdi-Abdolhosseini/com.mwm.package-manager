using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace Mwm.PackageManager.Editor
{
    internal sealed class MwmPackageManagerWindow : EditorWindow
    {
        private Entry[] entries;
        private Entry selected;
        private PackageChangePlanner planner;
        private PackagePlan preview;
        private string actionError;
        private Entry applying;
        private readonly Dictionary<Button, Entry> rows = new();
        private ToolbarSearchField search;
        private ToolbarButton refresh;
        private ToolbarButton managerUpdate;
        private Version managerVersion;
        private Version availableVersion;
        private UnityWebRequestAsyncOperation releaseCheck;
        private string releaseError;
        private ScrollView packages;
        private ScrollView details;
        private Label status;

        [MenuItem("Tools/MWM/Package Manager")]
        private static void Open() => GetWindow<MwmPackageManagerWindow>("MWM Packages");

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.AddToClassList("mwm-window");
            root.EnableInClassList("mwm-dark", EditorGUIUtility.isProSkin);
            var stylesheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.mwm.package-manager/Editor/MwmPackageManager.uss");
            if (stylesheet != null && !root.styleSheets.Contains(stylesheet))
                root.styleSheets.Add(stylesheet);

            var header = new Toolbar();
            header.AddToClassList("mwm-toolbar");
            search = new ToolbarSearchField { tooltip = "Search by package name or ID" };
            search.AddToClassList("mwm-search");
            search.RegisterValueChangedCallback(_ => RenderList());
            header.Add(search);
            refresh = new ToolbarButton(() =>
            {
                actionError = null;
                PackageOperation.Refresh();
            }) { text = "Refresh" };
            header.Add(refresh);
            managerUpdate = new ToolbarButton(() =>
            {
                if (availableVersion != null)
                    PackageOperation.UpdateManager(availableVersion);
                else
                    CheckForManagerUpdate();
            });
            managerUpdate.style.display = DisplayStyle.None;
            header.Add(managerUpdate);
            var manager = new ToolbarMenu { text = "Manager" };
            manager.menu.AppendAction("Manager releases", _ => Application.OpenURL(PackageOperation.ReleaseUrl));
            manager.menu.AppendAction("Check for update", _ => CheckForManagerUpdate(), _ =>
                managerVersion != null && releaseCheck == null
                    ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            header.Add(manager);
            root.Add(header);

            var columns = new VisualElement();
            columns.AddToClassList("mwm-panes");
            root.Add(columns);
            packages = new ScrollView();
            packages.AddToClassList("mwm-catalog");
            columns.Add(packages);
            details = new ScrollView();
            details.AddToClassList("mwm-details");
            columns.Add(details);
            columns.RegisterCallback<GeometryChangedEvent>(evt =>
                columns.EnableInClassList("mwm-stacked", evt.newRect.width < 540));
            status = new Label { tooltip = "Package operation status" };
            status.AddToClassList("mwm-status");
            root.Add(status);
            refresh.SetEnabled(!PackageOperation.Busy);

            try
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MwmPackageManagerWindow).Assembly);
                Version.TryParse(info.version, out managerVersion);
                var catalog = JsonConvert.DeserializeObject<Catalog>(
                    File.ReadAllText(Path.Combine(info.resolvedPath, "Editor", "Catalog.json")));
                entries = catalog.entries;
                planner = new PackageChangePlanner(entries);
            }
            catch (Exception exception)
            {
                status.text = exception.Message;
                return;
            }
            RefreshView();
            if (managerVersion != null)
                CheckForManagerUpdate();
        }

        private void OnEnable() => PackageOperation.Changed += RefreshView;
        private void OnDisable()
        {
            PackageOperation.Changed -= RefreshView;
            if (releaseCheck == null)
                return;
            releaseCheck.completed -= CompleteReleaseCheck;
            releaseCheck.webRequest.Abort();
            releaseCheck.webRequest.Dispose();
            releaseCheck = null;
        }

        private void RefreshView()
        {
            if (entries == null || packages == null)
                return;
            bool busy = PackageOperation.Busy;
            string message = PackageOperation.Message;
            if (applying != null && !busy)
            {
                if (applying == selected && PackageOperation.HasError)
                    actionError = message;
                applying = null;
            }
            preview = null;
            refresh.SetEnabled(!busy);
            RenderManagerUpdate();
            status.text = busy ? "Working with Unity Package Manager…" :
                PackageOperation.HasError && actionError == message ? "" : message ?? "";
            status.EnableInClassList("mwm-status-error", !busy && PackageOperation.HasError);
            RenderList();
            RenderDetails();
        }

        private void RenderList()
        {
            if (entries == null)
                return;
            var focused = packages.panel?.focusController.focusedElement as Button;
            string focusedId = focused != null && rows.TryGetValue(focused, out var focusedEntry)
                ? focusedEntry.id : null;
            packages.Clear();
            rows.Clear();
            string query = search.value ?? "";
            var matches = entries.Where(entry => entry.title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(entry => entry.title).ToArray();
            if (matches.Length == 0)
            {
                packages.Add(StyledLabel("No matching packages. Try another search.", "mwm-empty"));
                return;
            }
            foreach (var group in matches.GroupBy(entry => entry.bundle).OrderByDescending(group => group.Key))
            {
                packages.Add(StyledLabel(group.Key ? "Bundles" : "Packages", "mwm-group"));
                foreach (var entry in group)
                {
                    var installed = GetInstalled(entry);
                    string version = installed?.Version ?? entry.version;
                    bool hasUpdate = HasUpdate(entry, installed);
                    string state = entry.bundle ? BundleState(entry) :
                        installed == null ? "Available" : hasUpdate ? "Update available" : "Installed";
                    var row = new VisualElement();
                    row.AddToClassList("mwm-row-frame");
                    var item = new Button(() => Select(entry))
                    {
                        text = entry.title,
                        tooltip = entry.bundle ? $"{entry.title}\n{state}" :
                            $"{entry.title} ({entry.id})\n{state} · {version}"
                    };
                    item.AddToClassList("mwm-row");
                    var metadata = StyledLabel(entry.bundle ? (IsSelectedRoot(entry) ? "Selected" : "") :
                        hasUpdate ? $"{version} ↑" : version, "mwm-row-version");
                    metadata.pickingMode = PickingMode.Ignore;
                    metadata.EnableInClassList("mwm-installed", installed != null);
                    row.Add(item);
                    row.Add(metadata);
                    rows.Add(item, entry);
                    packages.Add(row);
                }
            }
            HighlightSelection();
            if (focusedId != null)
                rows.FirstOrDefault(row => row.Value.id == focusedId).Key?.Focus();
        }

        private void Select(Entry entry)
        {
            if (selected == entry)
                return;
            selected = entry;
            preview = null;
            actionError = null;
            HighlightSelection();
            details.scrollOffset = Vector2.zero;
            RenderDetails();
        }

        private void HighlightSelection()
        {
            foreach (var row in rows)
                row.Key.EnableInClassList("mwm-selected", row.Value == selected);
        }

        private static InstalledPackage GetInstalled(Entry entry) =>
            PackageOperation.Installed != null && PackageOperation.Installed.TryGetValue(entry.id, out var installed)
                ? installed : null;

        private static bool HasUpdate(Entry entry, InstalledPackage installed) =>
            !entry.bundle && installed != null && !PackageChangePlanner.Satisfies(installed.Version, entry.version);

        private static bool IsSelectedRoot(Entry entry) =>
            PackageOperation.Selection?.roots.Contains(entry.id) == true;

        private static string BundleState(Entry entry) =>
            IsSelectedRoot(entry) ? "Selected catalog bundle" : "Catalog bundle";

        private void RenderDetails()
        {
            details.Clear();
            if (selected == null)
            {
                details.Add(StyledLabel("Select a package or bundle.", "mwm-empty"));
                return;
            }
            details.Add(StyledLabel(selected.title, "mwm-title"));
            var installed = GetInstalled(selected);
            if (selected.bundle)
            {
                details.Add(StyledLabel(BundleState(selected), "mwm-version"));
                if (installed != null)
                {
                    bool owned = PackageOperation.Selection?.owned.TryGetValue(selected.id, out var source) == true &&
                        PackageOperation.Direct?.TryGetValue(selected.id, out var direct) == true &&
                        source == direct && !installed.Embedded;
                    details.Add(StyledLabel(owned
                        ? "Choose Update to review removal of the legacy bundle package."
                        : "Apply this bundle before removing its legacy package in Unity Package Manager.", "mwm-note"));
                }
            }
            else
            {
                details.Add(StyledLabel(selected.id, "mwm-id"));
                string state = installed == null ? "Available" : $"Installed {installed.Version}";
                if (HasUpdate(selected, installed))
                    state += " · Update available";
                details.Add(StyledLabel($"{state}   ·   Catalog {selected.version}", "mwm-version"));
            }

            if (PackageOperation.Ready && !PackageOperation.Busy)
            {
                bool tracked = IsSelectedRoot(selected);
                var actions = new VisualElement();
                actions.AddToClassList("mwm-actions");
                details.Add(actions);
                actions.Add(new Button(() => Plan(false)) { text = tracked ? "Update" : "Install" });
                if (tracked)
                    actions.Add(new Button(() => Plan(true)) { text = "Remove" });
                else if (installed != null && !selected.bundle)
                    details.Add(StyledLabel("Install adds this package to your MWM selection.", "mwm-note"));
            }

            if (selected.requires.Length > 0 || selected.dotween)
            {
                details.Add(StyledLabel("Dependencies", "mwm-section-title"));
                foreach (var dependency in selected.requires)
                    details.Add(StyledLabel($"{dependency.id} ≥ {dependency.version}", "mwm-copy"));
                if (selected.dotween)
                    details.Add(new HelpBox("Requires DOTween with UI and Sprite modules and generated assembly definitions.",
                        HelpBoxMessageType.Info));
            }
            if (!string.IsNullOrEmpty(actionError))
                details.Add(new HelpBox(actionError, HelpBoxMessageType.Error));
            if (preview == null)
                return;

            var review = new VisualElement();
            review.AddToClassList("mwm-review");
            details.Add(review);
            review.Add(StyledLabel("Proposed changes", "mwm-section-title"));
            foreach (var entry in preview.Add)
                review.Add(StyledLabel((PackageOperation.Direct.ContainsKey(entry.Key) ? "Update " : "Add ") + entry.Key, "mwm-copy"));
            foreach (var id in preview.Remove)
                review.Add(StyledLabel("Remove " + id, "mwm-copy"));
            if (preview.Add.Count == 0 && preview.Remove.Count == 0)
                review.Add(StyledLabel("No package files will change.", "mwm-copy"));
            var apply = new Button(() =>
            {
                applying = selected;
                actionError = null;
                PackageOperation.Apply(preview);
            }) { text = "Apply" };
            apply.AddToClassList("mwm-apply");
            review.Add(apply);
        }

        private void Plan(bool remove)
        {
            try
            {
                if (!remove && selected.dotween && !DotweenAvailable())
                    throw new InvalidOperationException("Install DOTween and generate its assembly definitions before adding DOTween Motion.");
                var roots = new HashSet<string>(PackageOperation.Selection.roots);
                if (remove)
                    roots.Remove(selected.id);
                else
                    roots.Add(selected.id);
                preview = planner.Build(PackageOperation.Selection, roots, PackageOperation.Direct, PackageOperation.Installed);
                actionError = null;
                RenderDetails();
                details.Q<Button>(className: "mwm-apply")?.Focus();
            }
            catch (Exception exception)
            {
                preview = null;
                actionError = exception.Message;
                RenderDetails();
            }
        }

        private static bool DotweenAvailable() =>
            AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "DOTween.Modules");

        private void CheckForManagerUpdate()
        {
            if (releaseCheck != null || managerVersion == null)
                return;
            releaseError = null;
            var request = UnityWebRequest.Get(
                "https://api.github.com/repos/MohammadMahdi-Abdolhosseini/com.mwm.package-manager/releases/latest");
            request.timeout = 10;
            request.SetRequestHeader("Accept", "application/vnd.github+json");
            releaseCheck = request.SendWebRequest();
            releaseCheck.completed += CompleteReleaseCheck;
            RenderManagerUpdate();
        }

        private void CompleteReleaseCheck(AsyncOperation operation)
        {
            using var request = releaseCheck.webRequest;
            releaseCheck = null;
            try
            {
                if (request.result != UnityWebRequest.Result.Success)
                    throw new InvalidOperationException(request.error);

                var data = Newtonsoft.Json.Linq.JObject.Parse(request.downloadHandler.text);
                string tag = (string)data["tag_name"];
                if (string.IsNullOrEmpty(tag) || !tag.StartsWith("v", StringComparison.Ordinal) ||
                    !Version.TryParse(tag.Substring(1), out var version) || version.Build < 0 ||
                    version.Revision >= 0 || tag != $"v{version}")
                    throw new InvalidOperationException("The latest release has an unsupported version tag.");
                availableVersion = version > managerVersion ? version : null;
                if (availableVersion == null && !PackageOperation.Busy &&
                    !PackageOperation.HasError && entries != null)
                    status.text = $"MWM Package Manager {managerVersion} is up to date.";
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is JsonException)
            {
                releaseError = exception.Message;
            }
            RenderManagerUpdate();
        }

        private void RenderManagerUpdate()
        {
            bool checking = releaseCheck != null;
            managerUpdate.style.display = checking || releaseError != null || availableVersion != null
                ? DisplayStyle.Flex : DisplayStyle.None;
            managerUpdate.text = checking ? "Checking for update…" :
                availableVersion != null ? $"Update to {availableVersion}" : "Retry update check";
            managerUpdate.tooltip = releaseError ?? $"Installed manager version: {managerVersion}";
            managerUpdate.SetEnabled(!checking && (availableVersion == null ||
                (PackageOperation.Ready && !PackageOperation.Busy)));
        }

        private static Label StyledLabel(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            return label;
        }
    }
}
