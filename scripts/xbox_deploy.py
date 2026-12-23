#!/usr/bin/env python3
"""Termux-friendly Xbox Device Portal deployment CLI for XENON Studio.

Uses only the Python 3 standard library. Never stores credentials in the
repository and pins self-signed Xbox Dev Mode TLS certificate fingerprints
explicitly in ~/.config/xenon-studio/trusted_certs.json.
"""

from __future__ import annotations

import argparse
import base64
import getpass
import hashlib
import http.client
import json
import os
import pathlib
import socket
import ssl
import sys
import time
import urllib.parse
import uuid

CONFIG_DIR = pathlib.Path.home() / ".config" / "xenon-studio"
CONFIG_FILE = CONFIG_DIR / "device.json"
TRUSTED_CERTS_FILE = CONFIG_DIR / "trusted_certs.json"
DEFAULT_HOST = "https://192.168.1.16:11443"


def _load_json(path: pathlib.Path, default: dict) -> dict:
    if not path.exists():
        return dict(default)
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except Exception:
        return dict(default)


def _save_json(path: pathlib.Path, data: dict) -> None:
    CONFIG_DIR.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    try:
        os.chmod(path, 0o600)
    except OSError:
        pass


def _parse_host(url: str) -> tuple[str, int, bool]:
    parsed = urllib.parse.urlparse(url)
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise ValueError(f"Invalid Device Portal URL: {url}")
    use_tls = parsed.scheme == "https"
    port = parsed.port or (11443 if use_tls else 80)
    return parsed.hostname, port, use_tls


def _fetch_cert_fingerprint(hostname: str, port: int, timeout: float = 8.0) -> str:
    ctx = ssl.create_default_context()
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    with socket.create_connection((hostname, port), timeout=timeout) as raw_sock:
        with ctx.wrap_socket(raw_sock, server_hostname=hostname) as tls_sock:
            der = tls_sock.getpeercert(binary_form=True)
            if not der:
                raise RuntimeError("No peer TLS certificate returned by Device Portal.")
            return hashlib.sha256(der).hexdigest().upper()


def _verify_and_connect(host_url: str, timeout: float = 30.0) -> http.client.HTTPConnection:
    hostname, port, use_tls = _parse_host(host_url)
    if not use_tls:
        return http.client.HTTPConnection(hostname, port, timeout=timeout)

    trusted = _load_json(TRUSTED_CERTS_FILE, {})
    endpoint_key = f"{hostname}:{port}"
    pinned_fp = trusted.get(endpoint_key)

    actual_fp = _fetch_cert_fingerprint(hostname, port, timeout=min(timeout, 10.0))
    if pinned_fp != actual_fp:
        raise RuntimeError(
            f"Untrusted TLS certificate for {endpoint_key}.\n"
            f"  SHA-256: {actual_fp}\n"
            f"  Pinned : {pinned_fp or '<none>'}\n"
            f"Run: python3 scripts/xbox_deploy.py config --host {host_url} --trust-cert"
        )

    # Pin verified above on the exact endpoint; disable CA validation since Xbox
    # Device Portal uses a local self-signed certificate.
    ctx = ssl.create_default_context()
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    raw_sock = socket.create_connection((hostname, port), timeout=timeout)
    tls_sock = ctx.wrap_socket(raw_sock, server_hostname=hostname)
    if hashlib.sha256(tls_sock.getpeercert(binary_form=True)).hexdigest().upper() != pinned_fp:
        tls_sock.close()
        raise RuntimeError("TLS certificate changed during connection handshake; aborting.")

    conn = http.client.HTTPSConnection(hostname, port, timeout=timeout, context=ctx)
    conn.sock = tls_sock
    return conn


def _get_auth_header() -> str | None:
    if "XBOX_PORTAL_USER" in os.environ:
        user = os.environ["XBOX_PORTAL_USER"].strip()
    else:
        user = input("Device Portal username (press Enter if auth disabled): ").strip()
    if not user:
        return None
    if "XBOX_PORTAL_PASS" in os.environ:
        password = os.environ["XBOX_PORTAL_PASS"]
    else:
        password = getpass.getpass("Device Portal password: ")
    token = base64.b64encode(f"{user}:{password}".encode("utf-8")).decode("ascii")
    return f"Basic {token}"


