using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AndroidInstaller.Models;

namespace AndroidInstaller.Services
{
    public sealed class SplitSelection
    {
        public List<string> Paths { get; } = new List<string>();
        public int Total { get; set; }
        public int Selected => Paths.Count;
        public string Summary { get; set; } = string.Empty;
    }

    /// <summary>
    /// Picks the split APKs that actually belong on the connected device.
    /// A bundle may ship several ABI, density and language variants; Android
    /// accepts only one alternative per configuration dimension.
    /// </summary>
    public static class SplitSelector
    {
        private enum PartKind { Base, Module, Abi, Density, Language, Texture, Other }

        private sealed class Part
        {
            public string Path;
            public string SplitName;
            public string FileName;
            public string Module;
            public string Token;
            public PartKind Kind;
        }

        private static readonly HashSet<string> AbiTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "arm64_v8a", "armeabi_v7a", "armeabi", "x86", "x86_64", "mips", "mips64"
        };

        private static readonly Dictionary<string, int> DensityBuckets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ldpi"] = 120,
            ["mdpi"] = 160,
            ["tvdpi"] = 213,
            ["hdpi"] = 240,
            ["xhdpi"] = 320,
            ["xxhdpi"] = 480,
            ["xxxhdpi"] = 640
        };

        private static readonly HashSet<string> TextureTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "astc", "etc2", "etc1", "s3tc", "dxt", "atc", "pvrtc", "paletted"
        };

        private static readonly string[] TexturePreference = { "etc2", "etc1", "s3tc", "atc", "pvrtc", "astc", "dxt", "paletted" };

        public static SplitSelection Select(ApkItem item, DeviceInfo device)
        {
            var result = new SplitSelection();
            if (item == null || item.ApkPaths.Count == 0) return result;

            var paths = item.ApkPaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            result.Total = paths.Count;
            if (paths.Count <= 1)
            {
                result.Paths.AddRange(paths);
                result.Summary = "1 / 1";
                return result;
            }

            var parts = paths.Select(p => BuildPart(p, item)).ToList();
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // A session may contain exactly one base APK.
            var baseParts = parts.Where(p => p.Kind == PartKind.Base).ToList();
            Part basePart = null;
            if (baseParts.Count > 0)
            {
                basePart = baseParts.FirstOrDefault(p => string.Equals(p.FileName, "base", StringComparison.OrdinalIgnoreCase))
                           ?? baseParts.FirstOrDefault(p => string.Equals(p.FileName, "base-master", StringComparison.OrdinalIgnoreCase))
                           ?? baseParts.FirstOrDefault(p => p.FileName.StartsWith("base", StringComparison.OrdinalIgnoreCase))
                           ?? baseParts[0];
                selected.Add(basePart.Path);
            }

            foreach (var moduleMaster in parts.Where(p => p.Kind == PartKind.Module))
                selected.Add(moduleMaster.Path);

            var configGroups = parts
                .Where(p => p.Kind == PartKind.Abi || p.Kind == PartKind.Density || p.Kind == PartKind.Language
                            || p.Kind == PartKind.Texture || p.Kind == PartKind.Other)
                .GroupBy(p => p.Module ?? string.Empty, StringComparer.OrdinalIgnoreCase);

            foreach (var group in configGroups)
            {
                var partsInGroup = group.ToList();

                var abi = ChooseAbi(partsInGroup, device);
                if (abi != null) selected.Add(abi.Path);

                var density = ChooseDensity(partsInGroup, device);
                if (density != null) selected.Add(density.Path);

                var language = ChooseLanguage(partsInGroup, device);
                if (language != null) selected.Add(language.Path);

                var texture = ChooseTexture(partsInGroup);
                if (texture != null) selected.Add(texture.Path);

                foreach (var other in partsInGroup.Where(p => p.Kind == PartKind.Other))
                    selected.Add(other.Path);
            }

            if (selected.Count == 0)
            {
                result.Paths.AddRange(paths);
                result.Summary = paths.Count + " / " + paths.Count;
                return result;
            }

            // Preserve the original order, but always put the base APK first.
            if (basePart != null) result.Paths.Add(basePart.Path);
            foreach (var part in parts)
            {
                if (ReferenceEquals(part, basePart)) continue;
                if (selected.Contains(part.Path)) result.Paths.Add(part.Path);
            }

            var specs = new List<string>();
            if (device != null && device.Abis.Count > 0) specs.Add(device.Abis[0]);
            if (device != null && device.Density > 0) specs.Add(device.Density + "dpi");
            if (device != null && device.Locales.Count > 0) specs.Add(device.Locales[0]);

            result.Summary = result.Paths.Count + " / " + parts.Count
                             + (specs.Count > 0 ? "  ·  " + string.Join(" / ", specs) : string.Empty);
            return result;
        }

        private static Part BuildPart(string path, ApkItem item)
        {
            var fileName = System.IO.Path.GetFileNameWithoutExtension(path);
            var splitName = item != null && item.SplitNameByPath.TryGetValue(path, out var known) ? known : null;
            if (string.IsNullOrWhiteSpace(splitName)) splitName = GuessSplitName(fileName);

            var part = new Part
            {
                Path = path,
                FileName = fileName,
                SplitName = splitName,
                Module = string.Empty,
                Token = string.Empty,
                Kind = PartKind.Other
            };

            if (string.IsNullOrWhiteSpace(splitName))
            {
                part.Kind = PartKind.Base;
                return part;
            }

            splitName = splitName.Trim().Replace('-', '_');
            var configIndex = splitName.LastIndexOf("config.", StringComparison.OrdinalIgnoreCase);
            if (configIndex >= 0)
            {
                part.Module = splitName.Substring(0, configIndex).TrimEnd('.').Trim();
                part.Token = splitName.Substring(configIndex + "config.".Length).Trim().ToLowerInvariant();
            }
            else
            {
                part.Kind = PartKind.Module;
                return part;
            }

            if (AbiTokens.Contains(part.Token)) part.Kind = PartKind.Abi;
            else if (DensityBuckets.ContainsKey(part.Token) || Regex.IsMatch(part.Token, @"^\d+dpi$")) part.Kind = PartKind.Density;
            else if (TextureTokens.Contains(part.Token)) part.Kind = PartKind.Texture;
            else if (Regex.IsMatch(part.Token, @"^[a-z]{2,3}(_[a-z]{2,4})?$")) part.Kind = PartKind.Language;
            else part.Kind = PartKind.Other;

            return part;
        }

        private static string GuessSplitName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            if (fileName.StartsWith("split_config.", StringComparison.OrdinalIgnoreCase))
                return "config." + fileName.Substring("split_config.".Length);
            if (fileName.StartsWith("config.", StringComparison.OrdinalIgnoreCase))
                return fileName;
            if (fileName.StartsWith("base-", StringComparison.OrdinalIgnoreCase))
            {
                // base-master / base-master_2 are alternative base APKs, not config splits.
                var token = fileName.Substring("base-".Length);
                return LooksLikeConfigToken(token) ? "config." + token : null;
            }
            var index = fileName.IndexOf(".config.", StringComparison.OrdinalIgnoreCase);
            if (index > 0) return fileName.Substring(0, index) + fileName.Substring(index);
            if (fileName.StartsWith("split_", StringComparison.OrdinalIgnoreCase))
                return fileName.Substring("split_".Length);
            return null;
        }

        private static bool LooksLikeConfigToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            var normalized = token.Trim().Replace('-', '_').ToLowerInvariant();
            return AbiTokens.Contains(normalized)
                   || DensityBuckets.ContainsKey(normalized)
                   || Regex.IsMatch(normalized, @"^\d+dpi$")
                   || Regex.IsMatch(normalized, @"^[a-z]{2,3}(_[a-z]{2,4})?$");
        }

        private static string NormalizeAbi(string value)
        {
            return (value ?? string.Empty).Trim().Replace('-', '_').ToLowerInvariant();
        }

        private static Part ChooseAbi(List<Part> parts, DeviceInfo device)
        {
            var abiParts = parts.Where(p => p.Kind == PartKind.Abi).ToList();
            if (abiParts.Count == 0) return null;

            var deviceAbis = new List<string>();
            if (device != null)
            {
                foreach (var abi in device.Abis) deviceAbis.Add(NormalizeAbi(abi));
                if (deviceAbis.Count == 0 && !string.IsNullOrWhiteSpace(device.DetailArch))
                    deviceAbis.Add(NormalizeAbi(device.DetailArch));
            }

            foreach (var abi in deviceAbis.Distinct())
            {
                var match = abiParts.FirstOrDefault(p => string.Equals(p.Token, abi, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }

            // Unknown or unsupported device: keep one, prefer 64-bit ARM.
            return abiParts.FirstOrDefault(p => p.Token == "arm64_v8a")
                   ?? abiParts.FirstOrDefault(p => p.Token == "armeabi_v7a")
                   ?? abiParts[0];
        }

        private static Part ChooseDensity(List<Part> parts, DeviceInfo device)
        {
            var densityParts = parts.Where(p => p.Kind == PartKind.Density).ToList();
            if (densityParts.Count == 0) return null;

            if (device == null || device.Density <= 0) return densityParts[0];

            var candidates = densityParts
                .Select(p => new { Part = p, Density = DensityValue(p.Token) })
                .Where(x => x.Density > 0)
                .OrderBy(x => Math.Abs(x.Density - device.Density))
                .ThenByDescending(x => x.Density)
                .ToList();

            return candidates.Count > 0 ? candidates[0].Part : densityParts[0];
        }

        private static int DensityValue(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return 0;
            int numeric;
            if (int.TryParse(token.TrimEnd('d', 'p', 'i').Trim(), out numeric)) return numeric;
            int bucket;
            if (DensityBuckets.TryGetValue(token, out bucket)) return bucket;
            return 0;
        }

        private static Part ChooseLanguage(List<Part> parts, DeviceInfo device)
        {
            var languageParts = parts.Where(p => p.Kind == PartKind.Language).ToList();
            if (languageParts.Count == 0) return null;

            if (device == null || device.Locales.Count == 0) return null;

            foreach (var locale in device.Locales)
            {
                var normalized = NormalizeAbi(locale);
                var exact = languageParts.FirstOrDefault(p => string.Equals(p.Token, normalized, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;

                var language = normalized.Split('_')[0];
                var match = languageParts.FirstOrDefault(p => string.Equals(p.Token.Split('_')[0], language, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }

            return null;
        }

        private static Part ChooseTexture(List<Part> parts)
        {
            var textureParts = parts.Where(p => p.Kind == PartKind.Texture).ToList();
            if (textureParts.Count == 0) return null;

            foreach (var preferred in TexturePreference)
            {
                var match = textureParts.FirstOrDefault(p => string.Equals(p.Token, preferred, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            return textureParts[0];
        }
    }
}
