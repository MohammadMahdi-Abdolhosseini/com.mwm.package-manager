using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Mwm.PackageManager.Editor
{
    internal sealed class MwmPackageManagerWindow : EditorWindow
    {
        private static ReleaseIndexService Releases => ReleaseIndexService.Shared;
        private Entry[] offlineEntries;
        private ReleaseIndex renderedIndex;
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
        private string pendingReviewId;
        private ScrollView packages;
        private ScrollView details;
        private Label status;
        private VisualElement statusIcon;

        [MenuItem("Tools/MWM/Package Manager")]
        private static void Open() => GetWindow<MwmPackageManagerWindow>("MWM Packages");

        internal static void OpenUpdateReview(string packageId)
        {
            var window = GetWindow<MwmPackageManagerWindow>("MWM Packages");
            window.pendingReviewId = packageId;
            window.RefreshView();
        }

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
                Releases.Refresh();
            }) { tooltip = "Refresh packages and check for releases" };
            refresh.AddToClassList("mwm-refresh");
            refresh.Add(EditorIcon("Refresh", "↻"));
            header.Add(refresh);
            managerUpdate = new ToolbarButton(ReviewManagerUpdate);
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
                var catalog = JsonConvert.DeserializeObject<Catalog>(
                    File.ReadAllText(Path.Combine(info.resolvedPath, "Editor", "Catalog.json")));
                offlineEntries = catalog.entries;
            }
            catch (Exception exception)
            {
                status.text = exception.Message;
                return;
            }
            ReleaseIndexChanged();
            Releases.EnsureChecked();
        }

        private void OnEnable()
        {
            PackageOperation.Changed += RefreshView;
            DotweenSetup.Changed += RefreshView;
            Releases.Changed += ReleaseIndexChanged;
        }
        private void OnDisable()
        {
            PackageOperation.Changed -= RefreshView;
            DotweenSetup.Changed -= RefreshView;
            Releases.Changed -= ReleaseIndexChanged;
        }

        private void ReleaseIndexChanged()
        {
            if (offlineEntries == null)
                return;
            if (entries == null || renderedIndex != Releases.Current)
            {
                string selectedId = selected?.id;
                renderedIndex = Releases.Current;
                entries = renderedIndex?.BuildEntries(Application.unityVersion) ?? offlineEntries;
                planner = new PackageChangePlanner(entries);
                selected = entries.FirstOrDefault(entry => entry.id == selectedId);
                actionError = null;
            }
            RefreshView();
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
            ProcessPendingReview();
        }

        private void ProcessPendingReview()
        {
            if (pendingReviewId == null || !PackageOperation.Ready || Releases.IsChecking || DotweenSetup.Busy)
                return;
            string id = pendingReviewId;
            pendingReviewId = null;
            if (id == PackageOperation.PackageId)
            {
                ReviewManagerUpdate();
                return;
            }
            var entry = entries.FirstOrDefault(item => item.id == id);
            if (entry == null)
                return;
            search.value = "";
            Select(entry);
            if (CanUpdate(entry, GetInstalled(entry)))
                Plan(false, true);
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
                    string version = installed?.Version ?? (renderedIndex == null ? null : entry.version);
                    bool hasUpdate = HasUpdate(entry, installed);
                    string state = entry.bundle ? BundleState(entry) :
                        installed == null ? version == null ? "Release unavailable" : "Available" : hasUpdate ? "Update available" : "Installed";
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

        private bool HasUpdate(Entry entry, InstalledPackage installed) =>
            renderedIndex != null && !entry.bundle && PackageChangePlanner.IsNewerRelease(installed?.Version, entry.version);

        private static bool IsSelectedRoot(Entry entry) =>
            PackageOperation.Selection?.roots.Contains(entry.id) == true;

        private string BundleState(Entry entry)
        {
            if (renderedIndex != null && planner.GetBundleMembers(entry).Any(member => member.version == null && GetInstalled(member) == null))
                return "Bundle has unavailable packages";
            return IsSelectedRoot(entry) ? "Selected catalog bundle" : "Catalog bundle";
        }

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
                string state = installed == null ? "Ready to install" : $"Installed v{installed.Version}";
                if (HasUpdate(selected, installed))
                    state += " · Update available";
                string latest = renderedIndex == null ? "Published releases unknown" : selected.version == null
                    ? "No compatible published release" : $"Latest compatible release v{selected.version}";
                details.Add(StyledLabel(installed != null || selected.version != null && renderedIndex != null
                    ? $"{state}   ·   {latest}" : latest, "mwm-version"));
                if (HasUpdate(selected, installed) && !CanUpdate(selected, installed))
                    details.Add(StyledLabel("This installation uses a project-managed source. Review it in Unity Package Manager.", "mwm-note"));
            }

            if (PackageOperation.Ready && !PackageOperation.Busy && !DotweenSetup.Busy && !Releases.IsChecking)
            {
                bool tracked = IsSelectedRoot(selected);
                var actions = new VisualElement();
                actions.AddToClassList("mwm-actions");
                string primary = null;
                if (renderedIndex != null && selected.bundle)
                {
                    string bundleIssue = CheckBundle(selected);
                    if (bundleIssue != null)
                        details.Add(new HelpBox(bundleIssue, HelpBoxMessageType.Warning));
                    else if (!tracked)
                        primary = "Install bundle";
                    else if (installed != null && IsManaged(selected, installed))
                        primary = "Migrate bundle";
                    else
                    {
                        var members = planner.GetBundleMembers(selected);
                        if (members.Any(member => GetInstalled(member) == null))
                            primary = "Install missing packages";
                        else if (members.Any(member => HasUpdate(member, GetInstalled(member)) && IsManaged(member, GetInstalled(member))))
                            primary = "Update bundle";
                    }
                }
                else if (renderedIndex != null && !selected.bundle && installed == null && selected.version != null)
                    primary = $"Install v{selected.version}";
                else if (CanUpdate(selected, installed))
                    primary = $"Update to v{selected.version}";

                if (primary != null)
                {
                    var primaryAction = new Button(() => Plan(false, !selected.bundle && installed != null)) { text = primary };
                    if (HasUpdate(selected, installed))
                        primaryAction.AddToClassList("mwm-update");
                    actions.Add(primaryAction);
                }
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
            var displayedPlan = preview;
            bool setupDotween = displayedPlan.Add.ContainsKey("com.mwm.motion.dotween") && !DotweenSetup.IsReady;
            if (setupDotween)
                review.Add(StyledLabel("Set up DOTween (download the official free release if missing)", "mwm-copy"));
            foreach (var entry in preview.Add)
            {
                var target = entries.First(item => item.id == entry.Key);
                var current = GetInstalled(target);
                bool update = current != null;
                string change = update ? $"Update {target.title} from v{current.Version} to v{target.version}" :
                    $"Install {target.title} v{target.version}";
                review.Add(ChangeRow(change,
                    update ? "↑" : "+", update ? "mwm-change-update" : "mwm-change-add"));
            }
            foreach (var id in preview.Remove)
                review.Add(ChangeRow("Remove " + id, "−", "mwm-change-remove"));
            if (preview.Add.Count == 0 && preview.Remove.Count == 0)
                review.Add(StyledLabel("No package files will change.", "mwm-copy"));
            var apply = new Button(() =>
            {
                if (preview != displayedPlan || renderedIndex != Releases.Current)
                    return;
                actionError = null;
                if (setupDotween)
                    DotweenSetup.Apply(displayedPlan);
                else
                {
                    applying = selected;
                    PackageOperation.Apply(displayedPlan);
                }
            }) { text = "Apply" };
            apply.AddToClassList("mwm-apply");
            review.Add(apply);
        }

        private string CheckBundle(Entry bundle)
        {
            try
            {
                var selection = PackageOperation.Selection;
                planner.Build(selection, selection.roots.Append(bundle.id), PackageOperation.Direct,
                    PackageOperation.Installed, actionRootId: bundle.id);
                return null;
            }
            catch (InvalidOperationException exception)
            {
                return exception.Message;
            }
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

        private bool CanUpdate(Entry entry, InstalledPackage installed) => HasUpdate(entry, installed) &&
            (IsManaged(entry, installed) || PackageOperation.CanReviewUpdate(entry.id, entry.version));

        private void Plan(bool remove, bool keepSelection = false)
        {
            try
            {
                var roots = new HashSet<string>(PackageOperation.Selection.roots);
                if (remove)
                    roots.Remove(selected.id);
                else if (!keepSelection)
                    roots.Add(selected.id);
                string reviewedUpdate = keepSelection ? selected.id : null;
                var plan = planner.Build(PackageOperation.Selection, roots, PackageOperation.Direct, PackageOperation.Installed,
                    reviewedUpdate, remove ? null : selected.id);
                if (renderedIndex == null && plan.Add.Count != 0)
                    throw new InvalidOperationException("Refresh published releases before applying changes that install packages.");
                preview = plan;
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

        private PublishedRelease ManagerRelease => renderedIndex?.SelectRelease(PackageOperation.PackageId, Application.unityVersion);

        private void ReviewManagerUpdate()
        {
            var release = ManagerRelease;
            if (release == null || !PackageOperation.Ready || Releases.IsChecking || DotweenSetup.Busy ||
                !PackageOperation.CanReviewUpdate(PackageOperation.PackageId, release.version))
                return;

            string installed = PackageOperation.Installed[PackageOperation.PackageId].Version;
            if (EditorUtility.DisplayDialog("Review MWM Package Manager update",
                    $"Update MWM Package Manager from v{installed} to v{release.version}?", "Apply update", "Cancel") &&
                release == ManagerRelease && !Releases.IsChecking)
                PackageOperation.UpdateManager(Version.Parse(release.version));
        }

        private void RenderManagerUpdate()
        {
            bool ready = PackageOperation.Ready && !Releases.IsChecking && !PackageOperation.Busy && !DotweenSetup.Busy;
            refresh.SetEnabled(!Releases.IsChecking && !PackageOperation.Busy && !DotweenSetup.Busy);
            string version = ManagerRelease?.version;
            bool available = PackageOperation.CanReviewUpdate(PackageOperation.PackageId, version);
            managerUpdate.style.display = available ? DisplayStyle.Flex : DisplayStyle.None;
            managerUpdate.text = $"Update manager to v{version}";
            managerUpdate.tooltip = "Review the MWM Package Manager update";
            managerUpdate.SetEnabled(ready);
        }

        private void RenderStatus()
        {
            string message = PackageOperation.Message;
            status.text = PackageOperation.Busy ? "Working with Unity Package Manager…" :
                PackageOperation.HasError ? (actionError == message ? "" : message) :
                DotweenSetup.Busy ? "Setting up DOTween…" :
                DotweenSetup.Error != null ? DotweenSetup.Error :
                Releases.IsChecking ? "Checking published MWM releases…" :
                Releases.Error != null ? (renderedIndex == null ? "Published releases are unavailable. Refresh to retry." :
                    $"Showing cached releases · checked {Releases.CheckedText}") :
                message ?? (Releases.CheckedText == null ? "" : $"Releases checked {Releases.CheckedText}");
            status.tooltip = Releases.Error ?? "Package operation status";
            bool working = PackageOperation.Busy || DotweenSetup.Busy || Releases.IsChecking;
            bool error = !working && (PackageOperation.HasError || DotweenSetup.Error != null || Releases.Error != null);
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
