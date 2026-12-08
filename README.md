<p align="center">
  <img src="docs/media/banner.png" alt="Dayframe — Open-source cross-platform runtime for The Sims 1" width="100%" />
</p>

<p align="center">
  <img src="https://img.shields.io/badge/status-Beta%20(v0.1.0--beta.1)-E5A93B?style=flat-square&labelColor=1B3160" alt="Status: Beta v0.1.0-beta.1" />
  <img src="https://img.shields.io/badge/license-MPL--2.0-FAF6EC?style=flat-square&labelColor=1B3160" alt="License: MPL-2.0" />
  <img src="https://img.shields.io/badge/platforms-Windows%20%7C%20Linux%20%7C%20Android-6ED4A6?style=flat-square&labelColor=1B3160" alt="Platforms: Windows, Linux, Android" />
</p>

> [!IMPORTANT]
> **Public Beta (`v0.1.0-beta.1`) — Bring Your Own Assets (BYOA):** Dayframe is an independent open-source engine reimplementation and does **not** include any copyrighted files from *The Sims 1*. You must provide your own legally owned copy of the game. See [Known Beta Limitations](#known-beta-limitations) before testing.

**Dayframe** is an open-source, cross-platform runtime for *The Sims 1*, forked from **FreeSO** and **Simitone** and engineered to deliver a plug-and-play experience with **Android (ARM64 / x86_64)** as a first-class platform alongside **Windows** and **Linux (x64 / ARM64)**.

- **Zero-setup onboarding:** double-click on Desktop or install the self-contained APK on Android — no PC sync, no command-line arguments, and no manual config editing.
- **Read-only source safety:** imports from your installed game folder, *Complete Collection* media, or `.zip` archive into an isolated workspace without ever altering your original copy.
- **Blueprint UI & Localization:** unified clean-room interface available in **English**, **Português (Brasil)**, and **Español**.

---

## Screenshots

### Desktop (Windows & Linux)

| First-Boot Import Wizard | Neighborhood View | Live Lot Gameplay |
| :---: | :---: | :---: |
| ![Dayframe First-Boot Setup Wizard](docs/media/desktop-setup.webp) | ![Dayframe Neighborhood View](docs/media/desktop-neighborhood.webp) | ![Dayframe Live Lot Gameplay](docs/media/desktop-lot.webp) |

### Android (Mobile)

| Neighborhood View | Live Lot & Blueprint Dialogs |
| :---: | :---: |
| ![Dayframe Android Neighborhood View](docs/media/android-neighborhood.webp) | ![Dayframe Android Live Lot Gameplay](docs/media/android-lot.webp) |

---

## Downloads

Pre-built binaries and checksums (`SHA256SUMS.txt`) are published on the [**Releases**](https://github.com/Hirothewolf/Dayframe/releases) page:

| Platform | Architecture | Artifact | Notes |
| :--- | :--- | :--- | :--- |
| **Android** | `arm64-v8a` | `Dayframe-<tag>-android-arm64-v8a.apk` | Self-contained APK for modern Android phones & tablets (recommended). |
| **Android** | `x86_64` | `Dayframe-<tag>-android-x86_64.apk` | Self-contained APK for emulators, Chromebooks, and x86_64 tablets. |
| **Windows** | `win-x64` | `Dayframe-<tag>-win-x64.zip` | Portable self-contained bundle — extract and run `Dayframe.exe`. |
| **Linux** | `linux-x64` | `Dayframe-<tag>-linux-x64.AppImage` / `.tar.gz` | Portable AppImage (`chmod +x`) or archive with `Dayframe` + `Content/`. |
| **Linux** | `linux-arm64` | `Dayframe-<tag>-linux-arm64.AppImage` / `.tar.gz` | Native ARM64 build with `libSDL2` and `libopenal` bundled. |

---

## Quick Start (BYOA in 3 Steps)

### 1. Download & Launch
- **Windows:** extract the `.zip` anywhere and double-click **`Dayframe.exe`**.
- **Linux:** make the `.AppImage` executable (`chmod +x Dayframe-*.AppImage`) and run it (or extract the `.tar.gz` and run `./Dayframe`).
- **Android:** install the `.apk` for your device architecture (`arm64-v8a` for virtually all phones) and open **Dayframe**.

### 2. Point Dayframe to Your Legally Owned Copy
On first launch, Dayframe automatically opens the guided setup wizard:
- **Windows & Linux:** select your existing *The Sims 1* folder, *Complete Collection* media folder, or `.zip` archive using the native file/folder dialog.
- **Android:** tap **Choose game folder** or **Choose archive (.zip)** via Android's Storage Access Framework (SAF).
  - **Android 11+ tip:** copy your game folder into a **subfolder** such as `Downloads/The Sims` before selecting it (Android 11+ blocks selecting the `Downloads` root folder directly). Picking a `.zip` file inside `Downloads` works directly.
  - Existing saves inside the app's `user/` folder are preserved automatically if you ever re-import.

### 3. Import & Play
Dayframe validates essential game files, lists detected expansions, checks available storage space, and copies your assets safely into its private workspace:
- **Windows:** `%LocalAppData%\Dayframe`
- **Linux:** `$XDG_DATA_HOME/dayframe` (defaults to `~/.local/share/dayframe`)
- **Android:** app-scoped external storage (`Android/data/org.dayframe.lsr/files/workspace`)

Once complete, Dayframe launches straight into the neighborhood — and every subsequent launch enters the game directly.

---

## Known Beta Limitations

Dayframe `v0.1.0-beta.1` is playable on both Desktop and Android, with the following mobile items still **Work in Progress (WIP)** and tracked for upcoming beta releases:
- **Android on-screen virtual keyboard (WIP):** virtual keyboard input in text boxes (such as family/Sim naming fields) is still in development in `v0.1.0-beta.1`.
- **Android Create-a-Sim (CAS) Sim rendering (WIP):** Sim model rendering inside the Create-a-Sim screen is still in development on Android.
- **Android Buy Mode previews & Family Select:** some Buy Mode item previews and the Family Select house backdrop are being refined for upcoming betas.
- **Android hardware depth:** Android currently defaults to the validated `SoftwareDepth` GLES2 path for broad Adreno/Mali compatibility.

---

## Building from Source

Requires the **[.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)** (plus `dotnet workload install android` for Android builds).

```bash
# Desktop (Windows / Linux)
dotnet build Dayframe.sln -c Release

# Portable Desktop publish (example: win-x64 or linux-x64)
dotnet publish src/Runtime.Frontend/Runtime.Frontend.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false \
  -o dist/Dayframe

# Android APK (arm64-v8a or x86_64)
dotnet build src/Runtime.Android/Runtime.Android.csproj \
  -c Release -t:SignAndroidPackage -p:RuntimeIdentifier=android-arm64
```

Release signing, GitHub Actions CI/CD, and artifact hygiene auditing (`scripts/audit_release_artifacts.py`) are documented in [**docs/RELEASING.md**](docs/RELEASING.md).

---

## License, Credits & Disclaimer

- **License:** Dayframe is licensed under the **Mozilla Public License Version 2.0** — see [LICENSE](LICENSE).
- **Upstream Projects:** Built upon the open-source work of [**FreeSO**](https://github.com/riperiperi/FreeSO) and [**Simitone**](https://github.com/riperiperi/Simitone) by Rhys Simpson and contributors. Full attribution and third-party license notices are maintained in [CREDITS.md](CREDITS.md) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- **Disclaimer:** *The Sims* and *Maxis* are registered trademarks of Electronic Arts Inc. Dayframe is an independent, non-commercial open-source preservation and interoperability project. It is **not** affiliated with, endorsed by, or sponsored by Electronic Arts or Maxis, and distributes **zero** copyrighted game assets or binaries.
