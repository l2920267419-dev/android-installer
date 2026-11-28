using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AndroidInstaller.Localization;
using AndroidInstaller.Models;

namespace AndroidInstaller.Services
{
    public sealed class AdbResult
    {
        public int ExitCode { get; set; } = -1;
        public string Output { get; set; } = string.Empty;
        public bool TimedOut { get; set; }

        public bool Success => ExitCode == 0 && !TimedOut;
    }

    public sealed class AdbService
    {
        public string AdbPath { get; private set; } = string.Empty;
        public string Version { get; private set; } = string.Empty;

        public bool Available => !string.IsNullOrEmpty(AdbPath) && File.Exists(AdbPath);

        public AdbService()
        {
            AdbPath = LocateAdb();
        }

        private static string LocateAdb()
        {
            var candidates = new List<string>();
            var baseDir = AppContext.BaseDirectory;

            // Bundled copy next to the executable.
            candidates.Add(Path.Combine(baseDir, "adb", "adb.exe"));
            candidates.Add(Path.Combine(baseDir, "Assets", "adb", "adb.exe"));

            // ADB already on PATH.
            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathVar.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                candidates.Add(Path.Combine(dir.Trim(), "adb.exe"));
            }

            // Common SDK install locations.
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Android", "Sdk", "platform-tools", "adb.exe"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "platform-tools", "adb.exe"));
            candidates.Add(@"C:\platform-tools\adb.exe");

            foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(candidate)) return candidate;
            }
            return string.Empty;
        }

        public async Task<string> DetectVersionAsync()
        {
            var result = await RunAsync(new[] { "version" }, 10000).ConfigureAwait(false);
            var match = Regex.Match(result.Output ?? string.Empty, @"Android Debug Bridge version (\S+)");
            Version = match.Success ? match.Groups[1].Value : string.Empty;
            return Version;
        }

        public Task<AdbResult> StartServerAsync()
        {
            return RunAsync(new[] { "start-server" }, 30000);
        }

        public Task<AdbResult> KillServerAsync()
        {
            return RunAsync(new[] { "kill-server" }, 15000);
        }

        public async Task<List<DeviceInfo>> GetDevicesAsync()
        {
            var result = await RunAsync(new[] { "devices", "-l" }, 20000).ConfigureAwait(false);
            return ParseDevices(result.Output);
        }

        public static List<DeviceInfo> ParseDevices(string output)
        {
            var list = new List<DeviceInfo>();
            if (string.IsNullOrWhiteSpace(output)) return list;

            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim('\r', ' ', '\t');
                if (line.Length == 0) continue;
                if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("*", StringComparison.Ordinal)) continue;
                if (line.StartsWith("adb server", StringComparison.OrdinalIgnoreCase)) continue;

                var tokens = Regex.Split(line, "\\s+");
                if (tokens.Length < 2) continue;

                var serial = tokens[0];
                var state = tokens[1];
                if (serial.Length == 0 || state.Length == 0) continue;

                var extras = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 2; i < tokens.Length; i++)
                {
                    var idx = tokens[i].IndexOf(':');
                    if (idx <= 0) continue;
                    extras[tokens[i].Substring(0, idx)] = tokens[i].Substring(idx + 1);
                }

                var device = new DeviceInfo
                {
                    Serial = serial,
                    State = state,
                    Model = extras.TryGetValue("model", out var model) ? model : string.Empty,
                    Product = extras.TryGetValue("product", out var product) ? product : string.Empty,
                    Device = extras.TryGetValue("device", out var dev) ? dev : string.Empty,
                    TransportId = extras.TryGetValue("transport_id", out var tid) ? tid : string.Empty
                };
                list.Add(device);
            }

            return list.OrderBy(d => d.StateRank).ThenBy(d => d.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public async Task<DeviceInfo> FillDetailsAsync(DeviceInfo device)
        {
            if (device == null || !device.IsReady) return device;

            try
            {
                var props = await RunAsync(new[] { "-s", device.Serial, "shell", "getprop" }, 20000).ConfigureAwait(false);
                var map = ParseProps(props.Output);

                string model = map.TryGetValue("ro.product.model", out var m) ? m : string.Empty;
                string brand = map.TryGetValue("ro.product.brand", out var b) ? b : string.Empty;
                model = model.Replace('_', ' ').Trim();
                if (model.Length == 0) model = device.Title;
                device.DetailModel = model;

                string release = map.TryGetValue("ro.build.version.release", out var r) ? r : string.Empty;
                string sdk = map.TryGetValue("ro.build.version.sdk", out var s) ? s : string.Empty;
                device.DetailSystem = release.Length > 0
                    ? $"Android {release}" + (sdk.Length > 0 ? $"  ·  API {sdk}" : string.Empty)
                    : "—";

                string abi = map.TryGetValue("ro.product.cpu.abi", out var a) ? a : string.Empty;
                device.DetailArch = abi.Length > 0 ? abi : "—";

                device.Abis.Clear();
                var abiList = map.TryGetValue("ro.product.cpu.abilist", out var al) ? al : string.Empty;
                foreach (var item in abiList.Split(','))
                {
                    var value = item.Trim();
                    if (value.Length > 0 && !device.Abis.Contains(value, StringComparer.OrdinalIgnoreCase))
                        device.Abis.Add(value);
                }
                if (device.Abis.Count == 0 && abi.Length > 0) device.Abis.Add(abi);

                int sdkVersion = 0;
                if (int.TryParse(sdk, out var parsedSdk)) sdkVersion = parsedSdk;
                device.SdkVersion = sdkVersion;

                int density = 0;
                if (map.TryGetValue("ro.sf.lcd_density", out var lcdDensity))
                    int.TryParse(lcdDensity.Trim(), out density);

                // An override density (Developer options / display size) is more accurate than the build property.
                var wmDensity = await RunAsync(new[] { "-s", device.Serial, "shell", "wm", "density" }, 15000).ConfigureAwait(false);
                var overrideDensity = ParseDensity(wmDensity.Output);
                if (overrideDensity > 0) density = overrideDensity;
                device.Density = density;

                device.Locales.Clear();
                foreach (var key in new[] { "persist.sys.locale", "ro.product.locale", "persist.sys.language", "ro.product.locale.language" })
                {
                    if (!map.TryGetValue(key, out var locale)) continue;
                    foreach (var token in ParseLocales(locale))
                    {
                        if (!device.Locales.Contains(token, StringComparer.OrdinalIgnoreCase))
                            device.Locales.Add(token);
                    }
                }

                string serialNo = map.TryGetValue("ro.serialno", out var sn) ? sn : string.Empty;
                device.DetailSerial = serialNo.Length > 0 ? serialNo : device.Serial;

                var df = await RunAsync(new[] { "-s", device.Serial, "shell", "df", "-k", "/data" }, 20000).ConfigureAwait(false);
                device.DetailStorage = ParseStorage(df.Output);
            }
            catch
            {
                device.DetailModel = string.IsNullOrEmpty(device.DetailModel) ? device.Title : device.DetailModel;
                device.DetailSystem = "—";
                device.DetailArch = "—";
                device.DetailSerial = device.Serial;
                device.DetailStorage = "—";
                if (device.Abis.Count == 0 && !string.IsNullOrEmpty(device.DetailArch) && device.DetailArch != "—")
                    device.Abis.Add(device.DetailArch);
            }

            return device;
        }

        private static int ParseDensity(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return 0;
            int result = 0;
            foreach (Match match in Regex.Matches(output, @"density\s*[:=]\s*(\d+)", RegexOptions.IgnoreCase))
            {
                int value;
                if (int.TryParse(match.Groups[1].Value, out value) && value > 0) result = value;
            }
            return result;
        }

        private static IEnumerable<string> ParseLocales(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
            var cleaned = value.Trim().Replace('-', '_');
            var parts = cleaned.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<string>();
            foreach (var part in parts)
            {
                var token = part.Trim();
                if (token.Length == 0) continue;
                result.Add(token.ToLowerInvariant());
                var language = token.Split('_')[0];
                if (language.Length > 0) result.Add(language.ToLowerInvariant());
            }
            return result;
        }

        private static Dictionary<string, string> ParseProps(string output)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(output)) return map;

            foreach (var line in output.Split('\n'))
            {
                var match = Regex.Match(line.Trim(), @"^\[(.+?)\]: \[(.*)\]$");
                if (match.Success)
                {
                    map[match.Groups[1].Value] = match.Groups[2].Value;
                }
            }
            return map;
        }

        private static string ParseStorage(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return "—";

            foreach (var line in output.Split('\n').Reverse())
            {
                var parts = Regex.Split(line.Trim(), "\\s+");
                if (parts.Length < 4) continue;

                long totalKb, usedKb, freeKb;
                if (!long.TryParse(parts[1], out totalKb)) continue;
                if (!long.TryParse(parts[2], out usedKb)) continue;
                if (!long.TryParse(parts[3], out freeKb)) continue;
                if (totalKb <= 0) continue;

                double freeGb = freeKb / 1024.0 / 1024.0;
                double totalGb = totalKb / 1024.0 / 1024.0;
                return Loc.F("StorageValue", freeGb.ToString("0.0"), totalGb.ToString("0.0"));
            }
            return "—";
        }

        public async Task<AdbResult> InstallAsync(DeviceInfo device, ApkItem item, InstallOptions options, Action<string> onLine, IReadOnlyList<string> installPaths = null)
        {
            if (device == null || item == null) return new AdbResult { Output = "Invalid arguments" };

            var paths = installPaths != null && installPaths.Count > 0
                ? installPaths
                : (IReadOnlyList<string>)item.ApkPaths;

            var args = new List<string> { "-s", device.Serial, paths.Count > 1 ? "install-multiple" : "install" };
            if (options != null)
            {
                if (options.Replace) args.Add("-r");
                if (options.Downgrade) args.Add("-d");
                if (options.Grant) args.Add("-g");
                if (options.TestOnly) args.Add("-t");
            }
            args.AddRange(paths);

            return await RunAsync(args.ToArray(), 600000, onLine).ConfigureAwait(false);
        }

        public async Task<AdbResult> UninstallAsync(DeviceInfo device, string packageName, Action<string> onLine = null)
        {
            return await RunAsync(new[] { "-s", device.Serial, "uninstall", packageName }, 120000, onLine).ConfigureAwait(false);
        }

        public async Task<AdbResult> PushObbAsync(DeviceInfo device, ObbFile obb, Action<string> onLine = null)
        {
            var remoteDir = "/sdcard/Android/obb/" + obb.PackageName;
            await RunAsync(new[] { "-s", device.Serial, "shell", "mkdir", "-p", remoteDir }, 20000).ConfigureAwait(false);
            var remotePath = remoteDir + "/" + obb.FileName;
            return await RunAsync(new[] { "-s", device.Serial, "push", obb.Path, remotePath }, 600000, onLine).ConfigureAwait(false);
        }

        public Task<AdbResult> LaunchAppAsync(DeviceInfo device, string packageName)
        {
            return RunAsync(new[]
            {
                "-s", device.Serial, "shell", "monkey", "-p", packageName,
                "-c", "android.intent.category.LAUNCHER", "1"
            }, 30000);
        }

        public Task<AdbResult> PairAsync(string address, string code)
        {
            return RunAsync(new[] { "pair", address, code }, 60000);
        }

        public Task<AdbResult> ConnectAsync(string address)
        {
            return RunAsync(new[] { "connect", address }, 60000);
        }

        public Task<AdbResult> DisconnectAsync(string address)
        {
            return RunAsync(new[] { "disconnect", address }, 30000);
        }

        public Task<AdbResult> RunAsync(string[] args, int timeoutMs = 30000, Action<string> onLine = null)
        {
            return Task.Run(() =>
            {
                if (!Available)
                {
                    return new AdbResult { ExitCode = -1, Output = "adb.exe not found" };
                }

                var psi = new ProcessStartInfo
                {
                    FileName = AdbPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetDirectoryName(AdbPath) ?? AppContext.BaseDirectory
                };
                foreach (var arg in args) psi.ArgumentList.Add(arg);

                var sb = new StringBuilder();
                void Append(string line)
                {
                    if (line == null) return;
                    lock (sb) { sb.AppendLine(line); }
                    if (onLine != null)
                    {
                        try { onLine(line); } catch { }
                    }
                }

                try
                {
                    using var process = new Process { StartInfo = psi };
                    process.OutputDataReceived += (s, e) => Append(e.Data);
                    process.ErrorDataReceived += (s, e) => Append(e.Data);
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    bool exited = process.WaitForExit(timeoutMs);
                    if (!exited)
                    {
                        try { process.Kill(true); } catch { }
                        try { process.WaitForExit(3000); } catch { }
                    }
                    else
                    {
                        // Ensure asynchronous output handlers have flushed.
                        process.WaitForExit();
                    }

                    string output;
                    lock (sb) { output = sb.ToString().TrimEnd(); }

                    return new AdbResult
                    {
                        ExitCode = exited ? process.ExitCode : -1,
                        TimedOut = !exited,
                        Output = output
                    };
                }
                catch (Exception ex)
                {
                    return new AdbResult { ExitCode = -1, Output = ex.Message };
                }
            });
        }

        public static bool IsInstallSuccess(AdbResult result)
        {
            if (result == null || result.TimedOut) return false;
            var text = result.Output ?? string.Empty;
            if (Regex.IsMatch(text, @"Failure\s*\[[A-Z0-9_]+")) return false;
            if (Regex.IsMatch(text, @"^\s*Success\s*$", RegexOptions.Multiline)) return true;
            if (Regex.IsMatch(text, @"Performing Streamed Install", RegexOptions.IgnoreCase) && result.ExitCode == 0) return true;
            return result.ExitCode == 0 && !text.Contains("Failure", StringComparison.OrdinalIgnoreCase);
        }

        public static string ExtractErrorCode(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return string.Empty;
            var match = Regex.Match(output, @"Failure\s*\[([A-Z0-9_]+)");
            if (match.Success) return match.Groups[1].Value;
            match = Regex.Match(output, @"(INSTALL_[A-Z0-9_]+|DELETE_FAILED_[A-Z0-9_]+)");
            if (match.Success) return match.Groups[1].Value;
            return string.Empty;
        }
    }
}
