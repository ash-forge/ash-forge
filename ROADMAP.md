# Ash Forge Roadmap

> **Build your own sovereign AI models & portable weights from the ground up — voice, image, LoRA, LLM, music, and video.**

Ash Forge is organized into **6 zero-NuGet `.NET 10` Model Creation Studios**, all managed from one unified [**Ash Forge Hub**](https://github.com/ash-forge/ash-forge) and exporting open, portable **`.safetensors`** & **GGUF v3** weights for local runtimes like the [**Haven AI Suite**](https://haven.barrersoftware.com).

---

## Shipped Creation Studios (Available Today)

| Studio | Version | Focus | Output Weights |
|---|---|---|---|
| **Ash Forge Hub** | `v1.2.0` | Unified Orchestrator, Forged Weights Vault & 1-Click Send-to-Haven Bridge, Builder Playbooks (`guides.json`), Hardware Doctor & SHA-256 Update Manager | Manages all 6 Forge studios |
| **Vocal Forge** | `v0.3.1` | From-Scratch Voice Models (mic capture, `.wav`/`.m4a`/`.mp3`/`.flac`, Musical Vocal Range Profiler, Dataset Clip & Transcript Review Studio, Deep Zero-NaN Model Verifier, Acoustic DiT + `HavenNeuralVocoder`) | `HavenVoiceBundle` `.safetensors` & GGUF v3 (`Q8_0` / `BF16`) |
| **Diffusion Forge** | `v0.5.0` | From-Scratch Clean-Room Image Models (`KL-VAE`, Text Transformer, `Rectified Flow DiT`, `.dflat` FP16 cache, CUDA / Vulkan / AVX2) | `HavenBundle` `.safetensors` & GGUF v3 |
| **LoRA Forge** | `v0.4.4` | Universal Image & Video LoRAs (`SD 1.5`, `SDXL`, `Pony`, `FLUX.1`, `Wan 2.1/2.2`, `LTX-2`, perceptual dedup + WD14/Vision captioning) | Kohya `.safetensors` (20–150 MB) |
| **Mind Forge** | `v2.1.0` | LLM & Universal Weights Foundry *(formerly ModelStudio IDE)* — 400 GB zero-copy `MemoryMappedFile` tensor inspector, SLERP merging, quantization & Jinja2 chat templates | Custom GGUF / SafeTensors LLM weights |
| **Musical Forge** | `v0.3.0` | From-Scratch Music, Stems & Human Biomechanics Studio (zero-`ffmpeg` WinMF MP3/M4A + FFT spectral hygiene, beat-locked song slicing, HPSS stem curation, Fast Griffin-Lim 48 kHz Stereo Mel Vocoder, Heun ODE seamless loop audition) | `HavenMusicBundle` `.safetensors` & GGUF v3 (`Q8_0` / `F16` / `F32`) |
| **Video Forge** | `v0.1.0` | From-Scratch Video, Motion & Temporal DiT Studio (zero-`ffmpeg` WinMF MP4/MOV + `ffmpeg`, auto scene-cut splitting, 2D optical-flow motion & static-clip guardrails, 25× 3D Causal VAE FP16 `.vflat` caches, SIMD Temporal Flow DiT + CUDA/TPU kernels) | `HavenVideoBundle` `.safetensors` & GGUF v3 (`Q8_0` / `F16` / `F32`) |
| **Data Forge** | `v0.1.0` | Universal Sovereign Dataset & Synthetic Data Foundry (JSONL/CSV/MD/Code ingest, SHA-256 + 64-bit SimHash near-dedup, Luhn/regex PII & API-key scrubbing, local `haven.cpp` synthetic Q&A/DPO generator, multi-modal folder auditor & 1-click Cross-Forge router) | Clean ChatML / ShareGPT / Alpaca / DPO `.jsonl` & POSIX `.tar` shards |

---

## Upcoming Creation Studios (On the Roadmap)

### 🎵 Musical Forge — *From-Scratch Music, Stems & Instrumental Model Studio*
- **Planned Repository**: `ash-forge/musical-forge` *(Status: Roadmap / Design)*
- **Mission**: Let musicians, game devs, and first-time builders train their own sovereign music, loop, and instrumental models strictly from their own stems and tracks — zero cloud copyright traps, zero Python dependency hell.
- **Planned 5-Step Workflow**:
  1. **Audio & Stem Foundry**: Multi-format stereo 48 kHz ingest (`.wav`/`.flac`/`.mp3`/`.m4a`), automatic BPM / musical key / beat-grid detection, silence & loudness normalization, and optional stem separation (`drums` / `bass` / `vocals` / `melody`).
  2. **Musical Metadata & Prompt Tagging**: Genre, mood, tempo, time-signature, and chord-progression tagging into verified TAR dataset shards.
  3. **Stereo Neural Audio Codec (VAE) & Music Flow DiT**: Native `.NET 10` SIMD preview trainer + 1-click emitted CUDA / Cloud TPU kernels for full-fidelity stereo music latent DiTs and seamless loop conditioning.
  4. **Interactive Audition & Seam-Loop Verification**: Built-in waveform + spectrogram preview, BPM-locked loop seam tester, and stem balance audition directly inside the Desktop WPF & Web UI.
  5. **Portable Weights Export**: Constant-RAM packaging into `HavenMusicBundle` (`.safetensors`) and quantized GGUF v3 (`Q8_0` / `BF16` / `F16`) weights ready for local inference in **Haven Studio** and bare-metal C++20 audio runtimes.
- **First-Time Builder Guardrails**: Loudness/clipping detector, key/BPM consistency checks, and a *"Safe First Loop Model"* starter preset so a beginner can train a focused genre or game-OST generator cleanly.

---

### 🎬 Video Forge — *From-Scratch Video, Motion & Temporal DiT Studio*
- **Planned Repository**: `ash-forge/video-forge` *(Status: Roadmap / Design)*
- **Mission**: Demystify video diffusion and motion modeling so indie creators and first-time builders can curate clean motion clips, train compact temporal models from scratch or progressive latent stages, and export portable weights for local video synthesis.
- **Planned 5-Step Workflow**:
  1. **Clip Cut & Motion Foundry**: Automatic scene-cut detection, FPS normalization (`16` / `24` fps), aspect-ratio bucketing, blur/static-frame filtering, and optical-flow motion scoring.
  2. **Temporal Captioning**: Per-clip motion & camera-movement captioning (`pan`, `dolly`, `lighting shift`, `subject action`) paired cleanly with each video shard.
  3. **3D Causal Latent Cache (`.vflat` FP16)**: Pre-encode video frames through a 3D Causal VAE into fast FP16 temporal latent caches on disk — eliminating video decoding overhead during DiT training.
  4. **Progressive Temporal Rectified Flow DiT**: Validate motion coherence fast at low resolution & short clip length (`256px · 17–33 frames`) on local CUDA / Vulkan / Cloud TPU before scaling up to `480p` / `720p`.
  5. **Portable Weights Export**: Export clean-room `HavenVideoBundle` (`.safetensors`) and GGUF v3 weights compatible with **Haven Studio** and clean-room C++20 video runtimes.
- **First-Time Builder Guardrails**: Automatic static-clip rejection, VRAM & latent-cache size estimator, and progressive resolution guardrails so newcomers never burn hours training on bad clips or out-of-memory settings.

---

## Upcoming Orchestrator & First-Time Builder Enhancements (`v1.2+`)

- **In-Studio Preflight Advisors**: Plain-English dataset & training preflight checks directly inside `Vocal Forge`, `Diffusion Forge`, and `LoRA Forge` (flagging clipping audio, duplicate images, missing captions, or risky learning rates *before* step 1).
- **1-Click Sample Starter Kits**: Optional tiny open-license sandbox datasets (voice / icon / LoRA) so first-time users can complete a 5-minute end-to-end training test before recording or gathering their own data.
- **Unified Haven Runtime Handoff**: 1-click *"Send Weights to Haven"* bridge to copy exported `.gguf` / `.safetensors` bundles directly into a local **Haven Server** or **Haven Studio** models directory.

---

*Want to follow progress or suggest features? Join the [Barrer Software Discord](https://discord.gg/DCYC2fFQQ6) or inspect live studio metadata in [`catalog.json`](catalog.json) and [`guides.json`](guides.json).*
