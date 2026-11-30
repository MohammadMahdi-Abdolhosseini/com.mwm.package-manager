using System;
using UnityEditor;
using UnityEngine.UIElements;

namespace Mwm.PackageManager.Editor
{
    internal sealed class ManagerUpdateWindow : EditorWindow
    {
        internal static void ShowDialog()
        {
            var window = CreateInstance<ManagerUpdateWindow>();
            window.titleContent = new UnityEngine.GUIContent("Update MWM Package Manager");
            window.ShowUtility();
        }

        private void CreateGUI()
        {
            var version = new TextField("Release version");
            rootVisualElement.Add(version);
            var status = new HelpBox("", HelpBoxMessageType.Error);
            status.style.display = DisplayStyle.None;
            version.RegisterValueChangedCallback(_ => status.style.display = DisplayStyle.None);
            rootVisualElement.Add(status);
            rootVisualElement.Add(new Button(() =>
            {
                if (!Version.TryParse(version.value, out var release) || release.Build < 0 || release.Revision >= 0)
                {
                    status.text = "Enter a release version such as 0.1.1.";
                    status.style.display = DisplayStyle.Flex;
                    version.Focus();
                    return;
                }
                if (EditorUtility.DisplayDialog("Update MWM Package Manager",
                    $"Install manager release {release} for this project?", "Update", "Cancel"))
                {
                    PackageOperation.UpdateManager(release);
                    Close();
                }
            }) { text = "Update" });
        }
    }
}