def _parse_cookies_and_csrf(set_cookie_headers: list[str]) -> tuple[str | None, str | None]:
    cookie_pairs: list[str] = []
    csrf_token: str | None = None
    for header in set_cookie_headers:
        first_part = header.split(";", 1)[0].strip()
        if "=" not in first_part:
            continue
        name, value = first_part.split("=", 1)
        name = name.strip()
        value = value.strip()
        cookie_pairs.append(f"{name}={value}")
        if name.lower() == "csrf-token":
            csrf_token = urllib.parse.unquote(value.strip('"'))
    cookie_header = "; ".join(cookie_pairs) if cookie_pairs else None
    return cookie_header, csrf_token


def _encode_multipart(files: list[tuple[str, pathlib.Path]]) -> tuple[bytes, str]:
    boundary = f"----XenonStudioBoundary{uuid.uuid4().hex}"
    body = bytearray()
    for field_name, file_path in files:
        data = file_path.read_bytes()
        body.extend(f"--{boundary}\r\n".encode("utf-8"))
        body.extend(
            f'Content-Disposition: form-data; name="{field_name}"; filename="{file_path.name}"\r\n'.encode("utf-8")
        )
        body.extend(b"Content-Type: application/octet-stream\r\n\r\n")
        body.extend(data)
        body.extend(b"\r\n")
    body.extend(f"--{boundary}--\r\n".encode("utf-8"))
    return bytes(body), f"multipart/form-data; boundary={boundary}"


def _request(
    host_url: str,
    method: str,
    path: str,
    auth_header: str | None,
    body: bytes | None = None,
    content_type: str | None = None,
    extra_headers: dict[str, str] | None = None,
    timeout: float = 60.0,
) -> tuple[int, str, str, list[str]]:
    conn = _verify_and_connect(host_url, timeout=timeout)
    try:
        headers: dict[str, str] = {}
        if auth_header:
            headers["Authorization"] = auth_header
        if content_type:
            headers["Content-Type"] = content_type
        if extra_headers:
            headers.update(extra_headers)
        conn.request(method, path, body=body, headers=headers)
        resp = conn.getresponse()
        raw = resp.read().decode("utf-8", errors="replace")
        cookies = resp.headers.get_all("Set-Cookie") or []
        return resp.status, resp.reason or "", raw, cookies
    finally:
        conn.close()


def _acquire_csrf_session(host_url: str, auth_header: str | None) -> dict[str, str]:
    """Performs an initial GET to validate auth/connectivity and obtain CSRF cookies."""
    status, reason, _body, set_cookies = _request(
        host_url, "GET", "/api/os/machinename", auth_header, timeout=15.0
    )
    if status == 401:
        raise RuntimeError(
            "Authentication failed (HTTP 401). Check your Xbox Device Portal username/password, "
            "or press Enter if auth is disabled."
        )
    if status >= 400:
        raise RuntimeError(
            f"Device Portal handshake failed (HTTP {status} {reason}). Check URL and Dev Mode status."
        )
    cookie_header, csrf_token = _parse_cookies_and_csrf(set_cookies)
    headers: dict[str, str] = {}
    if cookie_header:
        headers["Cookie"] = cookie_header
    if csrf_token:
        headers["X-CSRF-Token"] = csrf_token
    return headers


def _resolve_host(cli_host: str | None) -> str:
    cfg = _load_json(CONFIG_FILE, {"host": DEFAULT_HOST})
    return (cli_host or cfg.get("host") or DEFAULT_HOST).rstrip("/")


def cmd_config(args: argparse.Namespace) -> int:
    cfg = _load_json(CONFIG_FILE, {"host": DEFAULT_HOST})
    if args.host:
        _parse_host(args.host)
        cfg["host"] = args.host.rstrip("/")
        _save_json(CONFIG_FILE, cfg)
        print(f"Saved Device Portal host: {cfg['host']}")
    else:
        print(f"Current Device Portal host: {cfg['host']}")

    if args.trust_cert:
        hostname, port, use_tls = _parse_host(cfg["host"])
        if not use_tls:
            print("Host uses plain HTTP; no TLS certificate to pin.")
            return 0
        fp = _fetch_cert_fingerprint(hostname, port)
        print(f"Peer TLS certificate SHA-256 for {hostname}:{port}:\n  {fp}")
        if not args.yes:
            reply = input("Pin and trust this local Xbox Dev Mode certificate? [y/N]: ").strip().lower()
            if reply not in ("y", "yes", "o", "oui"):
                print("Aborted; certificate not trusted.")
                return 1
        trusted = _load_json(TRUSTED_CERTS_FILE, {})
        trusted[f"{hostname}:{port}"] = fp
        _save_json(TRUSTED_CERTS_FILE, trusted)
        print("Certificate fingerprint pinned securely.")
    return 0


