using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AndroidInstaller.Localization;
using AndroidInstaller.Models;

namespace AndroidInstaller.Services
{
    public static class ApkInspector
    {
        public static readonly string[] Extensions = { ".apk", ".apks", ".xapk", ".apkm" };

        public static bool IsSupported(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var ext = Path.GetExtension(path);
            return ext != null && Extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        public static Task<ApkItem> InspectAsync(string path) => Task.Run(() => Inspect(path));

        public static ApkItem Inspect(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("File not found", path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".apk") return InspectSingle(path);
            return InspectArchive(path, ext);
        }

        private static ApkItem InspectSingle(string path)
        {
            var manifest = ReadManifest(path);
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.PackageName))
                throw new InvalidDataException(Loc.T("ParseFailed"));

            var file = new FileInfo(path);
            var item = new ApkItem
            {
                FileName = file.Name,
                PackageName = manifest.PackageName,
                VersionName = manifest.VersionName ?? string.Empty,
                VersionCode = manifest.VersionCode,
                MinSdk = manifest.MinSdk,
                TotalSize = file.Length,
                FromArchive = false
            };
            item.AddPart(path, manifest.SplitName);
            item.HasBase = string.IsNullOrWhiteSpace(manifest.SplitName);
            if (!string.IsNullOrWhiteSpace(manifest.SplitName)) item.SplitNames.Add(manifest.SplitName);
            return item;
        }

        private static ApkItem InspectArchive(string path, string ext)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AndroidInstaller", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(tempDir);

