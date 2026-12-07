# Third-Party Notices

This repository distributes source code and original Dayframe assets under the **Mozilla Public License Version 2.0 (`LICENSE`)**, unless otherwise noted in individual source files or below.

Original copyrighted assets, executables, saves, and data files from *The Sims 1* are **not** included in this repository or its releases.

## Included / Linked Components

| Component | Upstream / Authors | License | Notes |
|---|---|---|---|
| **FreeSO** (`engine/FreeSO/`) | Rhys Simpson (`riperiperi`) & contributors | **MPL-2.0** | Base engine derived from commit `f86bbd34`. Original copyright and MPL-2.0 file headers are preserved. |
| **Simitone** (`engine/Simitone/Simitone.Client/`) | Rhys Simpson (`riperiperi`) & contributors | **MPL-2.0** (where headered); see note below | Derived from commit `4906db31`. Upstream repository lacks a root `LICENSE` file; five source files carry explicit MPL-2.0 headers. Unused legacy Simitone UI PNGs (`141` of `208`, including `plumb_plus`/`plumb_neg`) and all `Content/3D/*.fsom` meshes have been removed and replaced by original Dayframe UI/procedural assets. The `67` active Buy/Build category icons (`content/uigraphics/live/cat/cat_*.png`) and `content/cas.fsov` (Create-A-Sim room blueprint) are temporarily retained in this repository pending dedicated artistic / clean-room replacement before public release. |
| **MonoGame** (`MonoGame.Framework.DesktopGL`, `MonoGame.Framework.Android` 3.8.4) | MonoGame Foundation & contributors | **MS-PL** (with bundled **zlib** SDL2 and **LGPL-2.0 / BSD-3-Clause** OpenAL Soft native libraries) | Linked via NuGet packages. |
| **MP3Sharp** (1.0.5) | Robert Burke, Zane Dubya (`Nihlus/MP3Sharp`) | **LGPL-3.0** | Linked as a managed assembly (`MP3Sharp.dll`). Source code is available from `https://github.com/Nihlus/MP3Sharp`; users may relink or replace the library in accordance with LGPL-3.0. |
| **NVorbis** (0.10.4) | Andrew Ward | **MIT** | Audio decoding via NuGet. |
| **Newtonsoft.Json** (13.0.4) | James Newton-King | **MIT** | JSON serialization via NuGet. |
| **Ninject** (3.3.6) | Ninject contributors | **Apache-2.0 / MS-PL** | Dependency injection via NuGet. |
| **Mina** (2.0.12) | Mina.NET contributors | **Apache-2.0** | Retained where referenced by `FSO.UI`. |
| **xxHashSharp** (1.0.0) | `noricube/xxHashSharp` | **BSD-2-Clause** | Hashing utility via NuGet. |
| **VoronoiLib** | Logan Lembke (2016) | **MIT** | Geometry helper vendored in `tso.common`. |
| **MSDFData** (`engine/FreeSO/Other/libs/MSDFData`) | `MonoGame.Extended` / FreeSO contributors | **MIT / MPL-2.0** | MSDF font content reader. |
| **.NET 9 & Microsoft.Android.Runtime** | Microsoft / .NET Foundation | **MIT** | Runtime and Android bindings. |
| **Dayframe UI & Vector Icons** (`content/uigraphics/`, `content/lang/`, `src/`) | HirotheWolf | **MPL-2.0** | Original Blueprint UI artwork, SVG-rendered category/mode icons, procedural 3D markers (`DayframeHeadMarker`), and translations (`en`, `pt-BR`, `es`). |

## Removed Upstream Dependencies

To ensure clean licensing, cross-platform Linux/Android support, and minimal footprint, the following upstream FreeSO/Simitone components were **removed** from Dayframe:

- `DeltaQ` (RPL-1.5) — TSO packet compression not used by TS1.
- `FreeSO.HandEvaluator` (ambiguous GPLv3/LGPL metadata) — TSO Texas Hold'em casino EOD.
- `TargaImagePCL` (CPOL) — replaced by a clean-room TGA decoder in `tso.files/ImageLoader.cs`.
- `GOLDEngine.dll` & `UIScriptParser` — legacy TSO `.uis` script parser not used by Simitone/TS1.
- `Mario.dll` & `SM64*` — TSO easter-egg integration.
- `discord-rpc.dll` & `DiscordRpc*` — native Windows-only binary.
- `System.Drawing.Common` — Windows-only GDI+ dependency removed from `FSO.UI`.
- Precompiled native binaries (`SDL2.dll`, `freetype6.dll`, `msdfgen.exe`, `zlib1.dll`) and unused TSO server/IDE projects (`FSO.IDE`, `tso.client`, `FSO.Server*`).

## Trademark Disclaimer

*The Sims* is a registered trademark of Electronic Arts Inc. This project is an independent open-source initiative and is not affiliated with, endorsed by, or connected to Electronic Arts Inc.
