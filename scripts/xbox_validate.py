#!/usr/bin/env python3
"""End-to-end Xbox Series S RA-X validation over Device Portal.

Flow: preflight -> optional MSIX deploy -> ensure LocalState/models -> upload model
-> upload validation trigger -> launch app -> poll result -> download logs.
Never prints credentials; artifacts default to ignored dist/xbox-validation/.
"""

from __future__ import annotations

import argparse
import json
import pathlib
import sys
import tempfile
import time

import xbox_deploy as xd

TRIGGER_FILE = "run_rax_validation.json"
RESULT_FILE = "rax_validation_result.json"


def _write_json(path: pathlib.Path, data: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def _find_item(items: list[dict], name: str) -> dict | None:
    for item in items:
        if str(item.get("Name", "")).casefold() == name.casefold():
            return item
    return None


def _decode_json(raw: bytes) -> dict:
    return json.loads(raw.decode("utf-8-sig"))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Run real RA-X validation on an Xbox Series S/X via Device Portal")
    parser.add_argument("--host", help="Device Portal URL (default from config or xbox_deploy default)")
    parser.add_argument("--package", help="Optional MSIX/APPX to deploy before validating")
    parser.add_argument("--deps-dir", help="Optional Dependencies/x64 directory for --package")
    parser.add_argument("--model", help="Local GGUF file to upload into LocalState/models")
    parser.add_argument("--remote-model-name", help="Remote GGUF filename (default: basename of --model)")
    parser.add_argument("--force-upload", action="store_true", help="Upload model even if same name/size exists")
    parser.add_argument("--prompt", default="What is RA-X in one sentence?")
    parser.add_argument("--max-tokens", type=int, default=64)
    parser.add_argument("--temperature", type=float, default=0.2)
    parser.add_argument("--ctx", type=int, default=2048)
    parser.add_argument("--app-name", default="XENONStudio.Xbox", help="Installed package Name to resolve")
    parser.add_argument("--app-id", help="Package relative application id (default from package record or App)")
    parser.add_argument("--preflight-only", action="store_true", help="Only verify connectivity/auth/package presence")
    parser.add_argument("--timeout", type=float, default=900.0, help="Seconds to wait for final validation result")
    parser.add_argument("--poll-interval", type=float, default=2.0)
    parser.add_argument("--upload-timeout", type=float, default=1800.0)
    parser.add_argument("--output-dir", default="dist/xbox-validation")
    args = parser.parse_args(argv)

    host = xd._resolve_host(args.host)
    outdir = pathlib.Path(args.output_dir).expanduser().resolve()
    try:
        pkg_path = pathlib.Path(args.package).expanduser().resolve() if args.package else None
        deps_dir = pathlib.Path(args.deps_dir).expanduser().resolve() if args.deps_dir else None
        if pkg_path is not None and not pkg_path.is_file():
            raise FileNotFoundError(f"Package file not found: {pkg_path}")
        if deps_dir is not None and not deps_dir.is_dir():
            raise FileNotFoundError(f"Dependencies directory not found: {deps_dir}")

        auth = xd._get_auth_header()
        print(f"Device Portal: {host}")
        csrf = xd._acquire_csrf_session(host, auth)
        status, reason, machine_body, _ = xd._request(
            host, "GET", "/api/os/machinename", auth, timeout=30.0
        )
        if status != 200:
            raise RuntimeError(f"Machine name request failed (HTTP {status} {reason}): {machine_body.strip()}")
        machine = json.loads(machine_body)
        print(f"Connected: {machine.get('ComputerName', 'Xbox')}")

        if args.preflight_only:
            packages = xd.list_installed_packages(host, auth)
            installed = xd.find_installed_package(packages, args.app_name)
            preflight = {
                "host": host,
                "computer_name": machine.get("ComputerName"),
                "local_package": str(pkg_path) if pkg_path else None,
                "deps_dir": str(deps_dir) if deps_dir else None,
                "installed_package": installed,
                "packages_count": len(packages),
            }
            _write_json(outdir / "preflight.json", preflight)
            if pkg_path is None and not installed:
                raise RuntimeError(
                    f"Preflight found no installed package matching {args.app_name!r}; "
                    "pass --package with a local MSIX for deployment."
                )
            print(f"Preflight OK; wrote {outdir / 'preflight.json'}")
            return 0

        if pkg_path is not None:
            print(f"Deploying {pkg_path.name} ...")
            install_result = xd.deploy_package(
                host, auth, pkg_path, deps_dir, csrf_headers=csrf, progress=print
            )
            print(f"Package install finished: {install_result}")
        else:
            print("No --package provided; using currently installed Xbox package.")

        packages = xd.list_installed_packages(host, auth)
        pkg = xd.find_installed_package(packages, args.app_name)
        if not pkg:
            raise RuntimeError(
                f"Package {args.app_name!r} not found on Xbox; deploy an Xbox build containing the RA-X DLLs first."
            )
        package_full_name = str(pkg.get("PackageFullName", ""))
        if not package_full_name:
            raise RuntimeError("Installed package record has no PackageFullName.")
        app_id = args.app_id or str(pkg.get("PackageRelativeId", "") or "App")
        print(f"Package: {pkg.get('Name')} {pkg.get('PackageFullName')}")

        preflight = {
            "host": host,
            "computer_name": machine.get("ComputerName"),
            "package": pkg,
            "packages_count": len(packages),
        }
        _write_json(outdir / "preflight.json", preflight)

        local_model = pathlib.Path(args.model).expanduser().resolve() if args.model else None
        remote_model = (
            args.remote_model_name
            if args.remote_model_name
            else (local_model.name if local_model else "")
        )
        if local_model is not None:
            if not local_model.is_file():
                raise FileNotFoundError(f"Model file not found: {local_model}")
            xd.ensure_local_folder(
                host, auth, package_full_name, ["LocalState"], "models", csrf_headers=csrf
            )
            existing = _find_item(
                xd.list_local_items(host, auth, package_full_name, ["LocalState", "models"]),
                remote_model,
            )
            local_size = local_model.stat().st_size
            remote_size = int(existing.get("FileSize", -1)) if existing else -1
            if not args.force_upload and existing and remote_size == local_size:
                print(f"Model already on Xbox with matching size ({local_size} bytes): {remote_model}")
            else:
                print(f"Uploading model {local_model.name} ({local_size} bytes) -> LocalState/models/{remote_model} ...")
                up_status, up_reason, up_body = xd.upload_local_file(
                    host,
                    auth,
                    package_full_name,
                    ["LocalState", "models"],
                    local_model,
                    remote_name=remote_model,
                    csrf_headers=csrf,
                    timeout=args.upload_timeout,
                )
                print(f"Upload complete: HTTP {up_status} {up_reason}".rstrip())
                if up_body.strip():
                    print(up_body.strip()[:500])
                uploaded = None
                for _ in range(5):
                    uploaded = _find_item(
                        xd.list_local_items(host, auth, package_full_name, ["LocalState", "models"]),
                        remote_model,
                    )
                    if uploaded and int(uploaded.get("FileSize", -1)) == local_size:
                        break
                    time.sleep(1.0)
                if not uploaded or int(uploaded.get("FileSize", -1)) != local_size:
                    raise RuntimeError(
                        f"Uploaded model verification failed for {remote_model}: expected {local_size} bytes, "
                        f"remote={uploaded!r}"
                    )
        elif remote_model:
            print(f"No local model upload requested; app will use specified remote model: {remote_model}")

        trigger = {
            "model": remote_model,
            "prompt": args.prompt,
            "max_tokens": args.max_tokens,
            "temperature": args.temperature,
            "context": args.ctx,
            "use_gpu": True,
        }
        _write_json(outdir / "xbox_validation_trigger.json", trigger)

        try:
            st_code, st_reason, st_body = xd.stop_installed_package(
                host, auth, package_full_name, csrf_headers=csrf
            )
            print(f"Stop existing app: HTTP {st_code} {st_reason}".rstrip())
        except Exception as exc:
            print(f"Warning: could not stop previous app instance: {exc}")

        del_status = xd.delete_local_file(
            host, auth, package_full_name, ["LocalState"], RESULT_FILE, csrf_headers=csrf
        )
        print(f"Cleared previous validation result marker (HTTP {del_status})")

        with tempfile.TemporaryDirectory() as tmp:
            trigger_path = pathlib.Path(tmp) / TRIGGER_FILE
            trigger_path.write_text(json.dumps(trigger, indent=2), encoding="utf-8")
            xd.upload_local_file(
                host,
                auth,
                package_full_name,
                ["LocalState"],
                trigger_path,
                remote_name=TRIGGER_FILE,
                csrf_headers=csrf,
                timeout=60.0,
            )
        print("Uploaded run_rax_validation.json; launching app...")
        launch_status, launch_reason, launch_body = xd.launch_installed_package(
            host, auth, package_full_name, app_id=app_id, csrf_headers=csrf
        )
        print(f"Launch: HTTP {launch_status} {launch_reason}".rstrip())
        if launch_body.strip():
            print(launch_body.strip()[:500])

        deadline = time.monotonic() + args.timeout
        last_state = None
        result = None
        result_raw = None
        while time.monotonic() < deadline:
            raw = xd.download_local_file(
                host, auth, package_full_name, ["LocalState"], RESULT_FILE, timeout=30.0
            )
            if raw is not None:
                try:
                    obj = _decode_json(raw)
                except Exception as exc:
                    print(f"Warning: invalid result JSON while polling: {exc}")
                else:
                    state = str(obj.get("state", ""))
                    if state != last_state:
                        print(f"Xbox validation state: {state or '<empty>'}")
                        last_state = state
                    if state in ("passed", "failed"):
                        result = obj
                        result_raw = raw
                        break
            time.sleep(max(0.2, args.poll_interval))
        if result is None or result_raw is None:
            raise TimeoutError(
                f"Timed out after {args.timeout:.0f}s waiting for {RESULT_FILE}. "
                "Check Xbox screen/Portal reachability and that the app includes RaxValidationService."
            )

        outdir.mkdir(parents=True, exist_ok=True)
        (outdir / "xbox_validation_result.json").write_bytes(result_raw)
        for extra_name in ("boot_log.txt", "diagnostics.log"):
            extra = xd.download_local_file(
                host, auth, package_full_name, ["LocalState"], extra_name, timeout=30.0
            )
            if extra is not None:
                (outdir / extra_name).write_bytes(extra)

        checks = result.get("checks") or {}
        generation = result.get("generation") or {}
        probe = result.get("hardware_probe") or {}
        engine = result.get("engine_after") or {}
        print("\n--- Xbox RA-X validation result ---")
        print(f"State: {result.get('state')} | passed={result.get('passed')} | elapsed={result.get('elapsed_ms')} ms")
        for key in (
            "device_is_xbox",
            "local_storage_ok",
            "password_vault_ok",
            "probe_ok",
            "supports_dp4a",
            "engine_loaded",
            "gpu_enabled",
            "gpu_offloaded_matrices",
            "generation_ok",
            "gpu_used",
            "non_empty_output",
        ):
            print(f"  {key}: {checks.get(key)}")
        print(f"Adapter: {probe.get('adapter_name')} | SM {probe.get('shader_model')} | UMA={probe.get('uma')}")
        print(
            f"Engine: {engine.get('engine_version')} | layers={engine.get('layers')} | "
            f"GPU={engine.get('gpu_adapter')} | {engine.get('gpu_offloaded_matrices')} matrices"
        )
        print(
            f"Generation: prompt={generation.get('prompt_tokens')} tok, "
            f"generated={generation.get('generated_tokens')} tok, "
            f"prefill={generation.get('prefill_tok_s')} tok/s, decode={generation.get('decode_tok_s')} tok/s, "
            f"gpu_used={generation.get('gpu_used')}"
        )
        if result.get("error"):
            print(f"Error: {result.get('error')}")
        print(f"Output: {generation.get('text')}")
        print(f"Artifacts: {outdir}")
        if result.get("passed") is True:
            return 0
        return 2
    except KeyboardInterrupt:
        print("\nCancelled.", file=sys.stderr)
        return 130
    except Exception as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