def cmd_info(args: argparse.Namespace) -> int:
    host = _resolve_host(args.host)
    auth = _get_auth_header()
    status, reason, body, _ = _request(host, "GET", "/api/os/machinename", auth)
    print(f"GET /api/os/machinename -> HTTP {status} {reason}".rstrip())
    print(body)
    return 0 if status == 200 else 1


def cmd_apps(args: argparse.Namespace) -> int:
    host = _resolve_host(args.host)
    auth = _get_auth_header()
    status, reason, body, _ = _request(host, "GET", "/api/app/packagemanager/packages", auth)
    if status != 200:
        print(f"HTTP {status} {reason}: {body}".strip(), file=sys.stderr)
        return 1
    data = json.loads(body)
    packages = data.get("InstalledPackages", [])
    print(f"Installed packages ({len(packages)}):")
    for pkg in packages:
        name = pkg.get("Name", "?")
        full = pkg.get("PackageFullName", "?")
        origin = pkg.get("PackageOrigin", "?")
        print(f"  - {name} | {full} (origin={origin})")
    return 0


def cmd_deploy(args: argparse.Namespace) -> int:
    host = _resolve_host(args.host)
    package_path = pathlib.Path(args.package).expanduser().resolve()
    if not package_path.is_file():
        print(f"Package file not found: {package_path}", file=sys.stderr)
        return 1

    files: list[tuple[str, pathlib.Path]] = [(package_path.name, package_path)]
    if args.deps_dir:
        deps_path = pathlib.Path(args.deps_dir).expanduser().resolve()
        if not deps_path.is_dir():
            print(f"Dependencies directory not found: {deps_path}", file=sys.stderr)
            return 1
        for dep in sorted(deps_path.iterdir()):
            if dep.is_file() and dep.suffix.lower() in (".appx", ".msix"):
                files.append((dep.name, dep))

    auth = _get_auth_header()
    csrf_headers = _acquire_csrf_session(host, auth)

    print(f"Uploading {len(files)} file(s) to {host}...")
    body, ctype = _encode_multipart(files)
    query = urllib.parse.urlencode({"package": package_path.name})
    status, reason, resp, _ = _request(
        host,
        "POST",
        f"/api/app/packagemanager/package?{query}",
        auth,
        body=body,
        content_type=ctype,
        extra_headers=csrf_headers,
        timeout=300.0,
    )
    print(f"POST /api/app/packagemanager/package -> HTTP {status} {reason}".rstrip())
    if status not in (200, 202, 204):
        print(resp, file=sys.stderr)
        return 1

    print("Polling installation status...")
    for attempt in range(1, 61):
        st_code, st_reason, st_body, _ = _request(
            host, "GET", "/api/app/packagemanager/state", auth, extra_headers=csrf_headers
        )
        if st_code == 200:
            print(f"Installation finished (attempt {attempt}): {st_body}")
            return 0
        if st_code == 204:
            print(f"  [{attempt}/60] Installing...")
            time.sleep(2.0)
            continue
        print(f"Unexpected state HTTP {st_code} {st_reason}: {st_body}", file=sys.stderr)
        return 1

    print("Timed out waiting for installation state.", file=sys.stderr)
    return 1


def cmd_launch(args: argparse.Namespace) -> int:
    host = _resolve_host(args.host)
    auth = _get_auth_header()
    csrf_headers = _acquire_csrf_session(host, auth)
    params = {"appid": base64.b64encode(args.appid.encode("utf-8")).decode("ascii")}
    if args.package:
        params["package"] = base64.b64encode(args.package.encode("utf-8")).decode("ascii")
    query = urllib.parse.urlencode(params)
    status, reason, body, _ = _request(
        host, "POST", f"/api/taskmanager/app?{query}", auth, extra_headers=csrf_headers
    )
    print(f"POST /api/taskmanager/app -> HTTP {status} {reason} {body}".strip())
    return 0 if status in (200, 204) else 1


