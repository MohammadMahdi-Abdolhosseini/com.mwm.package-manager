using System;
using System.IO;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace Mwm.PackageManager.Editor.Tests
{
    public sealed class ReleaseIndexTests
    {
        private const string PackageId = "com.mwm.example";
        private const string Payload = @"{
            'schema':1,'generatedAtUtc':'2026-12-06T00:00:00Z',
            'packages':[{'id':'com.mwm.example','title':'Example','releases':[
                {'version':'1.2.0','tag':'v1.2.0','minimumUnity':'6000.0','requires':[]},
                {'version':'1.10.0','tag':'v1.10.0','minimumUnity':'6000.4.11f1','requires':[]}
            ]}],'bundles':[]}";
        private static readonly DateTimeOffset CheckedAt = new(2026, 12, 6, 1, 0, 0, TimeSpan.Zero);
        private string directory;
        private Action<string, string> pending;
        private int requests;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "mwm-index-tests", Guid.NewGuid().ToString("N"));
            pending = null;
            requests = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }

        [TestCase("6000.0.25f1", "1.2.0")]
        [TestCase("6000.4.11b1", "1.2.0")]
        [TestCase("6000.4.11f1", "1.10.0")]
        [TestCase("6000.4.12f1", "1.10.0")]
        public void SelectsLatestStableReleaseForEditor(string unity, string version)
        {
            Assert.That(ReleaseIndex.Parse(Payload).SelectRelease(PackageId, unity)?.version, Is.EqualTo(version));
        }

        [TestCase("'schema':1", "'schema':2")]
        [TestCase("'v1.2.0'", "'refs/heads/main'")]
        [TestCase("'com.mwm.example'", "'../untrusted'")]
        [TestCase("'schema':1", "'schema':1,'schema':1")]
        [TestCase("1.10.0", "1.2.0")]
        public void RejectsInvalidSnapshot(string before, string after)
        {
            Assert.That(() => ReleaseIndex.Parse(Payload.Replace(before, after)), Throws.Exception);
        }

        [Test]
        public void CoalescesChecksAndKeepsLastSnapshotWhenRefreshFails()
        {
            var service = CreateService();
            service.EnsureChecked();
            service.EnsureChecked();
            service.Refresh();
            Assert.That(requests, Is.EqualTo(1));
            pending(Payload, null);
            var snapshot = service.Current;
            Assert.That(service.LastCheckedUtc, Is.EqualTo(CheckedAt));

            service.Refresh();
            pending("{}", null);
            Assert.That(service.Current, Is.SameAs(snapshot));
            Assert.That(service.Error, Is.Not.Empty);
            Assert.That(service.LastCheckedUtc, Is.EqualTo(CheckedAt));
            Assert.That(CreateService().Current, Is.Not.Null);
            Assert.That(requests, Is.EqualTo(2));
        }

        [Test]
        public void HandlesOfflineColdStartAndCorruptCache()
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(CachePath, "broken JSON");
            var service = CreateService();
            Assert.That(service.Current, Is.Null);
            service.Refresh();
            pending(null, "Connection error");
            Assert.That(service.LastCheckedUtc, Is.Null);
            Assert.That(service.Error, Is.EqualTo("Connection error"));
            service.Refresh();
            pending(Payload, null);
            Assert.That(service.Current, Is.Not.Null);
            Assert.That(service.Error, Is.Null);
        }

        [TestCase(PackageId, "1.2.0", PackageSource.Git, "1.10.0")]
        [TestCase(PackageId, "1.10.0", PackageSource.Git, null)]
        [TestCase(PackageId, "1.2.0", PackageSource.Registry, null)]
        [TestCase("com.unity.fixture", "1.2.0", PackageSource.Git, null)]
        public void NativeNoticeOnlyReportsNewerReleasesForSelectedGitPackages(
            string id, string installed, PackageSource source, string available)
        {
            var update = MwmPackageManagerExtension.AvailableUpdate(ReleaseIndex.Parse(Payload), id, installed, source, "6000.4.11f1");
            Assert.That(update?.version, Is.EqualTo(available));
        }

        private string CachePath => Path.Combine(directory, "releases-v1.json");

        private ReleaseIndexService CreateService() => new(CachePath, callback =>
        {
            requests++;
            pending = callback;
        }, () => CheckedAt);
    }
}
