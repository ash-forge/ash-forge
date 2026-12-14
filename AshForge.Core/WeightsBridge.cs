// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AshForge.Core;

/// <summary>
/// Zero-copy Forged Weights Inspector &amp; SHA-256 Verified "Send to Haven" Deployment Bridge.
/// Parses GGUF v2/v3 binary headers and SafeTensors JSON headers in milliseconds without loading weights into RAM,
/// classifies modality (voice / diffusion / lora / llm / music / video), detects local Haven AI Suite runtimes,
/// and deploys forged weights atomically into %USERPROFILE%\HavenSuite\models\{subfolder}.
/// </summary>
public static class WeightsBridge
{
    public const string DefaultHavenServerUrl = "http://127.0.0.1:18799";

    private static readonly string[] WeightExtensions = [".gguf", ".safetensors"];
    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules", ".cache", "__pycache__", "raw_audio", "dataset_24k", "downloads"
    };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static string GetDefaultHavenModelsDir()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, "HavenSuite", "models");
    }

    public static string NormalizeModality(string? raw)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        return s switch
        {
            "voice" or "voices" or "vocal" or "vocal-forge" or "tts" => "voice",
            "lora" or "loras" or "lora-forge" or "adapter" => "lora",
            "diffusion" or "image" or "diffusion-forge" or "dit" => "diffusion",
            "music" or "musical" or "musical-forge" or "audio" => "music",
            "video" or "video-forge" or "motion" => "video",
            "llm" or "text" or "mind-forge" or "model-studio-ide" => "llm",
            _ => "llm"
        };
    }

    public static string GetHavenSubfolderForModality(string modality) => NormalizeModality(modality) switch
    {
        "voice" => "voices",
        "lora" => "loras",
        "diffusion" => "diffusion",
        "music" => "music",
        "video" => "video",
        _ => "llm"
    };

    public static string ResolveHavenTargetPath(string havenModelsRoot, string modality, string fileName)
    {
        string safeName = SanitizeWeightFileName(fileName);
        string sub = GetHavenSubfolderForModality(modality);
        return Path.Combine(Path.GetFullPath(havenModelsRoot), sub, safeName);
    }

    public static async Task<HavenConnectionStatus> ProbeHavenAsync(
        string? configuredModelsDir,
        string? configuredServerUrl,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        string modelsDir = string.IsNullOrWhiteSpace(configuredModelsDir)
            ? GetDefaultHavenModelsDir()
            : Path.GetFullPath(configuredModelsDir.Trim());
        string serverUrl = string.IsNullOrWhiteSpace(configuredServerUrl)
            ? DefaultHavenServerUrl
            : configuredServerUrl.Trim().TrimEnd('/');

        bool dirExists = Directory.Exists(modelsDir);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["voice"] = CountWeightsInDir(Path.Combine(modelsDir, "voices")),
            ["diffusion"] = CountWeightsInDir(Path.Combine(modelsDir, "diffusion")),
            ["lora"] = CountWeightsInDir(Path.Combine(modelsDir, "loras")),
            ["llm"] = CountWeightsInDir(Path.Combine(modelsDir, "llm")),
            ["music"] = CountWeightsInDir(Path.Combine(modelsDir, "music")),
            ["video"] = CountWeightsInDir(Path.Combine(modelsDir, "video"))
        };

        bool online = false;
        using var localClient = http == null ? new HttpClient { Timeout = TimeSpan.FromMilliseconds(1200) } : null;
        var client = http ?? localClient!;
        foreach (string probePath in new[] { "/api/health", "/health" })
        {
            try
            {
                using var resp = await client.GetAsync(serverUrl + probePath, ct);
                if (resp.IsSuccessStatusCode)
                {
                    online = true;
                    break;
                }
            }
            catch { }
        }

        int totalDeployed = counts.Values.Sum();
        string summary = online
            ? $"Haven Server is ONLINE at {serverUrl} · {totalDeployed} model weight(s) ready in {modelsDir}"
            : dirExists
                ? $"Haven local models vault ready at {modelsDir} ({totalDeployed} weight(s)) · Start Haven Server to run them live"
                : $"Ready to deploy to {modelsDir} (will be created automatically on first Send to Haven)";

        return new HavenConnectionStatus(
            ServerOnline: online,
            ServerUrl: serverUrl,
            ModelsRootDir: modelsDir,
            ModelsDirExists: dirExists,
            StatusSummary: summary,
            DeployedCountsByModality: counts);
    }

    public static IReadOnlyList<ForgedWeightArtifact> ScanForgedWeights(
        string workspacesDir,
        string havenModelsDir,
        IEnumerable<string>? extraScanDirs = null,
        int maxDepth = 5,
        int maxDirsVisited = 400)
    {
        var results = new List<ForgedWeightArtifact>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var roots = new List<(string Dir, string StudioHint)>();
        if (!string.IsNullOrWhiteSpace(workspacesDir) && Directory.Exists(workspacesDir))
        {
            foreach (string sub in Directory.GetDirectories(workspacesDir))
                roots.Add((sub, Path.GetFileName(sub)));
            // Also scan files placed directly in workspacesDir root
            roots.Add((workspacesDir, "workspace"));
        }

        if (extraScanDirs != null)
        {
            foreach (string d in extraScanDirs)
            {
                if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                    roots.Add((Path.GetFullPath(d), "custom"));
            }
        }

        int visited = 0;
        foreach (var (rootDir, studioHint) in roots)
        {
            WalkForWeights(rootDir, studioHint, havenModelsDir, 0, maxDepth, ref visited, maxDirsVisited, seenPaths, results);
            if (visited >= maxDirsVisited) break;
        }

        return results.OrderByDescending(r => r.LastModifiedUtc).ToList();
    }

    public static ForgedWeightArtifact InspectFile(string filePath, string? havenModelsDir = null, string? studioHint = null)
    {
        string fullPath = Path.GetFullPath(filePath);
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            throw new FileNotFoundException("Weight file not found.", fullPath);

        string ext = fi.Extension.ToLowerInvariant();
        string inferredStudio = InferStudioFromPath(fullPath, studioHint);
        string fingerprint = ComputeFastHeaderFingerprint(fullPath);

        string format;
        int tensorCount = 0;
        string archHint = "";
        string headerSummary;
        bool headerValid;
        string modality;

        if (ext == ".gguf")
        {
            var g = InspectGgufHeader(fullPath);
            format = g.Valid ? $"GGUF v{g.Version}" : "GGUF (unrecognized header)";
            tensorCount = g.TensorCount;
            archHint = g.Architecture;
            headerValid = g.Valid;
            modality = ClassifyModality(g.Architecture, g.Name, fullPath, inferredStudio);
            headerSummary = g.Valid
                ? $"GGUF v{g.Version} · {g.TensorCount} tensors · {g.KvCount} metadata KV" + (!string.IsNullOrEmpty(g.Architecture) ? $" · arch={g.Architecture}" : "")
                : "Invalid or truncated GGUF magic header";
        }
        else if (ext == ".safetensors")
        {
            var st = InspectSafeTensorsHeader(fullPath);
            format = !string.IsNullOrEmpty(st.BundleKind) ? $"SafeTensors ({st.BundleKind})" : "SafeTensors";
            tensorCount = st.TensorCount;
            archHint = st.Architecture;
            headerValid = st.Valid;
            modality = ClassifyModality(st.BundleKind + " " + st.Architecture, st.MetaHint, fullPath, inferredStudio);
            headerSummary = st.Valid
                ? $"SafeTensors · {st.TensorCount} tensors" + (!string.IsNullOrEmpty(st.BundleKind) ? $" · {st.BundleKind}" : "") + (!string.IsNullOrEmpty(st.Architecture) ? $" · {st.Architecture}" : "")
                : "Invalid or truncated SafeTensors JSON header";
        }
        else
        {
            format = ext.TrimStart('.').ToUpperInvariant();
            headerValid = false;
            modality = ClassifyModality("", "", fullPath, inferredStudio);
            headerSummary = "Unsupported weight file format (expected .gguf or .safetensors)";
        }

        string? targetPath = null;
        bool deployed = false;
        if (!string.IsNullOrWhiteSpace(havenModelsDir))
        {
            targetPath = ResolveHavenTargetPath(havenModelsDir, modality, fi.Name);
            deployed = File.Exists(targetPath) && new FileInfo(targetPath).Length == fi.Length;
        }

        return new ForgedWeightArtifact(
            FilePath: fullPath,
            FileName: fi.Name,
            Format: format,
            Modality: modality,
            SourceStudio: inferredStudio,
            SizeBytes: fi.Length,
            TensorCount: tensorCount,
            ArchitectureHint: archHint,
            HeaderSummary: headerSummary,
            FastFingerprint: fingerprint,
            HeaderValid: headerValid,
            DeployedInHaven: deployed,
            HavenTargetPath: targetPath,
            LastModifiedUtc: fi.LastWriteTimeUtc);
    }

    public static WeightDeployResult DeployToHaven(
        string sourceWeightPath,
        string havenModelsRoot,
        string? modalityOverride = null,
        bool overwrite = true)
    {
        if (string.IsNullOrWhiteSpace(sourceWeightPath) || !File.Exists(sourceWeightPath))
            return new WeightDeployResult(false, sourceWeightPath ?? "", "", "", "", 0, "Source weight file not found.");

        string fullSource = Path.GetFullPath(sourceWeightPath);
        string ext = Path.GetExtension(fullSource).ToLowerInvariant();
        if (!WeightExtensions.Contains(ext))
            return new WeightDeployResult(false, fullSource, "", "", "", 0, $"Only .gguf and .safetensors weights can be deployed to Haven (got '{ext}').");

        var inspected = InspectFile(fullSource, havenModelsRoot);
        if (!inspected.HeaderValid)
            return new WeightDeployResult(false, fullSource, "", inspected.Modality, "", inspected.SizeBytes,
                $"Refused to deploy corrupted or invalid weight file: {inspected.HeaderSummary}");

        string modality = !string.IsNullOrWhiteSpace(modalityOverride)
            ? NormalizeModality(modalityOverride)
            : inspected.Modality;

        string targetPath = ResolveHavenTargetPath(havenModelsRoot, modality, inspected.FileName);
        string targetDir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(targetDir);

        if (fullSource.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
        {
            string existingSha = ForgeInstaller.ComputeFileSha256(fullSource);
            return new WeightDeployResult(true, fullSource, targetPath, modality, existingSha, inspected.SizeBytes,
                $"{inspected.FileName} is already located inside Haven ({targetPath}).");
        }

        if (File.Exists(targetPath) && !overwrite)
            return new WeightDeployResult(false, fullSource, targetPath, modality, "", inspected.SizeBytes,
                $"Target weight already exists at {targetPath}.");

        string tmpPath = $"{targetPath}.ashforge_tmp.{Guid.NewGuid():N}";
        try
        {
            string sourceSha = CopyWithSha256(fullSource, tmpPath);
            string destSha = ForgeInstaller.ComputeFileSha256(tmpPath);
            if (!sourceSha.Equals(destSha, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(tmpPath); } catch { }
                return new WeightDeployResult(false, fullSource, targetPath, modality, destSha, inspected.SizeBytes,
                    "Post-copy SHA-256 verification FAILED! Aborted deployment.");
            }

            File.Move(tmpPath, targetPath, overwrite: true);

            // Write lightweight Ash Forge provenance receipt alongside deployed weights
            var provenance = new
            {
                deployedBy = $"AshForge v{ForgeCatalog.OrchestratorVersion}",
                deployedAtUtc = DateTimeOffset.UtcNow,
                sourceStudio = inspected.SourceStudio,
                modality,
                format = inspected.Format,
                tensorCount = inspected.TensorCount,
                architecture = inspected.ArchitectureHint,
                sizeBytes = inspected.SizeBytes,
                sha256 = destSha
            };
            File.WriteAllText(targetPath + ".ashforge.json", JsonSerializer.Serialize(provenance, PrettyJson), Encoding.UTF8);

            return new WeightDeployResult(true, fullSource, targetPath, modality, destSha, inspected.SizeBytes,
                $"Deployed {inspected.FileName} ({modality}) -> {targetPath} (SHA-256 verified: {destSha[..12]}...)");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return new WeightDeployResult(false, fullSource, targetPath, modality, "", inspected.SizeBytes, $"Deploy failed: {ex.Message}");
        }
    }

    private static string CopyWithSha256(string src, string dst)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var inFs = File.OpenRead(src);
        using var outFs = File.Create(dst);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = inFs.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            outFs.Write(buffer, 0, read);
        }
        outFs.Flush(flushToDisk: true);
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private static (bool Valid, uint Version, int TensorCount, int KvCount, string Architecture, string Name) InspectGgufHeader(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            if (fs.Length < 24) return (false, 0, 0, 0, "", "");
            Span<byte> hdr = stackalloc byte[24];
            if (fs.Read(hdr) < 24) return (false, 0, 0, 0, "", "");

            // Magic "GGUF" = 0x47, 0x47, 0x55, 0x46
            if (hdr[0] != (byte)'G' || hdr[1] != (byte)'G' || hdr[2] != (byte)'U' || hdr[3] != (byte)'F')
                return (false, 0, 0, 0, "", "");

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(hdr[4..8]);
            if (version < 1 || version > 10) return (false, version, 0, 0, "", "");

            ulong tensorCount = BinaryPrimitives.ReadUInt64LittleEndian(hdr[8..16]);
            ulong kvCount = BinaryPrimitives.ReadUInt64LittleEndian(hdr[16..24]);

            // Parse up to 64 KB of metadata KV strings to grab general.architecture / general.name safely
            int toRead = (int)Math.Min(fs.Length - 24, 65536);
            string arch = "";
            string name = "";
            if (toRead > 0 && kvCount > 0)
            {
                byte[] buf = new byte[toRead];
                int got = fs.Read(buf, 0, toRead);
                int pos = 0;
                ulong limit = Math.Min(kvCount, 48UL);
                for (ulong i = 0; i < limit && pos + 12 <= got; i++)
                {
                    if (!TryReadGgufString(buf, got, ref pos, out string key)) break;
                    if (pos + 4 > got) break;
                    uint valType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
                    pos += 4;
                    if (valType == 8) // GGUF_TYPE_STRING
                    {
                        if (!TryReadGgufString(buf, got, ref pos, out string val)) break;
                        if (key.Equals("general.architecture", StringComparison.OrdinalIgnoreCase)) arch = val;
                        else if (key.Equals("general.name", StringComparison.OrdinalIgnoreCase)) name = val;
                    }
                    else if (!SkipGgufValue(buf, got, valType, ref pos))
                    {
                        break;
                    }
                }
            }

            return (true, version, (int)Math.Min(tensorCount, int.MaxValue), (int)Math.Min(kvCount, int.MaxValue), arch, name);
        }
        catch
        {
            return (false, 0, 0, 0, "", "");
        }
    }

    private static bool TryReadGgufString(byte[] buf, int len, ref int pos, out string value)
    {
        value = "";
        if (pos + 8 > len) return false;
        ulong slen = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pos, 8));
        pos += 8;
        if (slen > 16384 || pos + (int)slen > len) return false;
        value = Encoding.UTF8.GetString(buf, pos, (int)slen);
        pos += (int)slen;
        return true;
    }

    private static bool SkipGgufValue(byte[] buf, int len, uint valType, ref int pos)
    {
        int size = valType switch
        {
            0 or 1 or 7 => 1,      // uint8, int8, bool
            2 or 3 => 2,           // uint16, int16
            4 or 5 or 6 => 4,      // uint32, int32, float32
            10 or 11 or 12 => 8,   // uint64, int64, float64
            _ => -1
        };
        if (size > 0)
        {
            if (pos + size > len) return false;
            pos += size;
            return true;
        }
        if (valType == 9) // GGUF_TYPE_ARRAY
        {
            if (pos + 12 > len) return false;
            uint elemType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
            ulong count = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pos + 4, 8));
            pos += 12;
            if (count > 2048) return false;
            for (ulong i = 0; i < count; i++)
            {
                if (elemType == 8) { if (!TryReadGgufString(buf, len, ref pos, out _)) return false; }
                else if (!SkipGgufValue(buf, len, elemType, ref pos)) return false;
            }
            return true;
        }
        return false;
    }

    private static (bool Valid, int TensorCount, string BundleKind, string Architecture, string MetaHint) InspectSafeTensorsHeader(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            if (fs.Length < 10) return (false, 0, "", "", "");
            Span<byte> lenBuf = stackalloc byte[8];
            if (fs.Read(lenBuf) < 8) return (false, 0, "", "", "");
            ulong headerLen = BinaryPrimitives.ReadUInt64LittleEndian(lenBuf);
            if (headerLen < 2 || headerLen > 8 * 1024 * 1024 || (long)(headerLen + 8) > fs.Length)
                return (false, 0, "", "", "");

            byte[] jsonBytes = new byte[(int)headerLen];
            int totalRead = 0;
            while (totalRead < jsonBytes.Length)
            {
                int n = fs.Read(jsonBytes, totalRead, jsonBytes.Length - totalRead);
                if (n <= 0) return (false, 0, "", "", "");
                totalRead += n;
            }

            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (false, 0, "", "", "");

            int tensorCount = 0;
            bool hasLoraTensor = false;
            string bundleKind = "";
            string arch = "";
            var metaParts = new List<string>();

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == "__metadata__" && prop.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var mp in prop.Value.EnumerateObject())
                    {
                        string mv = mp.Value.ValueKind == JsonValueKind.String ? (mp.Value.GetString() ?? "") : mp.Value.ToString();
                        metaParts.Add($"{mp.Name}={mv}");
                        if (mp.Name.Equals("format", StringComparison.OrdinalIgnoreCase) || mp.Name.Equals("bundle_format", StringComparison.OrdinalIgnoreCase))
                            bundleKind = mv;
                        else if (mp.Name.Equals("arch", StringComparison.OrdinalIgnoreCase) || mp.Name.Equals("architecture", StringComparison.OrdinalIgnoreCase) || mp.Name.Equals("modelspec.architecture", StringComparison.OrdinalIgnoreCase))
                            arch = mv;
                        else if (mp.Name.StartsWith("ss_network_module", StringComparison.OrdinalIgnoreCase))
                            bundleKind = string.IsNullOrEmpty(bundleKind) ? "LoRA" : bundleKind;
                    }
                }
                else
                {
                    tensorCount++;
                    if (!hasLoraTensor && (prop.Name.Contains("lora_down", StringComparison.OrdinalIgnoreCase) ||
                                           prop.Name.Contains("lora_up", StringComparison.OrdinalIgnoreCase) ||
                                           prop.Name.Contains("lora_A", StringComparison.Ordinal)))
                        hasLoraTensor = true;
                }
            }

            if (hasLoraTensor && string.IsNullOrEmpty(bundleKind))
                bundleKind = "LoRA";

            return (true, tensorCount, bundleKind, arch, string.Join(" ", metaParts));
        }
        catch
        {
            return (false, 0, "", "", "");
        }
    }

    private static string ClassifyModality(string arch, string meta, string fullPath, string studioHint)
    {
        string combined = $"{arch} {meta} {Path.GetFileName(fullPath)}".ToLowerInvariant();
        if (combined.Contains("havenvoice") || combined.Contains("vocal") || combined.Contains("voice") || combined.Contains("vocoder") || combined.Contains("tts"))
            return "voice";
        if (combined.Contains("lora") || combined.Contains("ss_network_module") || combined.Contains("kohya"))
            return "lora";
        if (combined.Contains("havenmusic") || combined.Contains("musical"))
            return "music";
        if (combined.Contains("havenvideo") || combined.Contains("video_dit") || combined.Contains("vflat"))
            return "video";
        if (combined.Contains("havenbundle") || combined.Contains("diffusion") || combined.Contains("flux") || combined.Contains("sdxl") || combined.Contains("kl-vae") || combined.Contains("rectified"))
            return "diffusion";

        return studioHint.ToLowerInvariant() switch
        {
            "vocal-forge" => "voice",
            "lora-forge" => "lora",
            "diffusion-forge" => "diffusion",
            "musical-forge" => "music",
            "video-forge" => "video",
            "mind-forge" or "model-studio-ide" => "llm",
            _ => "llm"
        };
    }

    private static string InferStudioFromPath(string fullPath, string? hint)
    {
        if (!string.IsNullOrWhiteSpace(hint) && hint != "workspace" && hint != "custom")
            return hint;
        string lower = fullPath.ToLowerInvariant();
        if (lower.Contains("vocal-forge")) return "vocal-forge";
        if (lower.Contains("diffusion-forge")) return "diffusion-forge";
        if (lower.Contains("lora-forge")) return "lora-forge";
        if (lower.Contains("mind-forge") || lower.Contains("model-studio-ide")) return "mind-forge";
        if (lower.Contains("musical-forge")) return "musical-forge";
        if (lower.Contains("video-forge")) return "video-forge";
        return hint ?? "local";
    }

    private static void WalkForWeights(
        string dir,
        string studioHint,
        string havenModelsDir,
        int depth,
        int maxDepth,
        ref int visited,
        int maxDirsVisited,
        HashSet<string> seenPaths,
        List<ForgedWeightArtifact> results)
    {
        if (depth > maxDepth || visited >= maxDirsVisited) return;
        visited++;

        try
        {
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (!WeightExtensions.Contains(ext)) continue;
                string full = Path.GetFullPath(file);
                if (!seenPaths.Add(full)) continue;
                try { results.Add(InspectFile(full, havenModelsDir, studioHint)); } catch { }
            }

            if (depth == maxDepth) return;
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                string name = Path.GetFileName(sub);
                if (SkippedDirs.Contains(name)) continue;
                WalkForWeights(sub, studioHint, havenModelsDir, depth + 1, maxDepth, ref visited, maxDirsVisited, seenPaths, results);
                if (visited >= maxDirsVisited) break;
            }
        }
        catch { }
    }

    private static int CountWeightsInDir(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        try
        {
            return Directory.EnumerateFiles(dir).Count(f => WeightExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
        }
        catch { return 0; }
    }

    private static string ComputeFastHeaderFingerprint(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            byte[] buf = new byte[(int)Math.Min(fs.Length, 65536)];
            int read = fs.Read(buf, 0, buf.Length);
            byte[] lenBytes = BitConverter.GetBytes(fs.Length);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(buf, 0, read);
            sha.AppendData(lenBytes);
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant()[..12];
        }
        catch { return ""; }
    }

    public static string SanitizeWeightFileName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            throw new ArgumentException("Weight filename is empty.", nameof(rawName));
        if (rawName.Contains("..") || rawName.Contains('/') || rawName.Contains('\\'))
            throw new InvalidDataException($"Path traversal blocked in weight filename: '{rawName}'");
        string clean = Path.GetFileName(rawName.Trim());
        if (string.IsNullOrWhiteSpace(clean))
            throw new InvalidDataException("Invalid weight filename.");
        return clean;
    }
}
