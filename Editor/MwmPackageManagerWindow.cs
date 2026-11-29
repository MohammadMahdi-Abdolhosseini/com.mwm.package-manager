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
        private Entry[] entries;
        private Entry selected;
        private PackageChangePlanner planner;
        private PackagePlan preview;
        private ToolbarSearchField search;
        private ScrollView packages;
        private ScrollView details;
        private Label status;

        [MenuItem("Tools/MWM/Package Manager")]
        private static void Open() => GetWindow<MwmPackageManagerWindow>("MWM Packages");

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = 12;
            root.style.paddingTop = root.style.paddingBottom = 10;
            var header = new Toolbar();
            header.Add(new ToolbarButton(PackageOperation.Refresh) { text = "Refresh" });
            header.Add(new ToolbarButton(() => Application.OpenURL(PackageOperation.ReleaseUrl))
                { text = "Manager releases" });
            header.Add(new ToolbarButton(OpenManagerUpdate) { text = "Update manager" });
            root.Add(header);
            status = new Label { style = { whiteSpace = WhiteSpace.Normal, marginTop = 6, marginBottom = 6 } };
            root.Add(status);

            var columns = new VisualElement { style = { flexGrow = 1 } };
            root.Add(columns);
            var sidebar = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minHeight = 100 } };
            columns.Add(sidebar);
            search = new ToolbarSearchField { tooltip = "Search package names" };
            search.RegisterValueChangedCallback(_ => RenderList());
            sidebar.Add(search);
            packages = new ScrollView { style = { flexGrow = 1 } };
            sidebar.Add(packages);
            details = new ScrollView { style = { flexGrow = 2, flexBasis = 0, paddingLeft = 10, minHeight = 130 } };
            columns.Add(details);
            columns.RegisterCallback<GeometryChangedEvent>(evt =>
                columns.style.flexDirection = evt.newRect.width < 540 ? FlexDirection.Column : FlexDirection.Row);

            try
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MwmPackageManagerWindow).Assembly);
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
        }

        private void OnEnable() => PackageOperation.Changed += RefreshView;
        private void OnDisable() => PackageOperation.Changed -= RefreshView;

        private void RefreshView()
        {
            if (entries == null || packages == null)
                return;
            preview = null;
            status.text = PackageOperation.Busy ? "Working with Unity Package Manager…" : PackageOperation.Message ?? "";
            RenderList();
            RenderDetails();
        }

        private void RenderList()
        {
            if (entries == null)
                return;
            packages.Clear();
            string query = search.value ?? "";
            var matches = entries.Where(entry => entry.title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(entry => entry.title).ToArray();
            if (matches.Length == 0)
            {
                packages.Add(new Label("No matching packages. Try another search."));
                return;
            }
            foreach (var group in matches.GroupBy(entry => entry.bundle).OrderByDescending(group => group.Key))
            {
                packages.Add(Heading(group.Key ? "Bundles" : "Packages", 13));
                foreach (var entry in group)
                {
                    var item = new Button(() =>
                    {
                        selected = entry;
                        preview = null;
                        RenderDetails();
                    }) { text = entry.title, tooltip = entry.id, style = { unityTextAlign = TextAnchor.MiddleLeft } };
                    packages.Add(item);
                }
            }
        }

        private void RenderDetails()
        {
            details.Clear();
            if (selected == null)
            {
                details.Add(new Label("Select a package or bundle."));
                return;
            }
            details.Add(Heading(selected.title, 18));
            details.Add(new Label(selected.id));
            InstalledPackage installed = null;
            if (PackageOperation.Installed != null)
                PackageOperation.Installed.TryGetValue(selected.id, out installed);
            string label = installed == null ? "Available" : "Installed " + installed.Version;
            if (installed != null && !PackageChangePlanner.Satisfies(installed.Version, selected.version))
                label += " · Update available";
            var badge = Heading(label + "   •   Catalog " + selected.version, 12);
            badge.style.color = EditorGUIUtility.isProSkin ? new Color(.50f, .83f, .95f) : new Color(.04f, .35f, .52f);
            details.Add(badge);
            foreach (var dependency in selected.requires)
                details.Add(new Label(dependency.id + " >= " + dependency.version));
            if (selected.dotween)
                details.Add(new HelpBox("Requires DOTween with UI and Sprite modules and generated assembly definitions.", HelpBoxMessageType.Info));
            if (!PackageOperation.Ready || PackageOperation.Busy)
                return;

            bool tracked = PackageOperation.Selection.roots.Contains(selected.id);
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 8 } };
            details.Add(actions);
            actions.Add(new Button(() => Plan(false)) { text = tracked ? "Update" : "Install" });
            if (tracked)
                actions.Add(new Button(() => Plan(true)) { text = "Remove" });
            if (preview == null)
                return;
            details.Add(Heading("Proposed changes", 14));
            foreach (var entry in preview.Add)
                details.Add(new Label((PackageOperation.Direct.ContainsKey(entry.Key) ? "Update " : "Add ") + entry.Key));
            foreach (var id in preview.Remove)
                details.Add(new Label("Remove " + id));
            if (preview.Add.Count == 0 && preview.Remove.Count == 0)
                details.Add(new Label("No package files will change."));
            details.Add(new Button(() => PackageOperation.Apply(preview)) { text = "Apply" });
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
                status.text = "";
                RenderDetails();
            }
            catch (Exception exception)
            {
                preview = null;
                status.text = exception.Message;
                RenderDetails();
            }
        }

        private static bool DotweenAvailable() =>
            AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "DOTween.Modules");

        private void OpenManagerUpdate()
        {
            if (!PackageOperation.Busy && PackageOperation.Ready)
                ManagerUpdateWindow.ShowDialog();
        }

        private static Label Heading(string text, int size) => new Label(text)
        {
            style = { fontSize = size, unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8, marginBottom = 5,
                whiteSpace = WhiteSpace.Normal }
        };
    }
}
