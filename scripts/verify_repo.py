#!/usr/bin/env python3
"""Static verification suite for XENON Studio repository integrity.

Runs cleanly on Termux/Android with Python 3 stdlib only (no dotnet/cargo required):
1. Validates all XML, XAML, csproj, appxmanifest, rd.xml, and resw files parse cleanly.
2. Enforces 100% key parity between fr-FR and en-US Resources.resw.
3. Validates every referenced PNG asset exists, has valid PNG magic bytes, and matches expected dimensions.
4. Validates GitHub Actions YAML basic structure (tabs, required keys).
5. Scans repository files for accidental secrets, tokens, or committed signing keys.
6. Verifies all Python scripts compile cleanly via py_compile.
"""

from __future__ import annotations

import pathlib
import py_compile
import re
import struct
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
UWP_DIR = ROOT / "src" / "UI" / "XenonStudio.Xbox"

EXPECTED_ASSETS: dict[str, tuple[int, int]] = {
    "Square44x44Logo.scale-200.png": (88, 88),
    "Square44x44Logo.targetsize-24_altform-unplated.png": (24, 24),
    "Square150x150Logo.scale-200.png": (300, 300),
    "Wide310x150Logo.scale-200.png": (620, 300),
    "SplashScreen.scale-200.png": (1240, 600),
    "StoreLogo.png": (50, 50),
    "LockScreenLogo.scale-200.png": (48, 48),
}

SECRET_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    ("Google API key", re.compile(r"AIza[0-9A-Za-z_\-]{35}")),
    ("GitHub classic PAT", re.compile(r"ghp_[0-9A-Za-z]{36}")),
    ("GitHub fine-grained PAT", re.compile(r"github_pat_[0-9A-Za-z_]{40,}")),
    ("Private key block", re.compile(r"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----")),
]

FORBIDDEN_EXTS = {".pfx", ".p12", ".key", ".pem", ".snk"}


def check_xml_files(errors: list[str]) -> int:
    xml_patterns = ["*.xml", "*.xaml", "*.csproj", "*.appxmanifest", "*.resw"]
    checked = 0
    for pattern in xml_patterns:
        for path in sorted(ROOT.rglob(pattern)):
            if any(p in path.parts for p in (".git", "target", "bin", "obj", "AppPackages", "dist")):
                continue
            try:
                ET.parse(path)
                checked += 1
            except ET.ParseError as exc:
                errors.append(f"XML parse error in {path.relative_to(ROOT)}: {exc}")
    return checked


def check_resw_parity(errors: list[str]) -> int:
    fr_path = UWP_DIR / "Strings" / "fr-FR" / "Resources.resw"
    en_path = UWP_DIR / "Strings" / "en-US" / "Resources.resw"

    def load_keys(path: pathlib.Path) -> set[str]:
        tree = ET.parse(path)
        root = tree.getroot()
        headers = {h.attrib.get("name") for h in root.findall("resheader")}
        for req in ("resmimetype", "version", "reader", "writer"):
            if req not in headers:
                errors.append(f"Missing <resheader name='{req}'> in {path.relative_to(ROOT)}")
        return {d.attrib["name"] for d in root.findall("data") if "name" in d.attrib}

    fr_keys = load_keys(fr_path)
    en_keys = load_keys(en_path)
    missing_en = sorted(fr_keys - en_keys)
    missing_fr = sorted(en_keys - fr_keys)
    if missing_en:
        errors.append(f"Keys missing in en-US Resources.resw: {missing_en}")
    if missing_fr:
        errors.append(f"Keys missing in fr-FR Resources.resw: {missing_fr}")
    return len(fr_keys)


def check_assets(errors: list[str]) -> int:
    assets_dir = UWP_DIR / "Assets"
    for filename, (exp_w, exp_h) in EXPECTED_ASSETS.items():
        path = assets_dir / filename
        if not path.is_file():
            errors.append(f"Missing required PNG asset: {path.relative_to(ROOT)}")
            continue
        raw = path.read_bytes()
        if len(raw) < 24 or raw[:8] != b"\x89PNG\r\n\x1a\n" or raw[12:16] != b"IHDR":
            errors.append(f"Invalid PNG header in {path.relative_to(ROOT)}")
            continue
        w, h = struct.unpack(">II", raw[16:24])
        if (w, h) != (exp_w, exp_h):
            errors.append(f"Asset {filename} has dimensions {w}x{h}, expected {exp_w}x{exp_h}")
    return len(EXPECTED_ASSETS)


