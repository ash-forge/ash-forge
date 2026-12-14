# Ash Forge — Sovereign AI Creation Studio Orchestrator

**Built for first-time model builders. One install to learn how models & weights work, check your PC readiness, and download, update, and run every Ash Forge Model Creation Studio — as Desktop, Web, or Both.**

Ash Forge ([ash-forge.com](https://ash-forge.com)) is the unified application orchestrator, beginner model-building playbook, installer, launcher, and SHA-256 verified update manager for the Barrer Software model-creation foundries.

## First-Time Builder Playbook (`guides.json`) & Hardware Readiness Doctor

Ash Forge makes building your first custom AI model and portable weights (`.safetensors` & `.gguf`) straightforward — even if you have never trained a model before:

- **Start Here Interactive Guide (Desktop + Web Hub)**: Pick what you want to build (*Voice Model*, *Style/Character LoRA*, *From-Scratch Image Model*, or *Custom LLM*), see the exact data recipe and Safe Starter preset, check off 5 persistent steps from zero to weights, and avoid common beginner training traps.
- **Local PC Readiness Doctor (`ash-forge doctor`)**: Automatically probes CPU SIMD (AVX2/AVX-512/NEON), RAM, GPU/VRAM, and workspace disk space in ~100ms to tell you in plain English what runs locally vs. when to emit a 1-click Cloud GPU/TPU bundle.
- **Plain-English Models & Weights 101 Glossary**: Demystifies *Weights*, *Datasets*, *Steps/Epochs*, *Loss*, *Checkpoints*, *Quantization*, and *`.safetensors` vs `.gguf`*.
- **Forged Weights Vault & 1-Click Send to Haven (`ash-forge weights` / `ash-forge deploy`)**: Zero-copy parses `.gguf` (v2/v3) & `.safetensors` headers, auto-detects modality (`voice` / `diffusion` / `lora` / `llm` / `music` / `video`), probes local Haven Server (`:18799`), and deploys weights with SHA-256 verification and `.ashforge.json` provenance sidecars straight into `%USERPROFILE%\HavenSuite\models`.
- **Open, GitHub-Auditable `guides.json`**: Syncs exclusively from [`github.com/ash-forge/ash-forge/blob/main/guides.json`](https://github.com/ash-forge/ash-forge/blob/main/guides.json) with full offline embedded fallback.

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
| **Mind Forge** | LLM & Universal Weights Foundry (400 GB Zero-Copy, formerly ModelStudio IDE) | Desktop | `ash-forge/mind-forge` |
| **Musical Forge** *(Roadmap)* | From-Scratch Music, Stems & Instrumental Model Studio (`HavenMusicBundle` + GGUF v3) | Desktop · Web · Both | `ash-forge/musical-forge` *(Planned)* |
| **Video Forge** *(Roadmap)* | From-Scratch Video, Motion & Temporal DiT Studio (`HavenVideoBundle` + GGUF v3) | Desktop · Web · Both | `ash-forge/video-forge` *(Planned)* |

See [**ROADMAP.md**](ROADMAP.md) for the full Musical Forge, Video Forge, and v1.2+ studio milestones. *(Runtime inference belongs in the separate **Haven AI Suite** ecosystem: `haven-server-cs`, `haven-cpp`, `haven-diffusion`.)*

## Install

- **Windows Desktop Installer (Recommended)**: Download `AshForge-Setup-v1.2.0-win-x64.exe` from [GitHub Releases](https://github.com/ash-forge/ash-forge/releases/latest) (zero `.NET` or Python required).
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
ash-forge doctor                                 # Check PC readiness across all 4 model-building tracks
ash-forge guide [vocal-forge|lora-forge|...]     # Step-by-step first-time model builder playbook
ash-forge weights [--dir <folder>]               # Zero-copy inspect forged .gguf / .safetensors weights
ash-forge deploy my_voice_q8_0.gguf              # SHA-256 verified deploy straight into HavenSuite\models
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
