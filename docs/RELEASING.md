# Releasing Dayframe

This guide covers signing key setup, GitHub Actions secrets, and cutting a release (such as `v0.1.0-beta.1`).

---

## 1. Generate the Android Release Keystore (one-time)

Generate a private PKCS12/JKS keystore **outside the repository** (never commit `.keystore` or `.jks` files):

```bash
keytool -genkeypair -v \
  -keystore dayframe-release.keystore \
  -alias dayframe \
  -keyalg RSA \
  -keysize 4096 \
  -validity 10000 \
  -storetype PKCS12
```

> Keep a secure offline backup of `dayframe-release.keystore` and its passwords. Android requires the same signing key to update an installed app in place without uninstalling.

Encode the keystore to Base64 for GitHub Secrets:

- **PowerShell (Windows):**
  ```powershell
  [Convert]::ToBase64String([IO.File]::ReadAllBytes("dayframe-release.keystore")) | Set-Clipboard
  ```
- **Bash (Linux / macOS):**
  ```bash
  base64 -w 0 dayframe-release.keystore
  ```

---

## 2. Configure GitHub Repository Secrets

In GitHub, open **Settings → Secrets and variables → Actions → New repository secret** and add:

| Secret Name | Value |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | Base64 string of `dayframe-release.keystore` |
| `ANDROID_KEYSTORE_PASSWORD` | Keystore password (`-storepass`) |
| `ANDROID_KEY_ALIAS` | Key alias (e.g. `dayframe`) |
| `ANDROID_KEY_PASSWORD` | Key password (`-keypass`) |

> Pull requests and `ci.yml` builds do **not** require these secrets; they automatically fall back to `.NET Android` test signing while still running the full blocking APK isolation audit.

---

## 3. Cut a Release (e.g. `v0.1.0-beta.1`)

1. Confirm `main` is green in **Actions → CI** (Windows, Linux x64/ARM64, Android arm64/x86_64, and repo hygiene).
2. Create and push an annotated tag starting with `v`:
   ```bash
   git tag -a v0.1.0-beta.1 -m "Dayframe v0.1.0-beta.1"
   git push origin v0.1.0-beta.1
   ```
3. The **Release** workflow (`.github/workflows/release.yml`) automatically:
   - Marks the GitHub Release as **Pre-release** whenever the tag includes `-alpha`, `-beta`, or `-rc` (stable tags like `v0.1.0` publish as full releases).
   - Builds & audits:
     - `Dayframe-<tag>-win-x64.zip` (portable self-contained Windows bundle with `Dayframe.exe` + `Content/`)
     - `Dayframe-<tag>-linux-x64.AppImage` & `.tar.gz`
     - `Dayframe-<tag>-linux-arm64.AppImage` & `.tar.gz` (with ARM64 `libSDL2` & `libopenal` bundled)
     - `Dayframe-<tag>-android-arm64-v8a.apk` & `Dayframe-<tag>-android-x86_64.apk`
     - `SHA256SUMS.txt`
   - Fails the release before publishing if `scripts/audit_release_artifacts.py` finds `android:debuggable`, `INTERNET` permission, `DebugBridge`/`DebugRtAudit`, `.pdb` symbols, profiler libraries, or any proprietary *The Sims 1* files.

### Dry-Run Before Tagging

You can test the full release matrix without creating a tag or GitHub Release via **Actions → Release → Run workflow** with `version_tag = v0.1.0-beta.1` and `publish_release = false`.
