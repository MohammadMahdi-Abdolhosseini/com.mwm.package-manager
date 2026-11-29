# MWM Package Manager

An Editor tool for Unity 6 projects. Git must be available to Unity to resolve the pinned remote packages.

Install the manager through Unity Package Manager using **Install package from git URL** after the first release is published.

```text
https://github.com/MohammadMahdi-Abdolhosseini/com.mwm.package-manager.git#v0.1.0
```

Open **Tools > MWM > Package Manager**. Select a bundle or individual package, choose **Install**, **Update**, or **Remove**, then review and apply the proposed changes. Payments & Storefront includes the pinned Poolakey Git package. The catalog ships with the manager. New catalog versions arrive through manager releases.

Use **Manager releases** to find a newer manager version. Choose **Update manager** and enter that version to replace the installed manager.

## Existing projects

The manager reuses compatible independently installed packages. Resolve version conflicts in Unity Package Manager before retrying. An existing Git, registry, or embedded package remains project-owned. Review prefab and scene references before changing sources, especially when replacing an embedded copy.

The manager removes only its matching direct dependencies when no selected or installed package still needs them. It stores selection and ownership in `ProjectSettings/MwmPackageManager.json`. Commit that file with `Packages/manifest.json` and `Packages/packages-lock.json`. If a request is interrupted, refresh to reconcile the pending operation before retrying.

DOTween Motion requires the separately installed DOTween asset, UI and Sprite modules, and generated assembly definitions.
