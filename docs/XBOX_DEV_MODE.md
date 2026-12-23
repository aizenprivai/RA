# Xbox Developer Mode & Termux Deployment Guide

This guide describes how to deploy **XENON Studio** to an Xbox Series S / X in Developer Mode directly from an Android smartphone running **Termux** — without a physical PC.

## 1. Security Rules

- **Never** hardcode or commit Xbox Device Portal credentials.
- **Never** expose port `11443` to the public internet — use your trusted local network only.
- Your current initial endpoint is `https://192.168.1.16:11443`, which can change over DHCP. Always update it cleanly via:
  ```bash
  python3 scripts/xbox_deploy.py config --host https://<NEW_IP>:11443
  ```
- Local config and pinned certificate fingerprints live **outside** the repo in `~/.config/xenon-studio/`.

## 2. Configure Xbox Developer Mode

1. Boot your Xbox Series S/X into **Developer Mode**.
2. Open **Remote Access Settings** and verify **Enable Xbox Device Portal** is checked.
3. Note the current URL (`https://<IP>:11443`) and your Device Portal username/password.
4. Keep both your Xiaomi 15T and Xbox on the same local Wi-Fi/LAN.

## 3. Retrieve the Build Artifact from GitHub Actions

After pushing to `main` (or running `build-xbox-uwp` manually):
1. Open the GitHub Actions run for **Build Xbox UWP Package**.
2. Download the **`XenonStudio-Xbox-x64`** artifact.
3. Extract it on Termux (e.g., `~/downloads/xenon-dist/`). It contains:
   - `XenonStudio.Xbox_0.4.0.0_x64.msix` (or `.appx`)
   - `XenonStudio-Dev.cer` (public dev certificate)
   - `Dependencies/x64/*.appx` (WinUI 2 / VCLibs / .NET Native runtime packages)
   - `build-metadata.json`

## 4. Pin the Device Portal TLS Certificate & Verify Connectivity

Xbox Device Portal uses a local self-signed HTTPS certificate. `scripts/xbox_deploy.py` inspects and verifies the SHA-256 certificate fingerprint before sending credentials:

```bash
python3 scripts/xbox_deploy.py config --host https://192.168.1.16:11443 --trust-cert
python3 scripts/xbox_deploy.py info
python3 scripts/xbox_deploy.py apps
```

When prompted for credentials, you can type them interactively (hidden input) or set temporary shell variables for the current session:
```bash
export XBOX_PORTAL_USER="your_portal_user"
read -s -p "Device Portal password: " XBOX_PORTAL_PASS; echo
export XBOX_PORTAL_PASS
```
*(Remember to `unset XBOX_PORTAL_PASS` afterwards.)*

## 5. Deploy & Launch XENON Studio

```bash
./xbox pull
./xbox deploy
```

To inspect installed packages and launch XENON Studio directly:
```bash
python3 scripts/xbox_deploy.py apps
python3 scripts/xbox_deploy.py launch --appid App --package "<PackageFullName>"
./xbox launch
```

## 6. Automated RA-X Validation on Xbox

`scripts/xbox_validate.py` verifies real console execution end to end: it optionally deploys the MSIX, uploads a GGUF model into `LocalState/models/`, uploads `LocalState/run_rax_validation.json`, restarts the app, polls `LocalState/rax_validation_result.json`, and downloads the result plus available logs.

**Package requirement:** use the signed CI artifact from `./xbox pull`, or a locally signed build; the MSIX must contain `xenon_core.dll`, `rax_probe.dll`, and `rax_engine.dll` at the package root. A local MSBuild run can verify packaging (it is **unsigned** by default because `AppxPackageSigningEnabled=false`) with:
```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  'src\UI\XenonStudio.Xbox\XenonStudio.Xbox.csproj' `
  /t:Rebuild /p:Configuration=Release /p:Platform=x64 `
  /p:TargetPlatformVersion=10.0.26100.0
```
Use the target platform version matching the installed Windows SDK (`10.0.19041.0` is the project default for CI/Xbox). Do not deploy the unsigned local package to Xbox without signing it first.

**Preflight (no changes to the Xbox):**
```bash
./xbox validate --host https://<XBOX_IP>:11443 --preflight-only
./xbox validate --host https://<XBOX_IP>:11443 --preflight-only \
  --package ~/downloads/xenon-x64/XenonStudio.Xbox_0.4.0.0_x64.msix
```

**Full run (example: Qwen2.5 0.5B Q4_K_M):**
```bash
./xbox validate \
  --host https://<XBOX_IP>:11443 \
  --package ~/downloads/xenon-x64/XenonStudio.Xbox_0.4.0.0_x64.msix \
  --deps-dir ~/downloads/xenon-x64/Dependencies/x64 \
  --model ~/models/Qwen2.5-0.5B-Instruct-Q4_K_M.gguf \
  --prompt "What is RA-X in one sentence?" \
  --max-tokens 64 --ctx 2048 \
  --output-dir ~/downloads/xbox-validation
```
- Omit `--package` and `--deps-dir` when the matching package is already installed.
- A remote model with the same name and byte size is reused; pass `--force-upload` to replace it.
- Exit codes: `0` = validation passed, `2` = validation ran but failed, `1` = connection/setup error.
- Artifacts: `preflight.json`, `xbox_validation_trigger.json`, `xbox_validation_result.json`, and optional `boot_log.txt` / `diagnostics.log` in the output directory.

Passing requires **all** of: `device_is_xbox`, `local_storage_ok`, `password_vault_ok`, `probe_ok`, `supports_dp4a`, `engine_loaded`, `gpu_enabled`, `generation_ok`, `gpu_used`, and `non_empty_output`; the script also reports offloaded matrix count, prefill/decode tok/s, adapter details, and generated text. Never claim Xbox Series S performance from desktop numbers — record this result separately.

## 7. Verification Checklist (Phase 1 Gate — OPEN pending final physical confirmation)

- Run `./xbox validate` with a real GGUF and confirm `state: "passed"` / `passed: true` in `xbox_validation_result.json`.
- On the Xbox screen inside RA:
- Confirm device family displays `Windows.Xbox`.
- Confirm **LocalFolder R/W** reports `OK`.
- Confirm **PasswordVault** reports `OK`.
- Confirm **xenon_core.dll Health Check** reports `OK` (7/7 subsystem self-tests on real Xbox Series S hardware).
- If `xenon_core.dll` shows a graceful load error, copy the diagnostic message and inspect `Dependencies/x64` or the `build-xbox-uwp` CI log.
- Test the Xbox controller: `LB/RB` switches tabs, `Y` opens the command palette, `Menu` opens the radial menu, and the top-bar agent pills pulse smoothly.

## 8. Notes on Self-Signed Signing

If GitHub Actions builds with an ephemeral self-signed certificate matching `CN=XENON-Studio-Dev`, Xbox Developer Mode accepts sideload packages installed via Device Portal. For permanent consistent signing across updates, optionally store a private dev `.pfx` as GitHub repository secrets `XENON_CERT_BASE64` and `XENON_CERT_PASSWORD` (never commit the `.pfx`).
