#!/usr/bin/env python3
"""
Blocking release hygiene & isolation audit for Dayframe CI/CD.
Validates Android Release APKs and Desktop bundles (Windows/Linux) before upload/release.
Exits with code 0 on pass, 1 on any policy violation.
"""

import argparse
import glob
import os
import re
import shutil
import subprocess
import sys
import zipfile

EA_EXTENSIONS = (
    ".iff", ".far", ".cab", ".hdr", ".xa", ".mp3", ".wav",
    ".skn", ".cmx", ".cfp", ".sav", ".fam", ".pub",
)

EA_DIR_MARKERS = (
    "userdata", "gamedata", "expansionpack", "expansionshared",
    "sounddata", "templateuserdata",
)

FORBIDDEN_APK_MARKERS = (
    "profiler", "debugbridge", "debugrtaudit",
    "xamarin-debug", "monodroid-debug",
    "libmono-component-debugger", "libmono-component-diagnostics",
)

REQUIRED_ANDROID_ASSETS = (
    "assets/Content/OGL/Effects/2DWorldBatch.xnb",
    "assets/Content/Fonts/mobile.xnb",
    "assets/Content/Fonts/trebuchet.xnb",
    "assets/Content/uigraphics/load/load_emblem.png",
    "assets/Content/cas.fsov",
)

REQUIRED_DESKTOP_CONTENT = (
    "Content/OGL/Effects/2DWorldBatch.xnb",
    "Content/Fonts/mobile.xnb",
    "Content/Fonts/trebuchet.xnb",
    "Content/uigraphics/load/load_emblem.png",
    "Content/cas.fsov",
)


def find_aapt2(explicit_path: str | None) -> str | None:
    if explicit_path and os.path.isfile(explicit_path):
        return explicit_path
    found = shutil.which("aapt2")
    if found:
        return found
    for env_var in ("ANDROID_HOME", "ANDROID_SDK_ROOT", "AndroidSdkDirectory"):
        sdk = os.environ.get(env_var)
        if not sdk or not os.path.isdir(sdk):
            continue
        candidates = sorted(
            glob.glob(os.path.join(sdk, "build-tools", "*", "aapt2*")),
            reverse=True,
        )
        for c in candidates:
            if os.path.isfile(c) and (c.endswith("aapt2") or c.endswith("aapt2.exe")):
                return c
    return None


def audit_apk(apk_path: str, expected_abi: str | None, dll_path: str | None, aapt2_path: str | None) -> list[str]:
    errors: list[str] = []
    if not os.path.isfile(apk_path):
        return [f"APK not found: {apk_path}"]

    size_mb = os.path.getsize(apk_path) / (1024 * 1024)
    with zipfile.ZipFile(apk_path, "r") as z:
        names = z.namelist()

    lower_names = [(n, n.lower()) for n in names]

    # 1. Bundled Dayframe own assets
    content_assets = [n for n in names if n.startswith("assets/Content/")]
    if len(content_assets) < 300:
        errors.append(f"Expected >= 300 bundled assets under assets/Content/, found {len(content_assets)}.")
    for req in REQUIRED_ANDROID_ASSETS:
        if req not in names:
            errors.append(f"Missing required bundled asset: {req}")

    # 2. Zero EA proprietary files
    for orig, low in lower_names:
        if low.endswith(EA_EXTENSIONS) or any(f"/{m}/" in f"/{low}" for m in EA_DIR_MARKERS):
            errors.append(f"Forbidden proprietary/EA asset found in APK: {orig}")

    # 3. Zero PDB debug symbols
    for orig, low in lower_names:
        if low.endswith(".pdb"):
            errors.append(f"Debug symbol (.pdb) found in Release APK: {orig}")

    # 4. Zero profiler / debugger / DebugBridge libraries
    for orig, low in lower_names:
        if any(m in low for m in FORBIDDEN_APK_MARKERS):
            errors.append(f"Forbidden profiler/debug artifact in Release APK: {orig}")

    # 5. Adaptive icon present
    if "res/mipmap-anydpi-v26/ic_launcher.xml" not in names:
        errors.append("Missing Adaptive Icon XML: res/mipmap-anydpi-v26/ic_launcher.xml")
    if "res/drawable/ic_launcher_monochrome.xml" not in names:
        errors.append("Missing Monochrome Icon XML: res/drawable/ic_launcher_monochrome.xml")

    # 6. Expected ABI native libs
    abis_present = sorted({n.split("/")[1] for n in names if n.startswith("lib/") and n.endswith(".so")})
    if not abis_present:
        errors.append("No native .so libraries found under lib/ in APK.")
    elif expected_abi and expected_abi not in abis_present:
        errors.append(f"Expected ABI '{expected_abi}' not found in APK (present: {abis_present}).")

    # 7. Check compiled Dayframe.Android.dll for DebugBridge / DebugRtAudit symbols
    if dll_path:
        if not os.path.isfile(dll_path):
            errors.append(f"Expected Android assembly not found for symbol scan: {dll_path}")
        else:
            raw = open(dll_path, "rb").read()
            if b"DebugBridge" in raw or b"DebugRtAudit" in raw:
                errors.append(f"Release assembly '{dll_path}' contains DebugBridge/DebugRtAudit references.")

    # 8. Manifest badging check via aapt2 (0 debuggable, 0 INTERNET permission)
    aapt2 = find_aapt2(aapt2_path)
    if not aapt2:
        errors.append("aapt2 not found; cannot verify AndroidManifest badging (debuggable/INTERNET).")
    else:
        proc = subprocess.run([aapt2, "dump", "badging", apk_path], capture_output=True, text=True)
        if proc.returncode != 0:
            errors.append(f"aapt2 dump badging failed (exit {proc.returncode}): {proc.stderr.strip()}")
        else:
            out = proc.stdout
            if re.search(r"application-debuggable", out):
                errors.append("APK manifest has android:debuggable=true!")
            if re.search(r"uses-permission:.*android\.permission\.INTERNET", out):
                errors.append("APK manifest requests forbidden android.permission.INTERNET!")

    print(
        f"[audit-apk] file={os.path.basename(apk_path)} size={size_mb:.2f}MB "
        f"assets={len(content_assets)} abis={abis_present} errors={len(errors)}"
    )
    return errors


