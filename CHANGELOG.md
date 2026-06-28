# Changelog

All notable changes to **Windows Image Builder (WinIB)** are documented here.
The format is based on [Keep a Changelog](https://keepachangelog.com/), and the
project aims to follow [Semantic Versioning](https://semver.org/).

## [1.1.0] — 2026-06-27

Quality-of-life additions on top of v1.0. Nothing here changes how a build works.

### Added
- **Light / Dark / Follow-Windows theme.** Title-bar toggle that cycles Light → Dark → System; the System mode reads the Windows app-theme setting and live-follows it. Choice is remembered across launches.
- **Optional Windows features tab.**
  - **Enable .NET Framework 3.5** offline from the ISO's `sources\sxs` payload (sidesteps the Windows Update first-use trap on offline / locked-down machines).
  - **Include Visual C++ runtimes** — downloads the latest supported v14 redistributables (x64 / x86, optional ARM64) on the build PC and installs them silently at first boot via `SetupComplete.cmd`.
- **Build history & saved logs.** Each build's full log is saved under `%ProgramData%\WinImageBuilder\logs`; the Log page gained a **Recent builds** dropdown (last 10, successes and failures) and an **Open log…** button, with a **Live log** toggle.

### Fixed
- **Blank Log page after restart.** *View Log* from the Home dashboard now auto-loads the most recent saved log instead of showing an empty console.
- Offline driver-source list was drawing dark text on the dark surface in Dark mode — now themed correctly.

## [1.0.0] — 2026-06-03

First public release.

### Added
- **WPF / .NET 10 rebuild** of the original Windows Forms beta — a left-to-right wizard (Home → Image → Drivers → Settings → Build) with a live build console.
- **Driver injection via DISM** into an offline image (WIM/ESD) or installation ISO, then rebuild a bootable ISO in one pass.
- **Online OEM driver catalogs** for Dell, HP, and Lenovo (download + extract), plus **Local drive** for any extracted INF folder.
- **Boot-image (`boot.wim`) storage-driver injection** for RAID / Intel VMD machines.
- **Windows Update slipstream** (auto from the Microsoft Update Catalog, or your own `.msu` / `.cab`).
- **Debloat** of consumer/sponsored apps with protected core apps, plus **Block consumer app auto-install** (Content Delivery Manager seeding).
- **Provisioning** — local admin + OOBE bypass, regional settings, default wallpaper, BGInfo, Wi-Fi, Microsoft 365 Apps.
- **Partition layout presets** with a WINRETOOLS recovery partition.
- **Windows product key**, **MSIX / AppX** provisioning, and **first-boot files & scripts**.
- **Save / load build templates** (`.wibtemplate`).
- **Prerequisites tab** with live checks (ADK, WinPE add-on, free space).

[1.1.0]: https://github.com/jayrbarrios/WinIB/releases/tag/v1.1.0
[1.0.0]: https://github.com/jayrbarrios/WinIB/releases/tag/v1.0.0
