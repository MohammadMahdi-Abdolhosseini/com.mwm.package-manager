using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine.Networking;

namespace Mwm.PackageManager.Editor
{
    [InitializeOnLoad]
    internal static class DotweenSetup
    {
        private const string PendingKey = "Mwm.PackageManager.DotweenSetup";
        private const string Destination = "Assets/Plugins/Demigiant/DOTween";
        private const string ArchiveUrl = "https://dotween.demigiant.com/downloads/DOTween_1_3_045.zip";
        private const string ArchiveHash = "32EBA5C48520A541775D00CB396E18975B83587BA79175DBB878D753725BA5D9";
        private static UnityWebRequest download;
        private static Pending pending;
        internal static bool Busy => pending != null;
        internal static string Error { get; private set; }
        internal static event Action Changed;

        static DotweenSetup()
        {
            string saved = SessionState.GetString(PendingKey, "");
            if (!string.IsNullOrEmpty(saved))
                pending = JsonConvert.DeserializeObject<Pending>(saved);
            EditorApplication.update += Poll;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
        }

        internal static bool IsReady
        {
            get
            {
                var modules = FindAssembly("DOTween.Modules");
                return modules?.GetType("DG.Tweening.DOTweenModuleUI") != null &&
                    modules.GetType("DG.Tweening.DOTweenModuleSprite") != null;
            }
        }

        internal static void Apply(PackagePlan plan)
        {
            if (Busy || !PackageOperation.Ready || PackageOperation.Busy)
                return;

            Error = null;
            if (IsReady)
            {
                PackageOperation.Apply(plan);
                return;
            }

            try
            {
                if (!PackageOperation.Installed.ContainsKey("com.unity.ugui"))
                    throw new InvalidOperationException("Install Unity UI (com.unity.ugui) before setting up DOTween.");

                pending = new Pending
                {
                    Plan = plan,
                    Direct = new Dictionary<string, string>(PackageOperation.Direct),
                    Selection = JsonConvert.SerializeObject(PackageOperation.Selection),
                    Deadline = DateTime.UtcNow.AddMinutes(4)
                };
                if (FindAssembly("DOTween") == null)
                {
                    if (Directory.Exists(Destination) || AssetDatabase.GetAllAssetPaths().Any(path =>
                        path.EndsWith("/DOTween.dll", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("Unity found DOTween files that have not loaded. Resolve DOTween import errors and retry.");

                    download = UnityWebRequest.Get(ArchiveUrl);
                    pending.Imported = true;
                    download.timeout = 45;
                    download.SendWebRequest();
                }
                else
                    SavePending();
                Changed?.Invoke();
            }
            catch (Exception exception)
            {
                Fail(exception.Message);
            }
        }

        private static void Poll()
        {
            if (pending == null)
                return;

            try
            {
                if (DateTime.UtcNow >= pending.Deadline)
                    throw new InvalidOperationException("DOTween setup did not finish compiling. Check the Unity Console and DOTween Utility Panel.");
                if (download != null)
                {
                    if (!download.isDone)
                        return;
                    if (download.result != UnityWebRequest.Result.Success)
                        throw new InvalidOperationException("Could not download DOTween: " + download.error);
                    Import(download.downloadHandler.data);
                    download.Dispose();
                    download = null;
                    SavePending();
                    AssetDatabase.Refresh();
                    return;
                }

                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    !PackageOperation.Ready || PackageOperation.Busy)
                    return;

                if (IsReady)
                {
                    if (pending.Direct.Count != PackageOperation.Direct.Count ||
                        pending.Direct.Any(pair => !PackageOperation.Direct.TryGetValue(pair.Key, out var source) || source != pair.Value) ||
                        pending.Selection != JsonConvert.SerializeObject(PackageOperation.Selection))
                        throw new InvalidOperationException("Project packages changed during DOTween setup. Review the package changes again.");

                    var plan = pending.Plan;
                    Clear();
                    PackageOperation.Apply(plan);
                    Changed?.Invoke();
                    return;
                }

                if (pending.Generated)
                    return;
                if (FindAssembly("DOTween.Modules") != null)
                    throw new InvalidOperationException("Enable the UI and Sprite modules in the DOTween Utility Panel, then retry.");

                var editor = FindAssembly("DOTweenEditor");
                var generator = editor?.GetType("DG.DOTweenEditor.ASMDEFManager")?
                    .GetMethod("CreateAllASMDEF", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (generator == null)
                {
                    if (editor != null)
                        throw new InvalidOperationException("This DOTween version requires its Utility Panel to create assembly definitions. Create them and retry.");
                    return;
                }

                pending.Generated = true;
                SavePending();
                var utility = editor.GetType("DG.DOTweenEditor.UI.DOTweenUtilityWindow");
                var settings = utility?.GetMethod("GetDOTweenSettings", BindingFlags.Public | BindingFlags.Static);
                if (settings == null)
                    throw new InvalidOperationException("Run Setup DOTween in its Utility Panel, then retry.");

                var asset = settings.Invoke(null, null) as UnityEngine.Object;
                bool needsSettings = asset == null;
                if (needsSettings)
                {
                    var connect = utility.GetMethod("ConnectToSource", BindingFlags.NonPublic | BindingFlags.Static);
                    asset = connect?.Invoke(null, new object[] { null, true, false }) as UnityEngine.Object;
                    if (asset == null)
                        throw new InvalidOperationException("DOTween could not create its settings. Run Setup DOTween in its Utility Panel, then retry.");
                }
                if (pending.Imported || needsSettings)
                {
                    var applyModules = editor.GetType("DG.DOTweenEditor.UI.DOTweenUtilityWindowModules")?
                        .GetMethod("ApplyModulesSettings", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                    if (applyModules == null)
                        throw new InvalidOperationException("Open the DOTween Utility Panel and run Setup DOTween, then retry.");
                    applyModules.Invoke(null, null);
                }
                generator.Invoke(null, null);
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogException(exception.GetBaseException());
                Fail(exception.GetBaseException().Message);
            }
        }

        private static void Import(byte[] bytes)
        {
            using var sha = SHA256.Create();
            if (BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "") != ArchiveHash)
                throw new InvalidOperationException("The DOTween archive did not match the expected checksum.");

            string staging = Path.Combine("Library", "MwmDotween-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                zip.ExtractToDirectory(staging);
                Directory.CreateDirectory(Path.GetDirectoryName(Destination));
                Directory.Move(Path.Combine(staging, "DOTween"), Destination);
            }
            finally
            {
                Directory.Delete(staging, true);
            }
        }

        private static Assembly FindAssembly(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => assembly.GetName().Name == name);

        private static void SavePending() =>
            SessionState.SetString(PendingKey, JsonConvert.SerializeObject(pending));

        private static void BeforeReload()
        {
            if (download != null)
                Fail("Unity reloaded while downloading DOTween. Retry the install.");
        }

        private static void Fail(string message)
        {
            Error = message;
            Clear();
            Changed?.Invoke();
        }

        private static void Clear()
        {
            download?.Dispose();
            download = null;
            pending = null;
            SessionState.EraseString(PendingKey);
        }

        private sealed class Pending
        {
            public PackagePlan Plan;
            public Dictionary<string, string> Direct;
            public string Selection;
            public DateTime Deadline;
            public bool Imported;
            public bool Generated;
        }
    }
}
