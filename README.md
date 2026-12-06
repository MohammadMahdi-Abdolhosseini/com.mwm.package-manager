# MWM Package Manager

An Editor tool for Unity 6 projects. Git must be available to Unity to resolve the pinned remote packages.

Install the manager through Unity Package Manager using **Install package from git URL**.

```text
https://github.com/MohammadMahdi-Abdolhosseini/com.mwm.package-manager.git#v0.1.9
```

Open **Tools > MWM > Package Manager**. Select a bundle or individual package, choose **Install**, **Update**, or **Remove**, then review and apply the proposed changes. Installs default to the latest compatible stable release. The preview shows the exact version that Unity will pin. Payments & Storefront includes the pinned Poolakey Git package.

The manager checks one shared release index for all MWM packages, including the manager itself. A package release becomes available independently of a manager release. Click the refresh icon to check again. When a check fails, the manager shows the last successful check time alongside cached results. On a first offline launch, connect and refresh to load published install and update targets.

Select an installed MWM Git package in **Window > Package Manager** to see a newer release in its details pane. **Review update** opens the same MWM preview for supported Git pins.

## Migrate a legacy bundle

Catalog bundles install their member packages directly. For a bundle previously selected in MWM Packages, select it again and choose **Migrate bundle**. Review the plan and click **Apply** to remove the manager-owned wrapper and keep the member packages. Existing bundle selections keep the same IDs.

For a wrapper installed outside MWM Packages, select the equivalent catalog bundle, choose **Install bundle**, and apply the plan first. Then remove the legacy wrapper from Unity Package Manager.

## Existing projects

The manager reuses compatible independently installed packages. You can review and apply an update to an independently installed MWM Git tag while keeping the package project-owned. Resolve conflicts for branches, forks, registry, and embedded sources through the project's package configuration. Review prefab and scene references before changing sources, especially when replacing an embedded copy.

The manager removes only its matching direct dependencies when no selected or installed package still needs them. It stores selection and ownership in `ProjectSettings/MwmPackageManager.json`. Commit that file with `Packages/manifest.json` and `Packages/packages-lock.json`. If a request is interrupted, refresh to reconcile the pending operation before retrying.

When you apply a DOTween Motion install, MWM Packages reuses a working DOTween installation or downloads the pinned free DOTween release from Demigiant and runs its editor setup. Unity UI must already be installed. MWM waits for the UI and Sprite modules to compile before adding DOTween Motion. DOTween is imported as a project asset and stays available to the rest of the project when DOTween Motion is removed.

## Publish and refresh the release index

Register each public MWM repository in `ReleaseIndex~/catalog.json` and keep bundle membership there. The index builder reads published stable releases and each tagged `package.json`. It verifies package identity, version, Unity compatibility metadata, and MWM dependency declarations. Unpublished tags, drafts, and prereleases do not become install targets. Keep package and bundle IDs in the catalog when retiring versions so existing project selections can still be identified.

Enable GitHub Pages with **GitHub Actions** as the source in the manager repository. Give `MWM_INDEX_READ_TOKEN` read access to package repository contents in the manager. Give each participating publisher's `MWM_INDEX_DISPATCH_TOKEN` Actions write access scoped to the manager repository. Keep both credentials in GitHub Actions secrets. A stable publish dispatches the index workflow. The hourly rebuild picks up releases when dispatch is unavailable.

Run **Publish MWM release index** on `main` for an initial deployment or to retry. Check the workflow result and the [public release index](https://mohammadmahdi-abdolhosseini.github.io/com.mwm.package-manager/releases-v1.json) before publishing a manager version that uses it. To verify the builder locally, run `python -B -m unittest discover -s 'ReleaseIndex~' -p 'test_*.py'` from the package root.

## Adoption guide

Review the dependency preview and commit `ProjectSettings/MwmPackageManager.json` alongside the Unity manifest and lockfile.

The v0.1.9 Editor assembly was compiled on Unity `6000.0.25f1`. The Edit Mode suite and a disposable Git install and update smoke test passed on `6000.4.11f1` on Windows.

See the [package skill](.agents/skills/mwm-package-manager/SKILL.md) for implementation, migration, and verification guidance.
