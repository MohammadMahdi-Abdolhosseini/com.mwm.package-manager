using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Mwm.PackageManager.Editor
{
    [InitializeOnLoad]
    internal sealed class MwmPackageManagerExtension : IPackageManagerExtension
    {
        private static ReleaseIndexService Releases => ReleaseIndexService.Shared;
        private VisualElement content;
        private HelpBox notice;
        private Button review;
        private UnityEditor.PackageManager.PackageInfo selected;

        static MwmPackageManagerExtension() => PackageManagerExtensions.RegisterExtension(new MwmPackageManagerExtension());

        public VisualElement CreateExtensionUI()
        {
            if (content != null)
                return content;

            content = new VisualElement { name = "mwm-release-notice" };
            content.style.marginTop = 8;
            notice = new HelpBox("", HelpBoxMessageType.Info);
            review = new Button(() =>
            {
                if (selected != null)
                    MwmPackageManagerWindow.OpenUpdateReview(selected.name);
            }) { text = "Review update" };
            review.style.alignSelf = Align.FlexStart;
            content.Add(notice);
            content.Add(review);
            content.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Releases.Changed += Render;
                PackageOperation.Changed += Render;
                CheckSelectedPackage();
                Render();
            });
            content.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                Releases.Changed -= Render;
                PackageOperation.Changed -= Render;
            });
            Render();
            return content;
        }

        public void OnPackageSelectionChange(UnityEditor.PackageManager.PackageInfo packageInfo)
        {
            selected = packageInfo;
            CheckSelectedPackage();
            Render();
        }

        public void OnPackageAddedOrUpdated(UnityEditor.PackageManager.PackageInfo packageInfo)
        {
            ScheduleInstalledRefresh();
            if (selected?.name == packageInfo.name)
                OnPackageSelectionChange(packageInfo);
        }

        public void OnPackageRemoved(UnityEditor.PackageManager.PackageInfo packageInfo)
        {
            ScheduleInstalledRefresh();
            if (selected?.name == packageInfo.name)
                OnPackageSelectionChange(null);
        }

        private static void ScheduleInstalledRefresh()
        {
            EditorApplication.delayCall -= PackageOperation.Refresh;
            EditorApplication.delayCall += PackageOperation.Refresh;
        }

        internal static PublishedRelease AvailableUpdate(ReleaseIndex index, string id, string installed,
            PackageSource source, string unityVersion)
        {
            if (source != PackageSource.Git)
                return null;
            var available = index?.SelectRelease(id, unityVersion);
            return PackageChangePlanner.IsNewerRelease(installed, available?.version) ? available : null;
        }

        private void CheckSelectedPackage()
        {
            if (selected?.source == PackageSource.Git && selected.name.StartsWith("com.mwm.", System.StringComparison.Ordinal))
                Releases.EnsureChecked();
        }

        private void Render()
        {
            if (content == null)
                return;
            var available = selected == null ? null : AvailableUpdate(Releases.Current, selected.name, selected.version,
                selected.source, Application.unityVersion);
            content.style.display = available == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (available == null)
                return;

            bool canReview = PackageOperation.CanReviewUpdate(selected.name, available.version);
            notice.text = $"MWM update available · v{selected.version} → v{available.version}";
            if (Releases.Error != null)
                notice.text += $"\nShowing cached releases · checked {Releases.CheckedText}";
            review.style.display = canReview ? DisplayStyle.Flex : DisplayStyle.None;
            review.SetEnabled(PackageOperation.Ready && !Releases.IsChecking && !DotweenSetup.Busy);
        }
    }
}