def check_workflows(errors: list[str]) -> int:
    wf_dir = ROOT / ".github" / "workflows"
    files = sorted(wf_dir.glob("*.yml"))
    if not files:
        errors.append("No GitHub Actions workflow files found.")
        return 0
    for wf in files:
        text = wf.read_text(encoding="utf-8")
        if "\t" in text:
            errors.append(f"Tab character found in YAML workflow {wf.relative_to(ROOT)}")
        for req in ("name:", "on:", "jobs:", "runs-on:"):
            if req not in text:
                errors.append(f"Missing '{req}' in workflow {wf.relative_to(ROOT)}")
    return len(files)


def check_manifest_publisher_consistency(errors: list[str]) -> None:
    manifest = (UWP_DIR / "Package.appxmanifest").read_text(encoding="utf-8")
    workflow = (ROOT / ".github" / "workflows" / "build-xbox-uwp.yml").read_text(encoding="utf-8")
    m_pub = re.search(r'Publisher="([^"]+)"', manifest)
    m_wf = re.search(r"CERT_SUBJECT:\s*(.+)", workflow)
    if not m_pub or not m_wf:
        errors.append("Could not extract Publisher from manifest or CERT_SUBJECT from workflow.")
        return
    if m_pub.group(1).strip() != m_wf.group(1).strip():
        errors.append(
            f"Publisher mismatch: manifest='{m_pub.group(1)}' vs workflow='{m_wf.group(1)}'"
        )
    if "WebView2" in manifest or "WebView2" in (UWP_DIR / "XenonStudio.Xbox.csproj").read_text(encoding="utf-8"):
        errors.append("Forbidden WebView2 reference detected (causes known Xbox crashes).")


def check_secrets(errors: list[str]) -> int:
    scanned = 0
    for path in sorted(ROOT.rglob("*")):
        if not path.is_file() or any(p in path.parts for p in (".git", "target", "bin", "obj", "AppPackages", "dist")):
            continue
        if path.suffix.lower() in FORBIDDEN_EXTS:
            errors.append(f"Forbidden key/certificate file present: {path.relative_to(ROOT)}")
            continue
        if path.suffix.lower() in {".png", ".jpg", ".pyc"}:
            continue
        scanned += 1
        text = path.read_text(encoding="utf-8", errors="ignore")
        for label, pattern in SECRET_PATTERNS:
            if pattern.search(text):
                errors.append(f"Potential secret ({label}) detected in {path.relative_to(ROOT)}")
    return scanned


def check_csproj_compiles_all_cs(errors: list[str]) -> int:
    csproj_path = UWP_DIR / "XenonStudio.Xbox.csproj"
    csproj_text = csproj_path.read_text(encoding="utf-8")
    listed = {
        m.replace("\\", "/")
        for m in re.findall(r'<Compile\s+Include="([^"]+)"', csproj_text)
    }
    count = 0
    for cs in sorted(UWP_DIR.rglob("*.cs")):
        if "obj" in cs.parts or "bin" in cs.parts:
            continue
        rel = cs.relative_to(UWP_DIR).as_posix()
        count += 1
        if rel not in listed:
            errors.append(f"C# file not listed in XenonStudio.Xbox.csproj: {rel}")
    return count


def check_python_scripts(errors: list[str]) -> int:
    scripts = sorted((ROOT / "scripts").glob("*.py"))
    for script in scripts:
        try:
            py_compile.compile(str(script), doraise=True)
        except py_compile.PyCompileError as exc:
            errors.append(f"Python syntax error in {script.relative_to(ROOT)}: {exc}")
    return len(scripts)


def main() -> int:
    errors: list[str] = []
    n_xml = check_xml_files(errors)
    n_resw = check_resw_parity(errors)
    n_assets = check_assets(errors)
    n_wf = check_workflows(errors)
    check_manifest_publisher_consistency(errors)
    n_sec = check_secrets(errors)
    n_cs = check_csproj_compiles_all_cs(errors)
    n_py = check_python_scripts(errors)

    print("RA Static Verification Report")
    print(f"  XML/XAML/manifest files parsed : {n_xml}")
    print(f"  FR/EN localized keys (parity)  : {n_resw}")
    print(f"  PNG assets verified            : {n_assets}")
    print(f"  GitHub Actions workflows       : {n_wf}")
    print(f"  C# files wired in csproj       : {n_cs}")
    print(f"  Files scanned for secrets      : {n_sec}")
    print(f"  Python scripts compiled        : {n_py}")

    if errors:
        print("\nERRORS FOUND:", file=sys.stderr)
        for err in errors:
            print(f"  [FAIL] {err}", file=sys.stderr)
        return 1

    print("\nRESULT: ALL CHECKS PASSED (0 errors).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
