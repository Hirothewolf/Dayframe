# Credits & Acknowledgments

**Dayframe** is an independent open-source reimplementation and modern runtime for *The Sims 1*, designed with Android mobile as a first-class experience alongside Windows and Linux Desktop (x64 & ARM64).

## Maintainer

- **HirotheWolf** — Dayframe architecture, mobile/touch UI & Blueprint visual system, Android renderer & performance engineering, TS1 compatibility fixes, localization (`en`, `pt-BR`, `es`), and media importer.

## Upstream Foundations

Dayframe builds directly on the remarkable work of two open-source projects:

- **[FreeSO](https://github.com/riperiperi/FreeSO)** by **Rhys Simpson (riperiperi)** and the FreeSO contributors — core engine (`tso.common`, `tso.files`, `tso.content`, `tso.simantics`, `tso.sound`, `tso.vitaboy.*`, `tso.world`, `FSO.UI`), licensed under the **Mozilla Public License Version 2.0 (MPL-2.0)**.
- **[Simitone](https://github.com/riperiperi/Simitone)** by **Rhys Simpson (riperiperi)** and contributors — *The Sims 1* client layer (`Simitone.Client`), UI framework adaptations, and TS1 content bridge. Unused legacy Simitone UI bitmaps and all `Content/3D/` meshes were removed; the `67` active Buy/Build category icons (`cat_*.png`) and `cas.fsov` are temporarily retained pending artistic/clean-room replacement. See `THIRD_PARTY_NOTICES.md` for full licensing details.

## Community Contributions Referenced

- **[alexjyong/FreeSO](https://github.com/alexjyong/FreeSO)** (commit `7e76c196`, MPL-2.0) — architecture caller type handling in `VMArchitecture.cs`.
- **[Glamurio/FreeSO](https://github.com/Glamurio/FreeSO)** (commit `46489a4a`, MPL-2.0) — routing guard without current destination in `VMRoutingFrame.cs`.

## Core Open-Source Technologies

- **[MonoGame](https://monogame.net/)** — cross-platform graphics, input, and audio framework (DesktopGL & Android).
- **[.NET 9](https://dotnet.microsoft.com/)** — runtime and Android bindings.
- **[MSDFData / msdfgen](https://github.com/Chlumsky/msdfgen)** — multi-channel signed distance field font rendering.
- **[MP3Sharp](https://github.com/Nihlus/MP3Sharp)**, **[NVorbis](https://github.com/NVorbis/NVorbis)**, **[Newtonsoft.Json](https://www.newtonsoft.com/json)**, **[Ninject](https://github.com/ninject/Ninject)**, **[Mina](https://github.com/smarko/Mina.NET)**, **[xxHashSharp](https://github.com/noricube/xxHashSharp)**, **[VoronoiLib](https://github.com/Zalgo2462/VoronoiLib)**.

## Legal Notice

*The Sims* is a trademark of Electronic Arts Inc. Dayframe is an independent, non-commercial open-source preservation and interoperability project and is **not** affiliated with, sponsored by, or endorsed by Electronic Arts Inc.

Dayframe does **not** ship any copyrighted game assets, expansions, audio, saves, or executables from *The Sims 1*. You must supply your own legitimately owned copy of *The Sims 1* (Bring Your Own Assets).
