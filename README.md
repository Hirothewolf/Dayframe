# Dayframe

Open-source, cross-platform runtime for **The Sims 1**, built on **FreeSO** and **Simitone** with **Android (ARM64 / x86_64)** as a first-class platform alongside **Windows** and **Linux (x64 / ARM64)**.

> **Bring Your Own Assets (BYOA):** Dayframe does not include any copyrighted files from *The Sims 1*. You must provide your own legally owned copy of the game (Complete Collection media, `.zip` archive, or existing installation).

## License & Attribution

- Licensed under the **Mozilla Public License Version 2.0** — see [LICENSE](LICENSE).
- Credits and upstream attribution — see [CREDITS.md](CREDITS.md) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Building from Source

Requires the **.NET 9 SDK** (plus the `android` workload for Android builds).

```bash
# Desktop (Windows / Linux)
dotnet build src/Runtime.Frontend/Runtime.Frontend.csproj -c Release

# Android (arm64-v8a)
dotnet build src/Runtime.Android/Runtime.Android.csproj -c Release
```
