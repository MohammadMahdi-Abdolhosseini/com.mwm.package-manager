import argparse
import base64
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
from urllib.parse import quote
from urllib.request import Request, urlopen


OWNER = "MohammadMahdi-Abdolhosseini"
PACKAGE = re.compile(r"com\.mwm\.[a-z0-9]+(?:[.-][a-z0-9]+)*")
VERSION = re.compile(r"(?:0|[1-9]\d{0,8})(?:\.(?:0|[1-9]\d{0,8})){2}", re.ASCII)
UNITY = re.compile(r"\d{1,4}\.\d{1,4}", re.ASCII)
UNITY_RELEASE = re.compile(r"\d{1,4}[abfp]\d{1,4}", re.ASCII)


def paginate(request, url):
    separator = "&" if "?" in url else "?"
    page_number = 1
    while True:
        page = request(f"{url}{separator}per_page=100&page={page_number}")
        if not isinstance(page, list):
            raise ValueError(f"Expected a list from {url}")
        yield from page
        if len(page) < 100:
            return
        page_number += 1


class GitHub:
    def __init__(self, token):
        self.headers = {"Accept": "application/vnd.github+json", "User-Agent": "mwm-release-index"}
        if token:
            self.headers["Authorization"] = f"Bearer {token}"

    def get(self, route):
        with urlopen(Request(f"https://api.github.com{route}", headers=self.headers), timeout=30) as response:
            return json.load(response)

    def releases(self, repo):
        return paginate(self.get, f"/repos/{OWNER}/{repo}/releases")

    def tag_refs(self, repo):
        refs = self.get(f"/repos/{OWNER}/{repo}/git/matching-refs/tags/v")
        return {ref["ref"].removeprefix("refs/tags/"): ref for ref in refs}

    def manifest(self, repo, git_object):
        while git_object["type"] == "tag":
            git_object = self.get(f"/repos/{OWNER}/{repo}/git/tags/{git_object['sha']}")["object"]
        if git_object["type"] != "commit":
            raise ValueError(f"Release tag in {repo} does not point to a commit")
        blob = self.get(f"/repos/{OWNER}/{repo}/contents/package.json?ref={quote(git_object['sha'])}")
        return json.loads(base64.b64decode(blob["content"]))


def require_version(version):
    if not isinstance(version, str) or not VERSION.fullmatch(version):
        raise ValueError(f"Unsupported stable version {version!r}")
    return version


def version_parts(version):
    return tuple(int(part) for part in version.split("."))


def validate_identity(identifier):
    if not isinstance(identifier, str) or not PACKAGE.fullmatch(identifier):
        raise ValueError(f"Invalid MWM package ID {identifier!r}")


def validate_title(title):
    if not isinstance(title, str) or not title.strip():
        raise ValueError("An MWM package or bundle has no display name")
    return title


def validate_requirements(requirements, package_ids, owner):
    seen = set()
    for requirement in requirements:
        dependency = requirement["id"]
        if (dependency not in package_ids or dependency in seen or
                dependency in (owner, "com.mwm.package-manager")):
            raise ValueError(f"Invalid MWM dependency {dependency} for {owner}")
        require_version(requirement["version"])
        seen.add(dependency)


def release_record(manifest, package_id, tag, package_ids):
    version = require_version(tag[1:])
    if manifest.get("name") != package_id or manifest.get("version") != version:
        raise ValueError(f"Invalid manifest identity for {package_id} {tag}")
    unity = manifest.get("unity", "6000.0")
    unity_release = manifest.get("unityRelease")
    if not UNITY.fullmatch(unity) or (unity_release is not None and not UNITY_RELEASE.fullmatch(unity_release)):
        raise ValueError(f"Invalid Unity version in {package_id} {tag}")
    requirements = [dict(id=name, version=required)
                    for name, required in sorted(manifest.get("dependencies", {}).items())
                    if name.startswith("com.mwm.")]
    validate_requirements(requirements, package_ids, package_id)
    return dict(version=version, tag=tag, minimumUnity=f"{unity}.{unity_release}" if unity_release else unity,
                requires=requirements)


def load_package(github, package_id, package_ids, old_cache, next_cache):
    releases = [item for item in github.releases(package_id)
                if item["published_at"] and not item["draft"] and not item["prerelease"]]
    refs = github.tag_refs(package_id) if releases else {}
    candidates = []
    tags = set()
    for item in releases:
        tag = item["tag_name"]
        if not tag.startswith("v") or tag in tags or tag not in refs:
            raise ValueError(f"Missing or duplicate release tag {package_id} {tag}")
        tags.add(tag)
        git_object = refs[tag]["object"]
        key = f"{package_id}/{tag}/{git_object['sha']}"
        manifest = old_cache.get(key)
        if manifest is None:
            manifest = github.manifest(package_id, git_object)
        candidate = release_record(manifest, package_id, tag, package_ids)
        candidates.append((candidate, validate_title(manifest.get("displayName", package_id))))
        next_cache[key] = manifest
    candidates.sort(key=lambda pair: version_parts(pair[0]["version"]), reverse=True)
    return dict(id=package_id, title=candidates[0][1] if candidates else package_id,
                releases=[candidate for candidate, _ in candidates])


def build_release_index(catalog, github, cache, now):
    repos = catalog["packages"]
    fixed_packages = catalog["fixedPackages"]
    all_ids = repos + [package["id"] for package in fixed_packages]
    package_ids = set(all_ids)
    if len(all_ids) != len(package_ids) or not all_ids:
        raise ValueError("The catalog is empty or contains duplicate package IDs")
    for identifier in package_ids:
        validate_identity(identifier)
        if identifier.startswith("com.mwm.bundle."):
            raise ValueError(f"Bundle ID used for a package {identifier}")
    bundles = catalog["bundles"]
    bundle_ids = set()
    for bundle in bundles:
        identifier = bundle["id"]
        validate_identity(identifier)
        if not identifier.startswith("com.mwm.bundle.") or identifier in bundle_ids or not bundle["requires"]:
            raise ValueError(f"Invalid, duplicate or empty bundle {identifier}")
        bundle_ids.add(identifier)
        validate_title(bundle["title"])
        validate_requirements(bundle["requires"], package_ids, identifier)
    for package in fixed_packages:
        if package["id"] != "com.mwm.poolakey.unity" or package["releases"] != [
                dict(version="0.1.0", tag="mwm-upm-v0.1.0", minimumUnity="6000.0", requires=[])]:
            raise ValueError("Unexpected fixed Poolakey package revision")
        validate_title(package["title"])

    next_cache = {}
    packages = [load_package(github, repo, package_ids, cache, next_cache) for repo in repos]
    cache.clear()
    cache.update(next_cache)
    return dict(schema=1, generatedAtUtc=now.isoformat(), packages=packages + fixed_packages, bundles=bundles)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--catalog", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--cache", type=Path, required=True)
    args = parser.parse_args()
    catalog = json.loads(args.catalog.read_text(encoding="utf-8-sig"))
    cache = json.loads(args.cache.read_text(encoding="utf-8")) if args.cache.exists() else {}
    index = build_release_index(catalog, GitHub(os.getenv("MWM_INDEX_READ_TOKEN")), cache, datetime.now(timezone.utc))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.cache.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(index, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    args.cache.write_text(json.dumps(cache, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")


if __name__ == "__main__":
    main()