def audit_desktop(bundle_dir: str, target_os: str) -> list[str]:
    errors: list[str] = []
    if not os.path.isdir(bundle_dir):
        return [f"Desktop bundle directory not found: {bundle_dir}"]

    exe_name = "Dayframe.exe" if target_os == "windows" else "Dayframe"
    exe_path = os.path.join(bundle_dir, exe_name)
    if not os.path.isfile(exe_path):
        errors.append(f"Missing main desktop executable: {exe_name}")

    for req in REQUIRED_DESKTOP_CONTENT:
        full = os.path.join(bundle_dir, *req.split("/"))
        if not os.path.isfile(full):
            errors.append(f"Missing required desktop asset: {req}")

    if target_os == "linux":
        has_sdl = any(
            os.path.isfile(os.path.join(bundle_dir, p))
            for p in ("libSDL2-2.0.so.0", "runtimes/linux-x64/native/libSDL2-2.0.so.0", "runtimes/linux-arm64/native/libSDL2-2.0.so.0")
        )
        has_oal = any(
            os.path.isfile(os.path.join(bundle_dir, p))
            for p in ("libopenal.so", "libopenal.so.1", "runtimes/linux-x64/native/libopenal.so", "runtimes/linux-arm64/native/libopenal.so")
        )
        if not has_sdl:
            errors.append("Missing native SDL2 library (libSDL2-2.0.so.0) in Linux bundle.")
        if not has_oal:
            errors.append("Missing native OpenAL library (libopenal.so / libopenal.so.1) in Linux bundle.")

    file_count = 0
    for root, _, files in os.walk(bundle_dir):
        for fname in files:
            file_count += 1
            full = os.path.join(root, fname)
            rel = os.path.relpath(full, bundle_dir).replace("\\", "/")
            low = rel.lower()
            if low.endswith(".pdb"):
                errors.append(f"Debug symbol (.pdb) found in Release desktop bundle: {rel}")
            if low.endswith(EA_EXTENSIONS) or any(f"/{m}/" in f"/{low}" for m in EA_DIR_MARKERS):
                errors.append(f"Forbidden proprietary/EA asset found in desktop bundle: {rel}")
            if "plumb" in low:
                errors.append(f"Forbidden plumbob asset found in desktop bundle: {rel}")

    dll_path = os.path.join(bundle_dir, "Dayframe.dll")
    if os.path.isfile(dll_path):
        raw = open(dll_path, "rb").read()
        if b"DebugBridge" in raw:
            errors.append("Release Dayframe.dll contains DebugBridge references.")

    print(f"[audit-desktop] dir={bundle_dir} os={target_os} files={file_count} errors={len(errors)}")
    return errors


def main() -> int:
    parser = argparse.ArgumentParser(description="Dayframe Release Artifact Hygiene & Isolation Audit")
    parser.add_argument("--apk", help="Path to signed Android Release APK")
    parser.add_argument("--abi", help="Expected Android ABI (e.g. arm64-v8a, x86_64)")
    parser.add_argument("--dll", help="Path to Dayframe.Android.dll for Release symbol check")
    parser.add_argument("--aapt2", help="Explicit path to aapt2 binary")
    parser.add_argument("--desktop", help="Path to published Desktop bundle directory")
    parser.add_argument("--os", choices=["windows", "linux"], help="Target desktop OS")
    args = parser.parse_args()

    errors: list[str] = []
    if args.apk:
        errors.extend(audit_apk(args.apk, args.abi, args.dll, args.aapt2))
    if args.desktop:
        if not args.os:
            print("ERROR: --os is required when using --desktop", file=sys.stderr)
            return 2
        errors.extend(audit_desktop(args.desktop, args.os))

    if not args.apk and not args.desktop:
        parser.print_help()
        return 2

    if errors:
        print("\nAUDIT FAILED:", file=sys.stderr)
        for e in errors:
            print(f"  - {e}", file=sys.stderr)
        return 1

    print("AUDIT PASSED: 0 policy violations.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
