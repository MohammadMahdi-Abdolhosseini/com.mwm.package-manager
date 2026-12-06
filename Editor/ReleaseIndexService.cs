using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine.Networking;

namespace Mwm.PackageManager.Editor
{
    internal sealed class ReleaseIndexService
    {
        private const string IndexUrl = "https://mohammadmahdi-abdolhosseini.github.io/com.mwm.package-manager/releases-v1.json";
        private const string CachePath = "Library/MwmPackageManager/releases-v1.json";
        private const int TimeoutSeconds = 15;

        internal static ReleaseIndexService Shared { get; } = new(CachePath, Fetch, () => DateTimeOffset.UtcNow);
        private readonly string cachePath;
        private readonly Action<Action<string, string>> fetch;
        private readonly Func<DateTimeOffset> utcNow;
        private bool checkedThisDomain;

        internal ReleaseIndex Current { get; private set; }
        internal DateTimeOffset? LastCheckedUtc { get; private set; }
        internal bool IsChecking { get; private set; }
        internal string Error { get; private set; }
        internal string CheckedText => LastCheckedUtc?.ToLocalTime().ToString("g");
        internal event Action Changed;

        internal ReleaseIndexService(string cachePath, Action<Action<string, string>> fetch, Func<DateTimeOffset> utcNow)
        {
            this.cachePath = cachePath;
            this.fetch = fetch;
            this.utcNow = utcNow;
            try
            {
                if (File.Exists(cachePath))
                {
                    var cache = JsonConvert.DeserializeObject<CacheRecord>(File.ReadAllText(cachePath));
                    if (cache?.Payload != null && cache.CheckedAt != default)
                    {
                        Current = ReleaseIndex.Parse(cache.Payload);
                        LastCheckedUtc = cache.CheckedAt;
                    }
                }
            }
            catch (Exception exception) when (IsReadError(exception))
            {
                Error = "The cached release index could not be read.";
            }
        }

        internal void EnsureChecked()
        {
            if (!checkedThisDomain)
                Refresh();
        }

        internal void Refresh()
        {
            if (IsChecking)
                return;
            checkedThisDomain = true;
            IsChecking = true;
            Error = null;
            Changed?.Invoke();
            fetch(Complete);
        }

        private void Complete(string payload, string error)
        {
            Error = error;
            if (error == null)
            {
                try
                {
                    var snapshot = ReleaseIndex.Parse(payload);
                    var checkedAt = utcNow();
                    Current = snapshot;
                    LastCheckedUtc = checkedAt;
                    WriteCache(new CacheRecord { Payload = payload, CheckedAt = checkedAt });
                }
                catch (Exception exception) when (IsReadError(exception))
                {
                    Error = exception.Message;
                }
            }
            IsChecking = false;
            Changed?.Invoke();
        }

        private void WriteCache(CacheRecord cache)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
            string temp = cachePath + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(cache));
            if (File.Exists(cachePath))
                File.Replace(temp, cachePath, null);
            else
                File.Move(temp, cachePath);
        }

        private static bool IsReadError(Exception exception) => exception is IOException ||
            exception is UnauthorizedAccessException || exception is JsonException ||
            exception is InvalidOperationException || exception is ArgumentException;

        private static void Fetch(Action<string, string> completed)
        {
            var request = UnityWebRequest.Get(IndexUrl);
            request.timeout = TimeoutSeconds;
            request.redirectLimit = 0;
            var operation = request.SendWebRequest();
            void Abort()
            {
                UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Abort;
                operation.completed -= Finish;
                request.Abort();
                request.Dispose();
            }
            void Finish(UnityEngine.AsyncOperation _)
            {
                UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Abort;
                using (request)
                {
                    if (request.result == UnityWebRequest.Result.Success)
                        completed(request.downloadHandler.text, null);
                    else
                        completed(null, request.error);
                }
            }
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Abort;
            operation.completed += Finish;
        }

        private sealed class CacheRecord
        {
            public string Payload;
            public DateTimeOffset CheckedAt;
        }
    }
}