            try
            {
                ExtractArchive(path, tempDir);

                var allApks = Directory.GetFiles(tempDir, "*.apk", SearchOption.AllDirectories).ToList();
                if (allApks.Count == 0)
                    throw new InvalidDataException(Loc.T("ParseFailed"));

                var splitFolderApks = allApks
                    .Where(p => p.Replace('\\', '/').Contains("/splits/", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (splitFolderApks.Count > 0)
                {
                    allApks = splitFolderApks;
                }
                else
                {
                    allApks = allApks
                        .Where(p =>
                        {
                            var normalized = p.Replace('\\', '/');
                            return !normalized.Contains("/standalones/", StringComparison.OrdinalIgnoreCase)
                                && !normalized.Contains("/instant/", StringComparison.OrdinalIgnoreCase);
                        })
                        .ToList();
                }

                var entries = new List<(string Path, ManifestInfo Manifest)>();
                foreach (var apk in allApks)
                {
                    try
                    {
                        var m = ReadManifest(apk);
                        if (m != null && !string.IsNullOrWhiteSpace(m.PackageName))
                            entries.Add((apk, m));
                    }
                    catch
                    {
                        // Some bundles include helper APKs that are not installable; skip them.
                    }
                }

                if (entries.Count == 0)
                    throw new InvalidDataException(Loc.T("ParseFailed"));

                var baseEntry = entries.FirstOrDefault(e =>
                        e.Manifest.SplitName == null &&
                        Path.GetFileName(e.Path).StartsWith("base", StringComparison.OrdinalIgnoreCase))
                    .Manifest;
                if (baseEntry == null)
                    baseEntry = entries.FirstOrDefault(e => e.Manifest.SplitName == null).Manifest;
                if (baseEntry == null)
                    baseEntry = entries[0].Manifest;

                var package = baseEntry.PackageName;

                var selected = new List<(string Path, ManifestInfo Manifest)>();
                var seenSplits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in entries.Where(x => string.Equals(x.Manifest.PackageName, package, StringComparison.Ordinal)))
                {
                    var key = e.Manifest.SplitName ?? Path.GetFileName(e.Path);
                    if (!seenSplits.Add(key)) continue;
                    selected.Add(e);
                }

                // Ensure the base package is present once.
                if (!selected.Any(x => string.Equals(x.Path, entries.First(x => x.Manifest == baseEntry).Path, StringComparison.OrdinalIgnoreCase)))
                {
                    selected.Insert(0, entries.First(x => x.Manifest == baseEntry));
                }

                var item = new ApkItem
                {
                    FileName = Path.GetFileName(path),
                    PackageName = package,
                    VersionName = baseEntry.VersionName ?? string.Empty,
                    VersionCode = baseEntry.VersionCode,
                    MinSdk = baseEntry.MinSdk,
                    FromArchive = true,
                    ArchiveKind = ext.Trim('.').ToUpperInvariant(),
                    TempDir = tempDir,
                    HasBase = true
                };

                long total = 0;
                foreach (var e in selected)
                {
                    item.AddPart(e.Path, e.Manifest.SplitName);
                    if (!string.IsNullOrWhiteSpace(e.Manifest.SplitName)) item.SplitNames.Add(e.Manifest.SplitName);
                    try { total += new FileInfo(e.Path).Length; } catch { }
                }

                foreach (var obb in Directory.GetFiles(tempDir, "*.obb", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(tempDir, obb).Replace('\\', '/');
                    var segments = relative.Split('/');
                    var obbIndex = Array.FindIndex(segments, s => string.Equals(s, "obb", StringComparison.OrdinalIgnoreCase));
                    var obbPackage = obbIndex >= 0 && obbIndex + 1 < segments.Length
                        ? segments[obbIndex + 1]
                        : GuessPackageFromObbName(Path.GetFileName(obb));
                    if (string.IsNullOrWhiteSpace(obbPackage)) obbPackage = package;

                    long obbSize = 0;
                    try { obbSize = new FileInfo(obb).Length; } catch { }
                    total += obbSize;

                    item.ObbFiles.Add(new ObbFile
                    {
                        Path = obb,
                        FileName = Path.GetFileName(obb),
                        PackageName = obbPackage
                    });
                }

                item.TotalSize = total;
                return item;
            }
            catch
            {
                TryDeleteDirectory(tempDir);
                throw;
            }
        }

        private static void ExtractArchive(string path, string tempDir)
        {
            using var zip = ZipFile.OpenRead(path);
            var fullTemp = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;

            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (string.IsNullOrEmpty(name)) continue;
                var normalized = name.Replace('\\', '/');

                // Reject traversal and rooted entries (Zip Slip). A user-supplied
                // .apks/.xapk/.apkm must never be able to write outside the temp
                // directory, including via "C:\..." or "/..." names.
                var segments = normalized.Split('/');
                if (segments.Any(s => string.Equals(s, "..", StringComparison.Ordinal))) continue;
                if (normalized.StartsWith("/", StringComparison.Ordinal)) continue;
                if (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':') continue;
                if (entry.Name.Length == 0) continue;

                var destination = Path.GetFullPath(
                    Path.Combine(tempDir, normalized.Replace('/', Path.DirectorySeparatorChar)));

                if (!destination.StartsWith(fullTemp, StringComparison.OrdinalIgnoreCase)) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? tempDir);
                entry.ExtractToFile(destination, true);
            }
        }

        private static ManifestInfo ReadManifest(string apkPath)
        {
            using var zip = ZipFile.OpenRead(apkPath);
            var entry = zip.GetEntry("AndroidManifest.xml");
            if (entry == null) return null;

            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return AxmlParser.Parse(memory.ToArray());
        }

        private static string GuessPackageFromObbName(string fileName)
        {
            var match = Regex.Match(fileName, @"^(?:main|patch)\.\d+\.(.+)\.obb$", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : string.Empty;
        }

        public static void Cleanup(ApkItem item)
        {
            if (item == null) return;
            if (!string.IsNullOrWhiteSpace(item.TempDir)) TryDeleteDirectory(item.TempDir);
        }

        public static void CleanupAll(IEnumerable<ApkItem> items)
        {
            if (items == null) return;
            foreach (var item in items) Cleanup(item);
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch
            {
                // Ignore: temp folder may still be locked briefly by the OS.
            }
        }
    }
}
