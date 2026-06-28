# Windows Image Builder v1.1.0

Quality-of-life additions on top of v1.0 — nothing here changes how a build works, so the v1.0 workflow is unchanged.

## ✨ What's new

- **🎨 Light / Dark / Follow-Windows theme** — a title-bar toggle that cycles Light → Dark → System. System mode follows the Windows app-theme setting live, and your choice is remembered across launches.
- **🧩 .NET Framework 3.5 (Features tab)** — enabled **offline** from the ISO's `sources\sxs` payload, so the deployed PC never has to fetch it from Windows Update (which fails on offline / locked-down machines).
- **📦 Visual C++ runtimes (Features tab)** — downloads the latest supported v14 redistributables (x64 / x86, optional ARM64) on the build PC and installs them silently at first boot via `SetupComplete.cmd`.
- **🗂️ Build history & saved logs** — every build's full log is saved; the Log page now has a **Recent builds** dropdown (last 10) and an **Open log…** button, with a **Live log** toggle.

## 🐞 Fixes

- *View Log* from the Home dashboard no longer comes up blank after a restart — it auto-loads the most recent saved log.
- Offline driver-source list now renders correctly in Dark mode.

## 📥 Install

No installer — **extract the zip and run the executable.** The app is **not code-signed**, so:

- SmartScreen may show *"Windows protected your PC."* → **More info → Run anyway**.
- It needs admin rights and self-elevates (UAC prompt on launch).

See the [README](https://github.com/jayrbarrios/WinIB#readme) for full requirements, and the in-app **Help** page for the complete guide.

## 🙏 Help validate

I only have Dell hardware — **HP / Lenovo pack extraction** and **non-Dell RAID/VMD** boot-image injection are still community-untested. If you run one, please [open an issue](https://github.com/jayrbarrios/WinIB/issues) with the exported build log.

---

**Full changelog:** [CHANGELOG.md](https://github.com/jayrbarrios/WinIB/blob/main/CHANGELOG.md)
