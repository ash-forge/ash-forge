# Ash Forge — Sovereign AI Creation Studio Orchestrator

**One install to download, install, update, and run every Ash Forge Model Creation Studio — as Desktop, Web, or Both.**

Ash Forge ([ash-forge.com](https://ash-forge.com)) is the unified application orchestrator, installer, launcher, and SHA-256 verified update manager for the Barrer Software model-creation foundries.

## Live GitHub-Auditable `catalog.json` Manifest Architecture

Ash Forge dynamically syncs its studio catalog, version hints, announcements, and self-update status **exclusively from GitHub** so every change is publicly inspectable, diffable, and backed by Git cryptographic hashes (zero mutable web-server files):

1. **Primary (GitHub Raw)**: `https://raw.githubusercontent.com/ash-forge/ash-forge/main/catalog.json` (inspectable at [`github.com/ash-forge/ash-forge/blob/main/catalog.json`](https://github.com/ash-forge/ash-forge/blob/main/catalog.json))
2. **GitHub Contents API Fallback**: `https://api.github.com/repos/ash-forge/ash-forge/contents/catalog.json?ref=main` (with Git blob SHA)
3. **Offline Fallback**: Local disk cache (`%LOCALAPPDATA%\AshForge\cache\catalog.json`) → built-in defaults

Adding a brand-new Forge studio (such as `Musical Forge` or `Video Forge`) or publishing an update only requires editing [`catalog.json`](catalog.json) — every installed Ash Forge hub picks it up automatically with strict ID, repo, and filename sanitization. Override locally anytime via `--catalog <path-or-url>` or `ASH_FORGE_CATALOG_URL`.

## Included Studios

| Studio | Role | Launch Modes | Repository |
|---|---|---|---|
| **Vocal Forge** | From-Scratch Voice Model Creation Studio (`HavenVoiceBundle` `.safetensors` + GGUF v3 `Q8_0`) | Desktop · Web · Both | `ash-forge/vocal-forge` |
| **Diffusion Forge** | From-Scratch Image Diffusion Creation Studio (`HavenBundle` + GGUF v3) | Desktop · Web · Both | `ash-forge/diffusion-forge` |
| **LoRA Forge** | Universal Image & Video LoRA Training Studio (SDXL / FLUX / Wan / LTX-2) | Desktop · Web · Both | `ash-forge/lora-forge` |
| **ModelStudio IDE** | 400 GB Zero-Copy Visual LLM Studio & Creator | Desktop | `ash-forge/model-studio-ide` |

*(Runtime inference belongs in the separate **Haven AI Suite** ecosystem: `haven-server-cs`, `haven-cpp`, `haven-diffusion`.)*

## Install

- **Windows Desktop Installer (Recommended)**: Download `AshForge-Setup-v1.0.0-win-x64.exe` from [GitHub Releases](https://github.com/ash-forge/ash-forge/releases/latest) (zero `.NET` or Python required).
- **Windows 1-Line PowerShell Installer (SHA-256 Verified)**:
  ```powershell
  irm https://raw.githubusercontent.com/ash-forge/ash-forge/main/scripts/install.ps1 | iex
  ```
- **Linux x64 1-Line Installer (SHA-256 Verified)**:
  ```bash
  curl -fsSL https://raw.githubusercontent.com/ash-forge/ash-forge/main/scripts/install.sh | bash
  ```

## CLI & Headless Web Hub

```bash
ash-forge manifest --refresh                     # Inspect live remote catalog.json
ash-forge check-updates                          # Refresh catalog.json & all GitHub Releases
ash-forge install vocal-forge                    # Download, SHA-256 verify, and install
ash-forge install diffusion-forge                # Download, SHA-256 verify, and install
ash-forge launch vocal-forge --mode both         # Run Desktop WPF + Web Studio together
ash-forge update-all                             # Atomically update all installed studios
ash-forge serve --host 127.0.0.1 --port 18900    # Launch headless Web Hub
```

## Build & Publish From Source

```powershell
dotnet build AshForge.slnx -c Release
dotnet run --project AshForge.Tests\AshForge.Tests.csproj -c Release
.\publish.ps1                                    # Single-file win-x64 + linux-x64 + Setup.exe + SHA256SUMS.txt
```

## Licensing
Dual-licensed under **AGPL-3.0-only** or a **Barrer Software Commercial / OEM License** (`COMMERCIAL_LICENSE.md`).
