# Ash Forge — Sovereign AI Creation Studio Orchestrator

**One install to download, install, update, and run every Ash Forge Model Creation Studio — as Desktop, Web, or Both.**

Ash Forge (`ash-forge.com`) is the unified application orchestrator, installer, launcher, and SHA-256 verified update manager for the Barrer Software model-creation foundries:

| Studio | Role | Launch Modes | Repository |
|---|---|---|---|
| **Vocal Forge** | From-Scratch Voice Model Creation Studio (`HavenVoiceBundle` `.safetensors` + GGUF v3 `Q8_0`) | Desktop · Web · Both | `ssfdre38/vocal-forge` |
| **Diffusion Forge** | From-Scratch Image Diffusion Creation Studio (`HavenBundle` + GGUF v3) | Desktop · Web · Both | `ssfdre38/diffusion-forge` |
| **LoRA Forge** | Universal Image & Video LoRA Training Studio (SDXL / FLUX / Wan / LTX-2) | Desktop · Web · Both | `ssfdre38/lora-forge` |
| **ModelStudio IDE** | 400 GB Zero-Copy Visual LLM Studio & Creator | Desktop | `ash-forge/model-studio-ide` |

*(Runtime inference belongs in the separate **Haven AI Suite** ecosystem: `haven-server-cs`, `haven-cpp`, `haven-diffusion`.)*

## Architecture Highlights
- **Zero-NuGet `.NET 10`**: Compiles cleanly into single-file self-contained `AshForge.exe` (WPF Desktop Hub) and `ash-forge.exe` (CLI + Headless Web Hub).
- **Flexible Execution Modes**: Run any installed Forge studio as **Desktop (WPF)**, **Web Studio** (managed background process with live health probe & port routing), or **Both** simultaneously.
- **Hardened Update Manager**: Fetches GitHub Releases + `SHA256SUMS.txt`, enforces SHA-256 verification before extraction, blocks Zip-Slip / Tar-Slip traversal, and swaps atomically with automatic `.old` rollback.
- **Link Local Builds**: Point Ash Forge at any local dev or unreleased studio folder (`dist/win-x64`) — unlinking never touches your source files.

## Quick Start

```powershell
# Build & test
dotnet build AshForge.slnx -c Release
dotnet run --project AshForge.Tests\AshForge.Tests.csproj -c Release

# Publish clean single-file bundles
.\publish.ps1

# Launch Desktop WPF Orchestrator (also starts embedded Web Hub on http://127.0.0.1:18900/)
.\dist\win-x64\AshForge.exe
```

### Headless CLI

```bash
ash-forge check-updates
ash-forge install vocal-forge
ash-forge launch vocal-forge --mode both --port 18940
ash-forge update-all
ash-forge serve --host 127.0.0.1 --port 18900
```

## Licensing
Dual-licensed under **AGPL-3.0-only** or a **Barrer Software Commercial / OEM License** (`COMMERCIAL_LICENSE.md`).
