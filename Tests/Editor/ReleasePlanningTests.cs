using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Mwm.PackageManager.Editor.Tests
{
    public sealed class ReleasePlanningTests
    {
        private const string PackageId = "com.mwm.example";
        private const string DependencyId = "com.mwm.dependency";
        private const string BundleId = "com.mwm.bundle.example";
        private const string Remote = "https://github.com/MohammadMahdi-Abdolhosseini/";

        [Test]
        public void ExplicitExternalUpdateChangesOnlyThePinAndKeepsOwnership()
        {
            var planner = new PackageChangePlanner(new[] { Package(PackageId, "1.10.0") });
            var plan = planner.Build(new ProjectSelection { schema = 1 }, Array.Empty<string>(),
                new Dictionary<string, string> { [PackageId] = Pin(PackageId, "1.2.0") },
                Installed(PackageId, "1.2.0"), approvedUpdateId: PackageId);
            Assert.That(plan.Add[PackageId], Is.EqualTo(Pin(PackageId, "1.10.0")));
            Assert.That(plan.Next.owned, Is.Empty);
            Assert.That(plan.Next.roots, Is.Empty);
        }

        [TestCase("https://github.com/other/com.mwm.example.git#v1.2.0", false)]
        [TestCase(Remote + PackageId + ".git#main", false)]
        [TestCase(Remote + PackageId + ".git#v1.2.0", true)]
        [TestCase("1.2.0", false)]
        public void ExplicitExternalUpdateRejectsOtherSources(string source, bool embedded)
        {
            var planner = new PackageChangePlanner(new[] { Package(PackageId, "1.10.0") });
            var installed = Installed(PackageId, "1.2.0");
            installed[PackageId].Embedded = embedded;
            Assert.That(() => planner.Build(new ProjectSelection { schema = 1 }, Array.Empty<string>(),
                new Dictionary<string, string> { [PackageId] = source }, installed, approvedUpdateId: PackageId),
                Throws.InvalidOperationException);
        }

        [TestCase("1.10.0")]
        [TestCase("1.11.0")]
        public void ExplicitExternalUpdateRejectsEqualOrNewerInstalls(string version)
        {
            var planner = new PackageChangePlanner(new[] { Package(PackageId, "1.10.0") });
            Assert.That(() => planner.Build(new ProjectSelection { schema = 1 }, Array.Empty<string>(),
                new Dictionary<string, string> { [PackageId] = Pin(PackageId, version) }, Installed(PackageId, version),
                approvedUpdateId: PackageId), Throws.InvalidOperationException);
        }

        [TestCase(null, "No compatible published release")]
        [TestCase("1.9.0", "requires com.mwm.dependency 1.10.0")]
        public void MissingDependencyBlocksThatPlanWithoutHidingOtherEntries(string version, string reason)
        {
            var planner = new PackageChangePlanner(new[]
            {
                Package(PackageId, "1.0.0", new Requirement { id = DependencyId, version = "1.10.0" }),
                Package(DependencyId, version),
                new Entry { id = BundleId, bundle = true, requires = new[] { new Requirement { id = PackageId, version = "1.0.0" } } }
            });
            Assert.That(planner.GetBundleMembers(new Entry { id = BundleId }).Count(), Is.EqualTo(2));
            Assert.That(() => planner.Build(new ProjectSelection { schema = 1 }, new[] { BundleId },
                new Dictionary<string, string>(), new Dictionary<string, InstalledPackage>()),
                Throws.InvalidOperationException.With.Message.Contains(reason));
        }

        [Test]
        public void OtherInstallsCanProceedWhenAnIndependentRootHasANewerAvailableRelease()
        {
            var planner = new PackageChangePlanner(new[] { Package(PackageId, "1.10.0"), Package(DependencyId, "2.0.0") });
            var plan = planner.Build(new ProjectSelection { schema = 1, roots = new List<string> { PackageId } },
                new[] { PackageId, DependencyId }, new Dictionary<string, string> { [PackageId] = Pin(PackageId, "1.2.0") },
                Installed(PackageId, "1.2.0"));
            Assert.That(plan.Add.Keys, Is.EquivalentTo(new[] { DependencyId }));
        }

        [Test]
        public void KeepsInstalledRootAfterItsPublishedReleaseIsWithdrawn()
        {
            var planner = new PackageChangePlanner(new[] { Package(PackageId, null), Package(DependencyId, "2.0.0") });
            var oldPin = Pin(PackageId, "1.2.0");
            var state = new ProjectSelection { schema = 1, owned = new Dictionary<string, string> { [PackageId] = oldPin } };
            var plan = planner.Build(state, new[] { PackageId, DependencyId },
                new Dictionary<string, string> { [PackageId] = oldPin }, Installed(PackageId, "1.2.0"));
            Assert.That(plan.Add.Keys, Is.EquivalentTo(new[] { DependencyId }));
            Assert.That(plan.Next.owned[PackageId], Is.EqualTo(oldPin));
        }

        [Test]
        public void PreservesNewerIndirectDependencyAndItsActualRequirements()
        {
            var planner = new PackageChangePlanner(new[]
            {
                Package(PackageId, "1.0.0", new Requirement { id = DependencyId, version = "1.0.0" }),
                Package(DependencyId, "1.0.0", new Requirement { id = "com.mwm.unavailable", version = "1.0.0" }),
                Package("com.mwm.unavailable", null)
            });
            var plan = planner.Build(new ProjectSelection { schema = 1 }, new[] { PackageId },
                new Dictionary<string, string>(), Installed(DependencyId, "2.0.0"));
            Assert.That(plan.Add.Keys, Is.EquivalentTo(new[] { PackageId }));
            Assert.That(plan.Next.owned.Keys, Is.EquivalentTo(new[] { PackageId }));
        }

        [Test]
        public void ReviewingOneUpdateKeepsAnUnrelatedManagedRootAtItsExistingVersion()
        {
            var planner = new PackageChangePlanner(new[] { Package(PackageId, "1.10.0"), Package(DependencyId, "2.0.0") });
            string existing = Pin(DependencyId, "1.0.0");
            var state = new ProjectSelection { schema = 1, roots = new List<string> { DependencyId } };
            state.owned.Add(DependencyId, existing);
            var installed = Installed(PackageId, "1.2.0");
            installed.Add(DependencyId, new InstalledPackage { Version = "1.0.0" });
            var direct = new Dictionary<string, string> { [PackageId] = Pin(PackageId, "1.2.0"), [DependencyId] = existing };
            var plan = planner.Build(state, state.roots, direct, installed, approvedUpdateId: PackageId);
            Assert.That(plan.Add.Keys, Is.EquivalentTo(new[] { PackageId }));
            Assert.That(plan.Next.owned[DependencyId], Is.EqualTo(existing));
        }

        private static Entry Package(string id, string version, params Requirement[] requirements) =>
            new() { id = id, version = version, url = version == null ? null : Pin(id, version), requires = requirements };

        private static string Pin(string id, string version) => Remote + id + ".git#v" + version;

        private static Dictionary<string, InstalledPackage> Installed(string id, string version) =>
            new() { [id] = new InstalledPackage { Version = version } };
    }
}
