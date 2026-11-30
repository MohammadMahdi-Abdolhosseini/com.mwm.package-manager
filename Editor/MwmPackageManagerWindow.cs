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
        private readonly Dictionary<UnityWebRequestAsyncOperation, Entry> releaseChecks = new();
        private string releaseError;
        private ScrollView packages;
        private ScrollView details;
        private Label status;
        private VisualElement statusIcon;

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
                CheckForUpdates();
            }) { tooltip = "Refresh packages and check for releases" };
            refresh.AddToClassList("mwm-refresh");
            refresh.Add(EditorIcon("Refresh", "↻"));
            header.Add(refresh);
            managerUpdate = new ToolbarButton(() =>
            {
                if (availableVersion != null)
                    PackageOperation.UpdateManager(availableVersion);
            });
            managerUpdate.style.display = DisplayStyle.None;
            header.Add(managerUpdate);
            var manager = new ToolbarMenu { text = "Manager" };
            manager.menu.AppendAction("Manager releases", _ => Application.OpenURL(PackageOperation.ReleaseUrl));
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
            status.AddToClassList("mwm-status-text");
            var footer = new VisualElement();
            footer.AddToClassList("mwm-status");
            statusIcon = new VisualElement();
            statusIcon.AddToClassList("mwm-status-icon");
            footer.Add(statusIcon);
            footer.Add(status);
            root.Add(footer);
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
            CheckForUpdates();
        }

        private void OnEnable()
        {
            PackageOperation.Changed += RefreshView;
            DotweenSetup.Changed += RefreshView;
        }
        private void OnDisable()
        {
            PackageOperation.Changed -= RefreshView;
            DotweenSetup.Changed -= RefreshView;
            foreach (var operation in releaseChecks.Keys)
            {
                operation.completed -= CompleteReleaseCheck;
                operation.webRequest.Abort();
                operation.webRequest.Dispose();
            }
            releaseChecks.Clear();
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
            RenderManagerUpdate();
            RenderStatus();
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
                        version, "mwm-row-version");
                    metadata.pickingMode = PickingMode.Ignore;
                    metadata.EnableInClassList("mwm-installed", installed != null);
                    row.Add(item);
                    row.Add(metadata);
                    if (hasUpdate || installed != null || (entry.bundle && IsSelectedRoot(entry)))
                    {
                        var icon = EditorIcon(hasUpdate ? "Download-Available" : "TestPassed", hasUpdate ? "↑" : "✓");
                        icon.AddToClassList("mwm-row-icon");
                        row.Add(icon);
                    }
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

        private static bool IsManaged(Entry entry, InstalledPackage installed) =>
            installed?.Embedded != true &&
            PackageOperation.Selection?.owned.TryGetValue(entry.id, out var source) == true &&
            PackageOperation.Direct?.TryGetValue(entry.id, out var direct) == true && source == direct;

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
                    details.Add(StyledLabel(IsManaged(selected, installed)
                        ? "Migrate this bundle to review removal of its legacy package."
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

            if (PackageOperation.Ready && !PackageOperation.Busy && !DotweenSetup.Busy && releaseChecks.Count == 0)
            {
                bool tracked = IsSelectedRoot(selected);
                var actions = new VisualElement();
                actions.AddToClassList("mwm-actions");
                string primary = null;
                if (selected.bundle)
                {
                    if (!tracked)
                        primary = "Install bundle";
                    else if (installed != null && IsManaged(selected, installed))
                        primary = "Migrate bundle";
                    else
                    {
                        var members = planner.GetBundleMembers(selected);
                        if (members.Any(member => GetInstalled(member) == null))
                            primary = "Install missing packages";
                        else if (members.Any(member => CanUpdate(member, GetInstalled(member))))
                            primary = "Update bundle";
                    }
                }
                else if (installed == null)
                    primary = "Install";
                else if (CanUpdate(selected, installed))
                    primary = $"Update to {selected.version}";

                if (primary != null)
                    actions.Add(new Button(() => Plan(false, !selected.bundle && installed != null)) { text = primary });
                if (tracked)
                    actions.Add(new Button(() => Plan(true)) { text = "Remove" });
                if (actions.childCount > 0)
                    details.Add(actions);
            }

            if (selected.requires.Length > 0 || selected.dotween)
            {
                details.Add(StyledLabel("Dependencies", "mwm-section-title"));
                foreach (var dependency in selected.requires)
                    details.Add(StyledLabel($"{dependency.id} ≥ {dependency.version}", "mwm-copy"));
                if (selected.dotween)
                    details.Add(new HelpBox(DotweenSetup.IsReady
                        ? "DOTween UI and Sprite modules are ready."
                        : "Apply sets up DOTween with the required UI and Sprite modules before installing this package.",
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
            bool setupDotween = selected.dotween && preview.Next.roots.Contains(selected.id) && !DotweenSetup.IsReady;
            if (setupDotween)
                review.Add(StyledLabel("Set up DOTween (download the official free release if missing)", "mwm-copy"));
            foreach (var entry in preview.Add)
            {
                bool update = PackageOperation.Direct.ContainsKey(entry.Key);
                review.Add(ChangeRow((update ? "Update " : "Add ") + entry.Key,
                    update ? "↑" : "+", update ? "mwm-change-update" : "mwm-change-add"));
            }
            foreach (var id in preview.Remove)
                review.Add(ChangeRow("Remove " + id, "−", "mwm-change-remove"));
            if (preview.Add.Count == 0 && preview.Remove.Count == 0)
                review.Add(StyledLabel("No package files will change.", "mwm-copy"));
            var apply = new Button(() =>
            {
                actionError = null;
                if (setupDotween)
                    DotweenSetup.Apply(preview);
                else
                {
                    applying = selected;
                    PackageOperation.Apply(preview);
                }
            }) { text = "Apply" };
            apply.AddToClassList("mwm-apply");
            review.Add(apply);
        }

        private static VisualElement ChangeRow(string text, string symbol, string className)
        {
            var row = new VisualElement();
            row.AddToClassList("mwm-change");
            row.Add(StyledLabel(symbol, "mwm-change-symbol"));
            row.Add(StyledLabel(text, "mwm-copy"));
            row.AddToClassList(className);
            return row;
        }

        private static bool CanUpdate(Entry entry, InstalledPackage installed) =>
            HasUpdate(entry, installed) && IsManaged(entry, installed);

        private void Plan(bool remove, bool keepSelection = false)
        {
            try
            {
                var roots = new HashSet<string>(PackageOperation.Selection.roots);
                if (remove)
                    roots.Remove(selected.id);
                else if (!keepSelection)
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

        private void CheckForUpdates()
        {
            if (releaseChecks.Count != 0 || entries == null)
                return;

            releaseError = null;
            if (managerVersion != null)
                RequestRelease("MohammadMahdi-Abdolhosseini/com.mwm.package-manager", null);
            foreach (var entry in entries)
            {
                if (entry.bundle || !Uri.TryCreate(entry.url, UriKind.Absolute, out var source) ||
                    source.Host != "github.com" || !source.AbsolutePath.EndsWith(".git", StringComparison.Ordinal) ||
                    source.Fragment != $"#v{entry.version}")
                    continue;

                string repository = source.AbsolutePath.TrimStart('/');
                RequestRelease(repository.Substring(0, repository.Length - ".git".Length), entry);
            }
            RefreshView();
        }

        private void RequestRelease(string repository, Entry entry)
        {
            var request = UnityWebRequest.Get($"https://api.github.com/repos/{repository}/releases/latest");
            request.timeout = 10;
            request.SetRequestHeader("Accept", "application/vnd.github+json");
            var operation = request.SendWebRequest();
            releaseChecks.Add(operation, entry);
            operation.completed += CompleteReleaseCheck;
        }

        private void CompleteReleaseCheck(AsyncOperation operation)
        {
            var check = (UnityWebRequestAsyncOperation)operation;
            Entry entry = releaseChecks[check];
            releaseChecks.Remove(check);
            using var request = check.webRequest;
            try
            {
                if (request.responseCode == 404 && entry != null)
                    return;
                if (request.result != UnityWebRequest.Result.Success)
                    throw new InvalidOperationException(request.error);

                var data = Newtonsoft.Json.Linq.JObject.Parse(request.downloadHandler.text);
                string tag = (string)data["tag_name"];
                if (string.IsNullOrEmpty(tag) || !tag.StartsWith("v", StringComparison.Ordinal) ||
                    !Version.TryParse(tag.Substring(1), out var version) || version.Build < 0 ||
                    version.Revision >= 0 || tag != $"v{version}")
                    throw new InvalidOperationException("The latest release has an unsupported version tag.");

                if (entry == null)
                    availableVersion = version > managerVersion ? version : null;
                else if (version > Version.Parse(entry.version))
                {
                    entry.url = new UriBuilder(entry.url) { Fragment = tag }.Uri.AbsoluteUri;
                    entry.version = version.ToString();
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is JsonException)
            {
                releaseError ??= $"{entry?.title ?? "MWM Package Manager"}: {exception.Message}";
            }
            finally
            {
                if (releaseChecks.Count == 0)
                    RefreshView();
            }
        }

        private void RenderManagerUpdate()
        {
            bool checking = releaseChecks.Count != 0;
            refresh.SetEnabled(!checking && !PackageOperation.Busy && !DotweenSetup.Busy);
            managerUpdate.style.display = availableVersion != null && !checking ? DisplayStyle.Flex : DisplayStyle.None;
            managerUpdate.text = $"Update to {availableVersion}";
            managerUpdate.tooltip = $"Update MWM Package Manager from {managerVersion} to {availableVersion}";
            managerUpdate.SetEnabled(PackageOperation.Ready && !PackageOperation.Busy && !DotweenSetup.Busy);
        }

        private void RenderStatus()
        {
            string message = PackageOperation.Message;
            status.text = PackageOperation.Busy ? "Working with Unity Package Manager…" :
                PackageOperation.HasError ? (actionError == message ? "" : message) :
                DotweenSetup.Busy ? "Setting up DOTween…" :
                DotweenSetup.Error != null ? DotweenSetup.Error :
                releaseChecks.Count != 0 ? "Checking for package updates…" :
                releaseError != null ? "Some release checks failed. Refresh to retry." :
                message ?? "";
            status.tooltip = releaseError ?? "Package operation status";
            bool working = PackageOperation.Busy || DotweenSetup.Busy || releaseChecks.Count != 0;
            bool error = !working && (PackageOperation.HasError || DotweenSetup.Error != null || releaseError != null);
            status.EnableInClassList("mwm-status-error", error);
            statusIcon.Clear();
            statusIcon.style.display = string.IsNullOrEmpty(status.text) ? DisplayStyle.None : DisplayStyle.Flex;
            if (!string.IsNullOrEmpty(status.text))
                statusIcon.Add(error ? EditorIcon("console.erroricon.sml", "!") :
                    working ? EditorIcon("Refresh", "↻") : EditorIcon("TestPassed", "✓"));
        }

        private static VisualElement EditorIcon(string name, string fallback)
        {
            var texture = EditorGUIUtility.FindTexture(name);
            VisualElement icon = texture != null
                ? new Image { image = texture, scaleMode = ScaleMode.ScaleToFit }
                : new Label(fallback);
            icon.AddToClassList("mwm-icon");
            icon.pickingMode = PickingMode.Ignore;
            return icon;
        }

        private static Label StyledLabel(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            return label;
        }
    }
}