def cmd_stop(args: argparse.Namespace) -> int:
    host = _resolve_host(args.host)
    auth = _get_auth_header()
    csrf_headers = _acquire_csrf_session(host, auth)
    query = urllib.parse.urlencode(
        {
            "package": base64.b64encode(args.package.encode("utf-8")).decode("ascii"),
            "forcestop": "yes",
        }
    )
    status, reason, body, _ = _request(
        host, "DELETE", f"/api/taskmanager/app?{query}", auth, extra_headers=csrf_headers
    )
    print(f"DELETE /api/taskmanager/app -> HTTP {status} {reason} {body}".strip())
    return 0 if status in (200, 204) else 1


def cmd_uninstall(args: argparse.Namespace) -> int:
    host = _resolve_host(args.host)
    auth = _get_auth_header()
    csrf_headers = _acquire_csrf_session(host, auth)
    query = urllib.parse.urlencode({"package": args.package})
    status, reason, body, _ = _request(
        host, "DELETE", f"/api/app/packagemanager/package?{query}", auth, extra_headers=csrf_headers
    )
    print(f"DELETE /api/app/packagemanager/package -> HTTP {status} {reason} {body}".strip())
    if status not in (200, 202, 204):
        return 1
    if status == 202:
        for attempt in range(1, 31):
            st_code, st_reason, st_body, _ = _request(
                host, "GET", "/api/app/packagemanager/state", auth, extra_headers=csrf_headers
            )
            if st_code == 200:
                print(f"Uninstall finished (attempt {attempt}): {st_body}")
                return 0
            if st_code == 204:
                time.sleep(1.0)
                continue
            print(f"Unexpected state HTTP {st_code} {st_reason}: {st_body}", file=sys.stderr)
            return 1
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="XENON Studio — Xbox Device Portal CLI for Termux (stdlib only)"
    )
    parser.add_argument("--host", help=f"Override Device Portal URL (default from config or {DEFAULT_HOST})")
    sub = parser.add_subparsers(dest="command", required=True)

    p_cfg = sub.add_parser("config", help="View or update Device Portal URL and TLS cert pinning")
    p_cfg.add_argument("--host", help="Set Device Portal URL (e.g. https://192.168.1.16:11443)")
    p_cfg.add_argument("--trust-cert", action="store_true", help="Inspect and pin the Xbox Dev Mode TLS fingerprint")
    p_cfg.add_argument("--yes", action="store_true", help="Skip interactive confirmation prompt")
    p_cfg.set_defaults(func=cmd_config)

    p_info = sub.add_parser("info", help="Check connectivity and print Xbox machine name")
    p_info.set_defaults(func=cmd_info)

    p_apps = sub.add_parser("apps", help="List installed Xbox Dev Mode packages")
    p_apps.set_defaults(func=cmd_apps)

    p_dep = sub.add_parser("deploy", help="Upload and install MSIX/APPX package with optional dependencies")
    p_dep.add_argument("package", help="Path to .msix or .appx package")
    p_dep.add_argument("--deps-dir", help="Optional path to Dependencies/x64 directory")
    p_dep.set_defaults(func=cmd_deploy)

    p_launch = sub.add_parser("launch", help="Launch an installed app on Xbox")
    p_launch.add_argument("--appid", required=True, help="Package Relative Application ID (e.g. App)")
    p_launch.add_argument("--package", help="Optional PackageFullName")
    p_launch.set_defaults(func=cmd_launch)

    p_stop = sub.add_parser("stop", help="Force-stop a running app on Xbox")
    p_stop.add_argument("--package", required=True, help="PackageFullName")
    p_stop.set_defaults(func=cmd_stop)

    p_un = sub.add_parser("uninstall", help="Uninstall a package from Xbox")
    p_un.add_argument("package", help="PackageFullName")
    p_un.set_defaults(func=cmd_uninstall)

    return parser


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()
    try:
        return args.func(args)
    except KeyboardInterrupt:
        print("\nCancelled.", file=sys.stderr)
        return 130
    except Exception as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
