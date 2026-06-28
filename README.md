<div align="center">

<img src="https://jayrbarrios.com/wp-content/uploads/2026/06/WinImageBuilderv1.png" alt="Windows Image Builder" width="820">

# Windows Image Builder (WinIB)

**A free, DISM-based deployment-image tool for Windows 10 / 11.**
Take an OEM driver pack, inject it into a Windows image, slipstream updates, debloat, provision, and rebuild a fresh bootable ISO — in a single pass.

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?logo=windows)
![.NET](https://img.shields.io/badge/.NET%2010-WPF-512BD4?logo=dotnet)
[![Latest release](https://img.shields.io/github/v/release/jayrbarrios/WinIB?display_name=tag)](https://github.com/jayrbarrios/WinIB/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/jayrbarrios/WinIB/total)](https://github.com/jayrbarrios/WinIB/releases)

[**Download**](https://github.com/jayrbarrios/WinIB/releases/latest) · [Full write-up on LABDEMO](https://jayrbarrios.com/winib/) · [Report an issue](https://github.com/jayrbarrios/WinIB/issues)

</div>

---

If you build Windows deployment images, you already know the dance: download the OEM driver pack, wrestle DISM, mount the WIM, inject, slipstream the latest cumulative, rebuild a bootable ISO, test, repeat. I do this constantly across lab boxes and demo units, so I wrapped the whole workflow into one small Windows app.

**Windows Image Builder** takes OEM driver packs and injects them — using DISM — into either an offline Windows image (WIM/ESD) or a Windows installation ISO, then rebuilds a fresh bootable ISO. Along the way it can slipstream the latest cumulative update, debloat consumer apps, block the consumer-app auto-installer, provision the image for demo and lab use, lay down a custom partition layout, apply a product key, enable optional features, bundle the VC++ runtimes, and run your own first-boot files and scripts — all in the same build.

It's **free to download and evaluate**, built by a practitioner for practitioners, and I'm genuinely **open to feedback**.

<div align="center">
<img src="https://jayrbarrios.com/wp-content/uploads/2026/06/01-Home.png" alt="WinIB Home" width="780">
</div>

## Features

- **Driver injection (DISM).** Inject any folder of `.INF` drivers into an offline image or ISO. For **Dell, HP and Lenovo**, the app downloads *and* extracts the pack for you from the vendor catalogs; for anything else, point it at a local extracted folder.
- **Boot-image drivers for RAID / Intel VMD.** Optionally inject storage-controller drivers into `boot.wim` so Windows Setup can see the disk — no manual *Load Driver* at the partition screen.
- **Windows Update slipstream.** Auto-fetch the latest cumulative from the Microsoft Update Catalog, or apply your own `.msu` / `.cab` packages offline.
- **Debloat + block the re-download.** Remove consumer/sponsored apps, and seed the Content Delivery Manager keys so a debloated image actually *stays* debloated after it goes online.
- **Provisioning for demo / lab.** Local admin + OOBE bypass, regional settings, default wallpaper, BGInfo, Wi-Fi, and Microsoft 365 Apps.
- **Optional features.** Enable **.NET Framework 3.5** offline from the ISO payload, and bundle the latest **Visual C++ runtimes** (x64 / x86 / ARM64) for silent first-boot install.
- **Partition layout + recovery.** Optional unattended UEFI/GPT layouts with a proper WINRETOOLS recovery partition.
- **Product key, MSIX/AppX, first-boot files & scripts.** Apply a key, provision packages, and run up to ten ordered first-boot PowerShell scripts.
- **Build history & saved logs.** Every build's full log is saved; reopen the last 10 from the Log page, or open any `.log` from disk.
- **Themes.** Light / Dark / Follow-Windows, remembered across launches.
- **Save & load templates.** Capture an entire build configuration to a `.wibtemplate` and reload it next time.

## Driver pack sources

| Vendor | Pack | How it works |
| --- | --- | --- |
| **Dell** | Driver Pack Catalog (`.zip` / `.cab`) | Auto-downloaded and extracted. Full Command \| Deploy catalog merged with the Dell Pro / Pro Max packs. ✅ Validated end-to-end on Dell hardware. |
| **HP** | SoftPaq `.exe` (INF-based) | Auto-downloaded and silently extracted (`/s /e /f`). *Catalog validated; extraction pending community testing.* |
| **Lenovo** | SCCM/MDT pack `.exe` | Auto-downloaded and silently extracted (`/VERYSILENT /EXTRACT=YES`). *Catalog validated; extraction pending community testing.* |
| **Microsoft Surface** | Per-model `.msi` | Use **Local drive**: extract with `msiexec /a file.msi /qn TARGETDIR=C:\extracted`, then add the folder. |
| **Acer / Asus / others** | Per-model drivers | Use **Local drive**: gather the extracted `.INF` drivers into one folder, then add it. |

## Requirements

| Component | Needed for | Notes |
| --- | --- | --- |
| Windows 10 / 11 (64-bit) + local admin | Running the app | Self-elevates via UAC on launch. |
| .NET 10 Desktop Runtime | Running the app | Free from Microsoft if not already present. |
| DISM | All injection | Built into Windows. |
| Windows ADK — Deployment Tools | Building bootable ISOs | Provides `oscdimg.exe`. Offline-WIM injection works without it. |
| Windows ADK — Windows PE add-on *(optional)* | Boot-image servicing (RAID / Intel VMD) | Same ADK version as Deployment Tools. |
| ~300 GB free on the working drive | Mounting, staging, ISO build | Flagged in-app if low. |
| Internet | OEM catalogs, Windows Update, M365 | For downloads only. |

> **Match the servicing host to the image.** DISM can only service a Windows image the same version as, or older than, the host. Build on a machine whose Windows is at least as new as the image you're injecting.

## Quick start

1. **Image** — pick your base Windows image (WIM/ESD/ISO) and tick the edition(s).
2. **Drivers** — choose **Online (OEM catalog)**, pick the vendor + OS, reload, and tick the pack(s); or use **Detect**, or **Local drive** for other vendors. For RAID / Intel VMD targets, also tick *inject storage drivers into the boot image*.
3. **Settings** — enable Debloat, Provisioning, Windows Update, Features, partition layout, etc. as needed; check **Prerequisites**.
4. **Build** — review, optionally **Save template**, set the output ISO + working folder, then **Start Build**.
5. Write the finished ISO to USB with **Rufus** (NTFS, GPT, UEFI non-CSM) and deploy.

A full guide also ships inside the app (**Help** page) and as a Word/HTML doc in the download.

## Download & run

Grab the latest build from the [**Releases**](https://github.com/jayrbarrios/WinIB/releases/latest) page. There's no installer — **extract the zip and run the executable.** Because the app is **not code-signed**:

- **SmartScreen** may show *"Windows protected your PC."* Click **More info → Run anyway**.
- It needs **administrator rights** and self-elevates, so expect a **UAC prompt** on launch.

That's expected for an unsigned community tool — only run software you're comfortable with, and ideally test on a throwaway lab VM first.

## Build from source

WinIB is a single WPF project targeting **.NET 10**, with **no NuGet dependencies**.

```bash
git clone https://github.com/jayrbarrios/WinIB.git
cd WinIB
dotnet build WinIB.sln -c Release
```

Or open `WinIB.sln` in Visual Studio 2022 (17.12+ with the .NET 10 SDK) and build. The output executable is `Window-Image-Builder.exe`.

## A note of honesty on HP & Lenovo

Both catalogs **load and parse live** in the app, but I only have **Dell** hardware on hand, so the one step I haven't validated on real metal is the **self-extracting `.exe`** for HP and Lenovo packs. If you run an HP or Lenovo build, watch the Log for `running: …` → `Extracted (N INF files)` and [let me know how it went](https://github.com/jayrbarrios/WinIB/issues). If a pack's switches differ, extract it by hand and use **Local drive**.

## Contributing

Issues and PRs are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md). The most valuable contributions right now are **real-world build reports** from HP, Lenovo, and non-Dell RAID/VMD hardware.

## Disclaimer

This application is developed by an individual and is **not an official tool of, nor affiliated with or endorsed by, any hardware or software vendor** (Dell, HP, Lenovo, Microsoft, etc.). Its purpose is to assist with integrating driver packs and updates into Windows 10 and Windows 11 builds for demonstration and lab use. It may be applied to production images provided they go through your organisation's proper testing and certification process. The software is provided **"as is"**, without warranty of any kind, express or implied; use it at your own risk. It is **free to use** and best suited to **lab environments and demo machines**, maintained on a **best-effort basis** with no guarantee of updates, fixes, or support.

## Author

**Jay-R Barrios** — Technical Presales Engineer · Modern Endpoint Management · Microsoft MVP Alumni
[www.jayrbarrios.com](https://www.jayrbarrios.com) · [LinkedIn](https://www.linkedin.com/in/jayrbarrios/)

## License

[MIT](LICENSE) © 2026 Jay-R Barrios
