---
name: mwm-package-manager
description: Use when installing, updating, or removing MWM Unity packages and catalog bundles through the Editor.
---

# MWM Package Manager

## How to use

Install the appropriate MWM Package Manager revision through Unity Package Manager using the package Git URL. With Git available to Unity, open **Tools > MWM > Package Manager**. Select a package or catalog bundle, preview **Install**, **Update**, or **Remove**, then click **Apply**.

## Implementation

- Catalog bundles install their individual member packages. Check the preview for transitive packages and store SDK dependencies. Refresh to check stable releases for both the manager and individual catalog entries.
- For a legacy wrapper owned by the manager, choose **Migrate bundle** to keep its member packages and remove the wrapper. For an independently installed wrapper, install the equivalent catalog selection before removing that wrapper in Unity Package Manager.
- For DOTween Motion, install Unity UI and let the manager reuse a working DOTween setup or install the pinned free version. Wait for the UI and Sprite modules to compile before applying the motion package.

## Best practices

Review direct and embedded dependencies before applying a change. The manager preserves compatible project-owned dependencies and removes its owned dependencies only when unused. Keep `ProjectSettings/MwmPackageManager.json`, `Packages/manifest.json`, and `Packages/packages-lock.json` together in source control. Refresh and reconcile interrupted operations before retrying.

## Verify

On a test project, preview and apply a bundle, inspect its direct package pins and ownership, and remove it while a compatible independently owned dependency is present.

For exact dependencies and supported versions, check the installed package's README and package.json and match them to the project's manifest and lockfile.
