import json
import unittest
from datetime import datetime, timezone

from build_release_index import build_release_index, paginate


def release(tag, **fields):
    return dict({"tag_name": tag, "draft": False, "prerelease": False,
                 "published_at": "2026-12-06T00:00:00Z"}, **fields)


class FakeGitHub:
    def __init__(self):
        self.fail = False
        self.manifest_calls = []

    def releases(self, repo):
        if self.fail:
            raise RuntimeError("GitHub HTTP 403")
        if repo == "com.mwm.unpublished":
            return []
        return [release("v1.2.0"), release("v1.10.0"), release("v2.0.0", draft=True),
                release("v2.1.0-rc.1", prerelease=True)]

    def tag_refs(self, repo):
        return {tag: {"object": {"sha": tag, "type": "commit"}} for tag in ("v1.2.0", "v1.10.0")}

    def manifest(self, repo, git_object):
        version = git_object["sha"][1:]
        self.manifest_calls.append((repo, version))
        return {"name": repo, "version": version, "unity": "6000.0"}


class BuildReleaseIndexTests(unittest.TestCase):
    now = datetime(2026, 12, 6, tzinfo=timezone.utc)
    catalog = {"packages": ["com.mwm.example", "com.mwm.unpublished"], "bundles": [], "fixedPackages": []}

    def test_only_published_stable_versions_in_numeric_order(self):
        result = build_release_index(self.catalog, FakeGitHub(), {}, self.now)
        self.assertEqual(result["schema"], 1)
        self.assertEqual([p["id"] for p in result["packages"]], ["com.mwm.example", "com.mwm.unpublished"])
        self.assertEqual([r["tag"] for r in result["packages"][0]["releases"]], ["v1.10.0", "v1.2.0"])
        self.assertEqual(result["packages"][1]["releases"], [])

    def test_rejects_tag_and_manifest_mismatch(self):
        github = FakeGitHub()
        github.manifest = lambda *_: {"name": "com.mwm.example", "version": "1.0.0"}
        with self.assertRaisesRegex(ValueError, "manifest identity"):
            build_release_index(self.catalog, github, {}, self.now)

    def test_api_errors_propagate(self):
        github = FakeGitHub()
        github.fail = True
        with self.assertRaisesRegex(RuntimeError, "HTTP 403"):
            build_release_index(self.catalog, github, {}, self.now)

    def test_publisher_rejects_empty_bundles_and_uninstallable_dependencies(self):
        bundle = {"id": "com.mwm.bundle.example", "title": "Example bundle", "requires": []}
        with self.assertRaisesRegex(ValueError, "empty bundle"):
            build_release_index(dict(self.catalog, bundles=[bundle]), FakeGitHub(), {}, self.now)
        github = FakeGitHub()
        github.manifest = lambda repo, ref: {"name": repo, "version": ref["sha"][1:], "dependencies": {repo: "1.0.0"}}
        with self.assertRaisesRegex(ValueError, "MWM dependency"):
            build_release_index(self.catalog, github, {}, self.now)

    def test_reuses_verified_metadata_and_removes_withdrawn_releases(self):
        github = FakeGitHub()
        cache = {}
        build_release_index(self.catalog, github, cache, self.now)
        self.assertEqual(len(github.manifest_calls), 2)
        github.releases = lambda repo: [release("v1.2.0")] if repo == "com.mwm.example" else []
        result = build_release_index(self.catalog, github, cache, self.now)
        self.assertEqual(len(github.manifest_calls), 2)
        self.assertEqual([r["tag"] for r in result["packages"][0]["releases"]], ["v1.2.0"])

    def test_pagination_keeps_following_pages(self):
        calls = []

        def request(url):
            calls.append(url)
            return list(range(100)) if url.endswith("page=1") else [100]

        self.assertEqual(list(paginate(request, "https://example.test/releases")), list(range(101)))
        self.assertEqual(len(calls), 2)

    def test_catalog_above_client_rate_limit_is_one_json_document(self):
        catalog = {"packages": [f"com.mwm.fixture-{i}" for i in range(75)], "bundles": [], "fixedPackages": []}
        result = json.loads(json.dumps(build_release_index(catalog, FakeGitHub(), {}, self.now)))
        self.assertEqual(len(result["packages"]), 75)
        self.assertEqual(sum(len(p["releases"]) for p in result["packages"]), 150)


if __name__ == "__main__":
    unittest.main()
