# Ash Forge Roadmap

> **Build, curate, train, evaluate, and certify your own sovereign AI models & portable weights from the ground up — voice, image, LoRA, LLM, music, video, 3D meshes, rigged VRM avatars, datasets, and blind Elo arenas.**

Ash Forge is organized into **10 zero-NuGet `.NET 10` Model Creation, Data & Evaluation Studios**, all managed from one unified [**Ash Forge Hub**](https://github.com/ash-forge/ash-forge) and exporting open, portable **`.safetensors`**, **GGUF v3**, **`.glb`**, and **`.vrm`** assets for local runtimes like the [**Haven AI Suite**](https://haven.barrersoftware.com) and **Sanctuary**.

---

## Shipped Foundry Studios (All 10 Available Today)

| Studio | Version | Focus | Output Artifacts |
|---|---|---|---|
| **Ash Forge Hub** | `v1.2.0` | Unified Orchestrator, Forged Weights Vault & 1-Click Send-to-Haven Bridge, Builder Playbooks (`guides.json`), Hardware Doctor & SHA-256 Update Manager | Manages all 10 Forge studios |
| **Data Forge** | `v0.1.0` | Universal Sovereign Dataset & Synthetic Data Foundry (JSONL/CSV/MD/Code ingest, SHA-256 + 64-bit SimHash near-dedup, Luhn/regex PII & API-key scrubbing, local `haven.cpp` synthetic Q&A/DPO generator, multi-modal folder auditor & 1-click Cross-Forge router) | Clean ChatML / ShareGPT / Alpaca / DPO `.jsonl` & POSIX `.tar` shards |
| **Vocal Forge** | `v0.3.1` | From-Scratch Voice Models (mic capture, `.wav`/`.m4a`/`.mp3`/`.flac`, Musical Vocal Range Profiler, Dataset Clip & Transcript Review Studio, Deep Zero-NaN Model Verifier, Acoustic DiT + `HavenNeuralVocoder`) | `HavenVoiceBundle` `.safetensors` & GGUF v3 (`Q8_0` / `BF16`) |
| **Diffusion Forge** | `v0.5.0` | From-Scratch Clean-Room Image Models (`KL-VAE`, Text Transformer, `Rectified Flow DiT`, `.dflat` FP16 cache, CUDA / Vulkan / AVX2) | `HavenBundle` `.safetensors` & GGUF v3 |
| **LoRA Forge** | `v0.4.4` | Universal Image & Video LoRAs (`SD 1.5`, `SDXL`, `Pony`, `FLUX.1`, `Wan 2.1/2.2`, `LTX-2`, perceptual dedup + WD14/Vision captioning) | Kohya `.safetensors` (20–150 MB) |
| **Mind Forge** | `v2.1.0` | LLM & Universal Weights Foundry *(formerly ModelStudio IDE)* — 400 GB zero-copy `MemoryMappedFile` tensor inspector, SLERP merging, quantization & Jinja2 chat templates | Custom GGUF / SafeTensors LLM weights |
| **Musical Forge** | `v0.3.0` | From-Scratch Music, Stems & Human Biomechanics Studio (zero-`ffmpeg` WinMF MP3/M4A + FFT spectral hygiene, beat-locked song slicing, HPSS stem curation, Fast Griffin-Lim 48 kHz Stereo Mel Vocoder, Heun ODE seamless loop audition) | `HavenMusicBundle` `.safetensors` & GGUF v3 (`Q8_0` / `F16` / `F32`) |
| **Video Forge** | `v0.1.0` | From-Scratch Video, Motion & Temporal DiT Studio (zero-`ffmpeg` WinMF MP4/MOV + `ffmpeg`, auto scene-cut splitting, 2D optical-flow motion & static-clip guardrails, 25× 3D Causal VAE FP16 `.vflat` caches, SIMD Temporal Flow DiT + CUDA/TPU kernels) | `HavenVideoBundle` `.safetensors` & GGUF v3 (`Q8_0` / `F16` / `F32`) |
| **Mesh Forge** | `v0.1.0` | From-Scratch 3D Mesh, SDF Tri-Plane & PBR Foundry (native `.obj`/`.stl`/`.ply`/`.glb` codecs, watertight/manifold/winding auto-repair, orthonormal DCT-4 FP16 Tri-Plane `.mflat` caches, Dual Surface Nets iso-surface extraction, SIMD 3D Flow DiT & offline 3D orbit viewport) | `HavenMeshBundle` `.safetensors`, GGUF v3 (`Q8_0`) & `.glb`/`.obj`/`.stl` |
| **Avatar Forge** | `v0.1.0` | VRM 1.0 Rig, 15-Viseme Lip-Sync & Neural Motion Studio (24-bone skinned `.vrm` + `VRMC_springBone` generator/auditor, WAV/text 30 fps 15-viseme lip-sync, BVH + `.aflat` FP16 motion caches, SIMD Temporal Motion DiT & live 3D rig/viseme viewport) | `HavenAvatarBundle` `.safetensors`, GGUF v3 (`Q8_0`), `.vrm` & `.bvh` |
| **Arena Forge** | `v0.1.0` | Blind A/B Elo Arena, Deterministic Benchmark Suite & Haven Certification Studio (cryptographic 50/50 blind Text/Audio/Video/Image A/B battles, Bradley-Terry + Elo with ±95% CI, 8-case deterministic LLM evals, Zero-NaN GGUF/SafeTensors/WAV certifier & Haven Certified model cards) | Verifiable `matches.jsonl`, `leaderboard.json` & **Haven Certified** `.md`/`.json` model cards |

---

## Upcoming Orchestrator & First-Time Builder Enhancements (`v1.3+`)

- **Full 10-Studio Hub Pipeline**: Seamless 1-click Data Forge → Creation Studios (`Vocal`/`Diffusion`/`LoRA`/`Mind`/`Musical`/`Video`/`Mesh`/`Avatar`) → **Arena Forge** Certification → Haven & Sanctuary deployment loop.
- **In-Studio Preflight Advisors**: Plain-English dataset & training preflight checks directly inside every studio (flagging clipping audio, duplicate images, missing captions, or risky learning rates *before* step 1).
- **1-Click Sample Starter Kits**: Optional tiny open-license sandbox datasets so first-time users can complete a 5-minute end-to-end training & certification test before recording or gathering their own data.
- **Unified Haven Runtime Handoff**: 1-click *"Send Weights to Haven"* bridge to copy **Haven Certified** `.gguf` / `.safetensors` bundles directly into a local **Haven Server** or **Haven Studio** models directory.

---

*Want to follow progress or suggest features? Join the [Barrer Software Discord](https://discord.gg/DCYC2fFQQ6) or inspect live studio metadata in [`catalog.json`](catalog.json) and [`guides.json`](guides.json).*
