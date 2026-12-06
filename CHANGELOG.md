# Changelog

## 0.1.9

- Discover compatible stable releases for the whole MWM catalog through one shared release index. Label cached release data when refresh fails.
- Display available MWM Git updates in Unity Package Manager and open the existing MWM change preview from the package details.
- Allow explicitly reviewed updates to independent MWM Git pins while preserving project ownership.

## [0.1.8]

- Add MWM Economy and MWM uGUI to the package catalog.
- Pin MWM Persistence 0.1.3 for economy installs.

## [0.1.7] - 2026-12-05

- Update the README and package adoption skill.

## [0.1.6] - 2026-11-30

- Check published releases for catalog packages on open and refresh, independently of manager updates.
- Include Android Store Builds and Purchases 0.1.5 in the bundled catalog.

## [0.1.5] - 2026-11-30

- Center the refresh icon and add visual feedback for package change previews and operation status.

## [0.1.4]

- Set up the official free DOTween release and wait for the required modules to compile before installing MWM DOTween Motion.

## [0.1.3]

- Add a refresh icon and catalog status icons for installed packages, selected bundles, and available updates.
- Check for manager updates on Refresh and show an update action only for a newer stable release.
- Show package actions based on installed state and keep legacy bundle migration separate from version updates.

## [0.1.2]

- Show the latest stable manager update as a versioned toolbar action.
- Render catalog names and versions with explicit light- and dark-theme text colors.
- Install bundle members directly from catalog groups and offer removal of manager-owned legacy wrappers in the change preview.

## [0.1.1]

- Redesign the MWM Packages window with grouped catalog rows, persistent selection, version indicators, and a dedicated change preview.
- Group manager controls in the toolbar and place feedback beside the relevant action.

## [0.1.0]

- Add an editor-only catalog for installing, updating, and removing MWM bundles and packages through Unity Package Manager.
- Track package selections and ownership in a versioned project settings file.
