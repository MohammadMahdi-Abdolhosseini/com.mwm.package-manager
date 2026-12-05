# MWM Package Manager

An Editor tool for Unity 6 projects. Git must be available to Unity to resolve the pinned remote packages.

Install the manager through Unity Package Manager using **Install package from git URL**.

```text
https://github.com/MohammadMahdi-Abdolhosseini/com.mwm.package-manager.git#v0.1.8
```

Open **Tools > MWM > Package Manager**. Select a bundle or individual package, choose **Install**, **Update**, or **Remove**, then review and apply the proposed changes. Payments & Storefront includes the pinned Poolakey Git package. The catalog ships with the manager. New catalog versions arrive through manager releases.

The window checks GitHub for the latest stable manager release when it opens. Click the refresh icon to reload the package list and check again. **Update to <version>** appears when a newer stable release is available.

## Migrate a legacy bundle

Catalog bundles install their member packages directly. For a bundle previously selected in MWM Packages, select it again and choose **Migrate bundle**. Review the plan and click **Apply** to remove the manager-owned wrapper and keep the member packages. Existing bundle selections keep the same IDs.

For a wrapper installed outside MWM Packages, select the equivalent catalog bundle, choose **Install bundle**, and apply the plan first. Then remove the legacy wrapper from Unity Package Manager.

## Existing projects

The manager reuses compatible independently installed packages. Resolve version conflicts in Unity Package Manager before retrying. An existing Git, registry, or embedded package remains project-owned. Review prefab and scene references before changing sources, especially when replacing an embedded copy.

The manager removes only its matching direct dependencies when no selected or installed package still needs them. It stores selection and ownership in `ProjectSettings/MwmPackageManager.json`. Commit that file with `Packages/manifest.json` and `Packages/packages-lock.json`. If a request is interrupted, refresh to reconcile the pending operation before retrying.

When you apply a DOTween Motion install, MWM Packages reuses a working DOTween installation or downloads the pinned free DOTween release from Demigiant and runs its editor setup. Unity UI must already be installed. MWM waits for the UI and Sprite modules to compile before adding DOTween Motion. DOTween is imported as a project asset and stays available to the rest of the project when DOTween Motion is removed.

## Adoption guide

Refresh checks stable releases for individual catalog packages as well as the manager. Review the dependency preview and commit `ProjectSettings/MwmPackageManager.json` alongside the Unity manifest and lockfile.

See the [package skill](.agents/skills/mwm-package-manager/SKILL.md) for implementation, migration, and verification guidance.
