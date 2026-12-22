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
   - `XenonStudio.Xbox_0.1.0.0_x64.msix` (or `.appx`)
   - `XenonStudio.Xbox_0.1.0.0_x64.cer` (public dev certificate)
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
python3 scripts/xbox_deploy.py deploy \
  ~/downloads/xenon-dist/XenonStudio.Xbox_0.1.0.0_x64.msix \
  --deps-dir ~/downloads/xenon-dist/Dependencies/x64
```

To inspect installed packages and launch XENON Studio directly:
```bash
python3 scripts/xbox_deploy.py apps
python3 scripts/xbox_deploy.py launch --appid App --package "<PackageFullName>"
```

## 6. First Launch Verification Checklist (Phase 1 Gate)

On the Xbox screen inside XENON Studio:
- Confirm device family displays `Windows.Xbox`.
- Confirm **LocalFolder R/W** reports `OK`.
- Confirm **PasswordVault** reports `OK`.
- Confirm **xenon_core.dll Health Check** reports `OK` (proves Rust `x86_64-uwp-windows-msvc` native DLL loads and passes all 6 subsystem self-tests on real Xbox Series S hardware!).
- If `xenon_core.dll` shows a graceful load error, copy the diagnostic message and inspect `Dependencies/x64` or the `build-xbox-uwp` CI log.
- Test the Xbox controller: `LB/RB` switches tabs, `Y` opens the command palette, `Menu` opens the radial menu, and the top-bar agent pills pulse smoothly.

## 7. Notes on Self-Signed Signing

If GitHub Actions builds with an ephemeral self-signed certificate matching `CN=XENON-Studio-Dev`, Xbox Developer Mode accepts sideload packages installed via Device Portal. For permanent consistent signing across updates, optionally store a private dev `.pfx` as GitHub repository secrets `XENON_CERT_BASE64` and `XENON_CERT_PASSWORD` (never commit the `.pfx`).
