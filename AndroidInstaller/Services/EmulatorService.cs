using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AndroidInstaller.Localization;
using AndroidInstaller.Models;

namespace AndroidInstaller.Services
{
    public sealed class EmulatorProgress
    {
        public string Message { get; }
        public double? Fraction { get; }

        public EmulatorProgress(string message, double? fraction = null)
        {
            Message = message ?? string.Empty;
            Fraction = fraction;
        }
    }

    public sealed class EmulatorService
    {
        public const string AvdName = "medium_phone";

        private const string ToolsUrl =
            "https://dl.google.com/android/repository/commandlinetools-win-16111833_latest.zip";

        private static readonly HttpClient Http = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private readonly AdbService _adb;
        private readonly object _outputLock = new object();
        private Process _emulatorProcess;
        private string _lastOutput = string.Empty;
        private bool _running;

        private sealed class EmulatorSession
        {
            public string Serial { get; set; } = string.Empty;
            public int Port { get; set; }
        }

        public EmulatorService(AdbService adb)
        {
            _adb = adb ?? throw new ArgumentNullException(nameof(adb));
            LoadSession();
        }

        public string DataRoot { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidInstaller");

        public string SdkRoot => Path.Combine(DataRoot, "sdk");

        public string AndroidUserHome => Path.Combine(DataRoot, "android-home");

        public string AvdHome => Path.Combine(AndroidUserHome, "avd");

        public string CliPath => Path.Combine(SdkRoot, "cmdline-tools", "latest", "bin", "android.exe");

        public string EmulatorExe => Path.Combine(SdkRoot, "emulator", "emulator.exe");

        public string AvdIni => Path.Combine(AvdHome, AvdName + ".ini");

        public string Serial { get; private set; } = string.Empty;

        public int Port { get; private set; }

        // Persisted serial of the emulator this app launched. It lets the app
        // re-adopt its own emulator after a restart without mistaking another
        // emulator (5554, BlueStacks, etc.) for the built-in one.
        public string KnownSerial { get; private set; } = string.Empty;

        public int KnownPort { get; private set; }

        private string SessionPath => Path.Combine(DataRoot, "emulator-session.json");

        public bool IsRunning => _running && !string.IsNullOrEmpty(Serial);

        public bool IsProvisioned =>
            File.Exists(CliPath) && File.Exists(EmulatorExe) && File.Exists(AvdIni);

        public bool IsCliReady => File.Exists(CliPath);

        public bool IsEmulatorReady => File.Exists(EmulatorExe);

        public bool IsAvdReady => File.Exists(AvdIni);

        public string LastError { get; private set; } = string.Empty;

        public void Adopt(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return;
            if (!serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)) return;
            if (!MatchesBuiltIn(serial)) return;

            Serial = serial;
            if (int.TryParse(serial.Substring("emulator-".Length), out var port)) Port = port;
            _running = true;
        }

        public bool MatchesBuiltIn(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return false;
            if (!string.IsNullOrEmpty(KnownSerial))
                return string.Equals(serial, KnownSerial, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(Serial))
                return string.Equals(serial, Serial, StringComparison.OrdinalIgnoreCase);
            return false;
        }

        /// <summary>Keeps the service state in sync with the devices shown by adb.</summary>
        public void RefreshFromDevices(IEnumerable<DeviceInfo> devices)
        {
            if (devices == null) return;

            var expectedSerial = !string.IsNullOrEmpty(KnownSerial) ? KnownSerial : Serial;

            foreach (var device in devices)
            {
                if (device != null)
                {
                    device.IsBuiltInEmulator = MatchesBuiltIn(device.Serial);
                }
            }

            if (string.IsNullOrEmpty(expectedSerial))
            {
                if (_running)
                {
                    _running = false;
                    Serial = string.Empty;
                }
                return;
            }

            var emulator = devices.FirstOrDefault(d =>
                d != null &&
                string.Equals(d.Serial, expectedSerial, StringComparison.OrdinalIgnoreCase));

            if (emulator == null)
            {
                if (_running)
                {
                    // The emulator may be booting or may have been closed. Keep
                    // the persisted serial so a later refresh can re-adopt it.
                    _running = false;
                    Serial = string.Empty;
                }
                return;
            }

            if (!_running || !string.Equals(Serial, emulator.Serial, StringComparison.OrdinalIgnoreCase))
            {
                Adopt(emulator.Serial);
            }
        }

        public async Task EnsureReadyAsync(
            IProgress<EmulatorProgress> progress,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(DataRoot);
            LastError = string.Empty;

            if (!IsProvisioned)
            {
                var drive = TryGetDrive(DataRoot);
                if (drive != null && drive.AvailableFreeSpace < 10L * 1024 * 1024 * 1024)
                {
                    throw new IOException(Loc.T("EmulatorLowDisk"));
                }
            }

            if (!File.Exists(CliPath))
            {
                progress?.Report(new EmulatorProgress(Loc.F("EmulatorProgressDownloadCli", "0%"), 0));
                await DownloadToolsAsync(progress, log, cancellationToken).ConfigureAwait(false);
                progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressExtractCli")));
                ExtractTools(log);
            }

            if (!File.Exists(CliPath))
            {
                throw new InvalidOperationException(Loc.T("EmulatorToolsMissing"));
            }

            EnsurePlatformTools(log);

            if (!File.Exists(EmulatorExe))
            {
                progress?.Report(new EmulatorProgress(Loc.F("EmulatorProgressInstallEmulator", ""), null));
                var result = await RunCliAsync(
                    new[] { "sdk", "install", "emulator" },
                    TimeSpan.FromMinutes(45),
                    progress,
                    log,
                    cancellationToken).ConfigureAwait(false);

                if (result.ExitCode != 0 || !File.Exists(EmulatorExe))
                {
                    throw new IOException(Loc.F("EmulatorEmulatorInstallFailed", LastLines(result.Output)));
                }
            }

            if (!File.Exists(AvdIni))
            {
                progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressPrepare"), null));
                var result = await RunCliAsync(
                    new[] { "emulator", "create", AvdName },
                    TimeSpan.FromMinutes(60),
                    progress,
                    log,
                    cancellationToken).ConfigureAwait(false);

                if (result.ExitCode != 0 || !File.Exists(AvdIni))
                {
                    throw new IOException(Loc.F("EmulatorAvdCreateFailed", LastLines(result.Output)));
                }
            }

            if (!IsProvisioned)
            {
                throw new InvalidOperationException(Loc.T("EmulatorComponentIncomplete"));
            }

            progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressReady"), 1));
        }

        public async Task StartAsync(
            IProgress<EmulatorProgress> progress,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            if (IsRunning)
            {
                progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressReady"), 1));
                return;
            }

            if (!IsProvisioned)
            {
                throw new InvalidOperationException(Loc.T("EmulatorNotProvisioned"));
            }

            LastError = string.Empty;
            EnsurePlatformTools(log);

            var port = await FindFreePortAsync(cancellationToken).ConfigureAwait(false);
            Port = port;
            Serial = "emulator-" + port;
            KnownSerial = Serial;
            KnownPort = port;
            SaveSession();

            log?.Invoke("启动模拟器 AVD=" + AvdName + " port=" + port);
            progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressStarting")));

            var psi = CreateEmulatorStartInfo(port);
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (s, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data)) AppendOutput(e.Data);
            };
            process.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data)) AppendOutput(e.Data);
            };

            _emulatorProcess = process;
            _lastOutput = string.Empty;

            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                _emulatorProcess = null;
                throw new IOException(Loc.F("EmulatorProcessStartFailed", ex.Message), ex);
            }

            try
            {
                await WaitForBootAsync(process, Serial, progress, log, cancellationToken).ConfigureAwait(false);
                _running = true;
                progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressReady"), 1));
                log?.Invoke("模拟器已就绪：" + Serial);
            }
            catch
            {
                _running = false;
                try { process.Kill(true); } catch { }
                try { process.WaitForExit(3000); } catch { }
                Serial = string.Empty;
                KnownSerial = string.Empty;
                KnownPort = 0;
                ClearSession();
                throw;
            }
        }

        public async Task StopAsync(Action<string> log)
        {
            var serial = Serial;
            if (string.IsNullOrEmpty(serial))
            {
                _running = false;
                KnownSerial = string.Empty;
                KnownPort = 0;
                ClearSession();
                return;
            }

            log?.Invoke("> adb -s " + serial + " emu kill");
            try
            {
                await _adb.RunAsync(new[] { "-s", serial, "emu", "kill" }, 20000).ConfigureAwait(false);
            }
            catch
            {
                // The process kill below is still attempted.
            }

            if (_emulatorProcess != null)
            {
                try
                {
                    if (!_emulatorProcess.HasExited)
                    {
                        await _emulatorProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
                    }
                }
                catch
                {
                    try { _emulatorProcess.Kill(true); } catch { }
                }
            }

            try { _emulatorProcess?.Dispose(); } catch { }
            _emulatorProcess = null;
            _running = false;
            Serial = string.Empty;
            KnownSerial = string.Empty;
            KnownPort = 0;
            ClearSession();
            log?.Invoke("模拟器已关闭。");
        }

        public void Dispose()
        {
            // Never stop the emulator here: the user may want to keep using its window.
            try { _emulatorProcess?.Dispose(); } catch { }
            _emulatorProcess = null;
        }

        // ---------------------------------------------------------------- provisioning

        private async Task DownloadToolsAsync(
            IProgress<EmulatorProgress> progress,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            var downloadDir = Path.Combine(DataRoot, "downloads");
            Directory.CreateDirectory(downloadDir);
            var zipPath = Path.Combine(downloadDir, "commandlinetools-win.zip");
            var partPath = zipPath + ".part";

            Exception last = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    await DownloadFileAsync(ToolsUrl, partPath, progress, cancellationToken).ConfigureAwait(false);
                    ValidateZip(partPath);
                    if (File.Exists(zipPath)) File.Delete(zipPath);
                    File.Move(partPath, zipPath);
                    log?.Invoke("命令行工具下载完成。");
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    log?.Invoke("命令行工具下载失败（第 " + attempt + " 次）：" + ex.Message);
                    if (attempt < 3)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            throw new IOException(Loc.F("EmulatorToolsDownloadFailed", last?.Message ?? "unknown"), last);
        }

        private static async Task DownloadFileAsync(
            string url,
            string destination,
            IProgress<EmulatorProgress> progress,
            CancellationToken cancellationToken)
        {
            var existing = File.Exists(destination) ? new FileInfo(destination).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existing, null);
            }

            using var response = await Http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                try { File.Delete(destination); } catch { }
                throw new IOException("下载续传失败，请重试。");
            }

            var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!append) existing = 0;

            long total = 0;
            if (response.Content.Headers.ContentLength.HasValue)
            {
                total = existing + response.Content.Headers.ContentLength.Value;
            }

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(
                destination,
                append ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true);

            var buffer = new byte[81920];
            long received = existing;
            var lastReport = DateTime.UtcNow;

            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                var now = DateTime.UtcNow;
                if (now - lastReport > TimeSpan.FromMilliseconds(300))
                {
                    lastReport = now;
                    var pct = total > 0 ? received * 100.0 / total : (double?)null;
                    progress?.Report(new EmulatorProgress(
                        Loc.F("EmulatorProgressDownloadCli",
                            pct.HasValue ? pct.Value.ToString("0") + "%" : FormatBytes(received)),
                        pct.HasValue ? pct.Value / 100.0 : null));
                }
            }

            if (total > 0 && received < total)
            {
                throw new IOException("下载未完成：" + FormatBytes(received) + " / " + FormatBytes(total));
            }

            progress?.Report(new EmulatorProgress(Loc.F("EmulatorProgressDownloadCli", "100%"), 1));
        }

        private static void ValidateZip(string path)
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count == 0) throw new InvalidDataException("下载的压缩包为空。");
        }

        private void ExtractTools(Action<string> log)
        {
            var zipPath = Path.Combine(DataRoot, "downloads", "commandlinetools-win.zip");
            if (!File.Exists(zipPath)) throw new FileNotFoundException("命令行工具压缩包不存在。", zipPath);

            var temp = Path.Combine(DataRoot, "temp", "cmdline-tools-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(temp);

            try
            {
                ZipFile.ExtractToDirectory(zipPath, temp, true);
                var androidExe = Directory
                    .GetFiles(temp, "android.exe", SearchOption.AllDirectories)
                    .FirstOrDefault(p => p.Replace('\\', '/')
                        .EndsWith("/bin/android.exe", StringComparison.OrdinalIgnoreCase));

                if (androidExe == null) throw new InvalidDataException("压缩包中缺少 android.exe。");

                var binDir = Path.GetDirectoryName(androidExe);
                var root = Path.GetDirectoryName(binDir);
                if (root == null || !Directory.Exists(root)) throw new InvalidDataException("命令行工具目录无效。");

                var latest = Path.Combine(SdkRoot, "cmdline-tools", "latest");
                if (Directory.Exists(latest)) Directory.Delete(latest, true);
                Directory.CreateDirectory(Path.Combine(SdkRoot, "cmdline-tools"));
                Directory.Move(root, latest);

                if (!File.Exists(CliPath)) throw new IOException("android.exe 安装后未找到。");
                log?.Invoke("Android 命令行工具已就绪：" + CliPath);
                try { File.Delete(zipPath); } catch { }
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }

        private void EnsurePlatformTools(Action<string> log)
        {
            var target = Path.Combine(SdkRoot, "platform-tools");
            if (File.Exists(Path.Combine(target, "adb.exe"))) return;

            var source = Path.Combine(AppContext.BaseDirectory, "adb");
            if (!Directory.Exists(source)) return;

            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                var dest = Path.Combine(target, Path.GetFileName(file));
                try { File.Copy(file, dest, true); } catch { }
            }
            log?.Invoke("已准备 SDK platform-tools（供模拟器使用）。");
        }

        // ---------------------------------------------------------------- CLI process

        private async Task<ProcessResult> RunCliAsync(
            string[] arguments,
            TimeSpan timeout,
            IProgress<EmulatorProgress> progress,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo
            {
                FileName = CliPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = SdkRoot
            };

            psi.ArgumentList.Add("--sdk=" + SdkRoot);
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);
            ApplySdkEnvironment(psi);

            var output = new StringBuilder();
            var process = new Process { StartInfo = psi };
            var lastReport = DateTime.MinValue;
            var lastLogAt = DateTime.MinValue;
            var lastLogLine = string.Empty;

            void HandleLine(string line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;

                lock (_outputLock)
                {
                    output.AppendLine(line);
                    if (output.Length > 20000) output.Remove(0, output.Length - 16000);
                }

                var now = DateTime.UtcNow;
                var clean = TrimForLog(line);
                var noisy = line.IndexOf('%') >= 0 ||
                            line.IndexOf("Unzipping", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            line.IndexOf("Downloading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            line.IndexOf("Unpacking", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            line.IndexOf("ETA:", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!noisy || now - lastLogAt > TimeSpan.FromSeconds(1))
                {
                    if (!string.Equals(clean, lastLogLine, StringComparison.Ordinal))
                    {
                        log?.Invoke(clean);
                        lastLogLine = clean;
                    }
                    lastLogAt = now;
                }

                if (now - lastReport > TimeSpan.FromMilliseconds(250))
                {
                    lastReport = now;
                    progress?.Report(new EmulatorProgress(DescribeProgress(line), ParsePercent(line)));
                }
            }

            process.OutputDataReceived += (s, e) => HandleLine(e.Data);
            process.ErrorDataReceived += (s, e) => HandleLine(e.Data);

            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                return new ProcessResult(-1, ex.Message);
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var registration = cancellationToken.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
            });

            var exitTask = process.WaitForExitAsync();
            var delayTask = Task.Delay(timeout, cancellationToken);
            var completed = await Task.WhenAny(exitTask, delayTask).ConfigureAwait(false);

            if (completed != exitTask)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                try { await Task.WhenAny(exitTask, Task.Delay(5000)).ConfigureAwait(false); } catch { }
                try { process.WaitForExit(); } catch { }

                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                throw new TimeoutException("组件下载或安装超时。");
            }

            await exitTask.ConfigureAwait(false);
            try { process.WaitForExit(); } catch { }

            string text;
            lock (_outputLock) { text = output.ToString().TrimEnd(); }

            return new ProcessResult(process.ExitCode, text);
        }

        private ProcessStartInfo CreateEmulatorStartInfo(int port)
        {
            var psi = new ProcessStartInfo
            {
                FileName = EmulatorExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.Combine(SdkRoot, "emulator")
            };

            psi.ArgumentList.Add("-avd");
            psi.ArgumentList.Add(AvdName);
            psi.ArgumentList.Add("-port");
            psi.ArgumentList.Add(port.ToString());
            psi.ArgumentList.Add("-no-snapshot-load");
            psi.ArgumentList.Add("-no-boot-anim");
            psi.ArgumentList.Add("-gpu");
            psi.ArgumentList.Add("auto");
            psi.ArgumentList.Add("-netdelay");
            psi.ArgumentList.Add("none");
            psi.ArgumentList.Add("-netspeed");
            psi.ArgumentList.Add("full");

            ApplySdkEnvironment(psi);
            return psi;
        }

        private void ApplySdkEnvironment(ProcessStartInfo psi)
        {
            psi.Environment["ANDROID_SDK_ROOT"] = SdkRoot;
            psi.Environment["ANDROID_HOME"] = SdkRoot;
            psi.Environment["ANDROID_USER_HOME"] = AndroidUserHome;
            psi.Environment["ANDROID_AVD_HOME"] = AvdHome;
            psi.Environment["ANDROID_EMULATOR_HOME"] = AndroidUserHome;

            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var prefix = Path.Combine(SdkRoot, "platform-tools") + Path.PathSeparator +
                         Path.Combine(SdkRoot, "emulator") + Path.PathSeparator;
            psi.Environment["PATH"] = prefix + path;
        }

        private void LoadSession()
        {
            try
            {
                if (!File.Exists(SessionPath)) return;
                var state = JsonSerializer.Deserialize<EmulatorSession>(File.ReadAllText(SessionPath));
                if (state == null ||
                    string.IsNullOrWhiteSpace(state.Serial) ||
                    !state.Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                KnownSerial = state.Serial;
                KnownPort = state.Port;
            }
            catch
            {
                // A corrupted session marker must never prevent startup.
            }
        }

        private void SaveSession()
        {
            try
            {
                Directory.CreateDirectory(DataRoot);
                File.WriteAllText(
                    SessionPath,
                    JsonSerializer.Serialize(new EmulatorSession
                    {
                        Serial = KnownSerial,
                        Port = KnownPort
                    }));
            }
            catch
            {
                // Best effort only.
            }
        }

        private void ClearSession()
        {
            try
            {
                if (File.Exists(SessionPath)) File.Delete(SessionPath);
            }
            catch
            {
                // Best effort only.
            }
        }

        private async Task<int> FindFreePortAsync(CancellationToken cancellationToken)
        {
            var usedPorts = new HashSet<int>();
            try
            {
                var devices = await _adb.GetDevicesAsync().ConfigureAwait(false);
                foreach (var device in devices)
                {
                    if (device.Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(device.Serial.Substring("emulator-".Length), out var used))
                    {
                        usedPorts.Add(used);
                    }
                }
            }
            catch
            {
                // adb may not be ready yet; the listener check below still applies.
            }

            try
            {
                foreach (var listener in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    usedPorts.Add(listener.Port);
                }
            }
            catch
            {
                // Best effort.
            }

            for (var port = 5580; port <= 5598; port += 2)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!usedPorts.Contains(port)) return port;
            }

            throw new InvalidOperationException(Loc.T("EmulatorNoPort"));
        }

        private async Task WaitForBootAsync(
            Process process,
            string serial,
            IProgress<EmulatorProgress> progress,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            var start = DateTime.UtcNow;
            var deadline = start.AddMinutes(5);
            var checkedDevice = false;

            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (process != null && process.HasExited && !checkedDevice)
                {
                    // Some emulator builds hand off to qemu and exit, so only fail when
                    // adb has not seen the device shortly after the wrapper exits.
                    if ((DateTime.UtcNow - start).TotalSeconds > 20)
                    {
                        throw new IOException("模拟器进程已退出。" + LastLines(ReadProcessOutput()));
                    }
                }

                try
                {
                    var devices = await _adb.GetDevicesAsync().ConfigureAwait(false);
                    var device = devices.FirstOrDefault(d =>
                        string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase));

                    if (device != null)
                    {
                        checkedDevice = true;
                        if (device.IsReady)
                        {
                            var boot = await _adb.RunAsync(
                                new[] { "-s", serial, "shell", "getprop", "sys.boot_completed" },
                                15000).ConfigureAwait(false);

                            if (boot.Output != null && boot.Output.Trim() == "1")
                            {
                                return;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    log?.Invoke("等待模拟器：" + ex.Message);
                }

                progress?.Report(new EmulatorProgress(Loc.T("EmulatorProgressWaitingBoot")));
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }

            throw new TimeoutException(Loc.T("EmulatorTimeout"));
        }

        private void AppendOutput(string line)
        {
            lock (_outputLock)
            {
                _lastOutput += line + Environment.NewLine;
                if (_lastOutput.Length > 12000) _lastOutput = _lastOutput.Substring(_lastOutput.Length - 8000);
            }
        }

        private string ReadProcessOutput()
        {
            lock (_outputLock) { return _lastOutput; }
        }

        // ---------------------------------------------------------------- helpers

        private static DriveInfo TryGetDrive(string path)
        {
            try
            {
                var root = Path.GetPathRoot(path);
                return string.IsNullOrEmpty(root) ? null : new DriveInfo(root);
            }
            catch
            {
                return null;
            }
        }

        private static double? ParsePercent(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            var matches = Regex.Matches(line, @"(\d{1,3})%");
            if (matches.Count == 0) return null;
            if (!int.TryParse(matches[matches.Count - 1].Groups[1].Value, out var pct)) return null;
            if (pct < 0 || pct > 100) return null;
            return pct / 100.0;
        }

        private static string DescribeProgress(string line)
        {
            var clean = Regex.Replace(line ?? string.Empty, @"\x1B\[[0-9;]*m", string.Empty);
            var pct = ParsePercent(clean);
            var suffix = pct.HasValue ? " " + (pct.Value * 100).ToString("0") + "%" : string.Empty;

            if (clean.IndexOf("Unzipping system-images", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.F("EmulatorProgressExtractImage", suffix);
            if (clean.IndexOf("Unzipping emulator", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("EmulatorProgressExtractEmulator") + suffix;
            if (clean.IndexOf("Unzipping", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("EmulatorProgressExtractComponents") + suffix;
            if (clean.IndexOf("sys-img", StringComparison.OrdinalIgnoreCase) >= 0 ||
                clean.IndexOf("system-images", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.F("EmulatorProgressImage", suffix);
            if (clean.IndexOf("emulator", StringComparison.OrdinalIgnoreCase) >= 0 &&
                clean.IndexOf(".zip", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.F("EmulatorProgressInstallEmulator", suffix);
            if (clean.IndexOf("Downloading Android CLI", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.F("EmulatorProgressDownloadCli", suffix);

            clean = Regex.Replace(clean, @"[#\.]{20,}", " ");
            clean = Regex.Replace(clean, @"\s+", " ").Trim();
            if (clean.Length > 180) clean = clean.Substring(0, 180) + "…";
            return clean;
        }

        private static string TrimForLog(string line)
        {
            if (string.IsNullOrEmpty(line)) return string.Empty;
            var clean = Regex.Replace(line, @"\x1B\[[0-9;]*m", string.Empty);
            clean = Regex.Replace(clean, @"[#\.]{20,}", " ");
            clean = Regex.Replace(clean, @"\s+", " ").Trim();
            if (clean.Length > 220) clean = clean.Substring(0, 220) + "…";
            return clean;
        }

        private static string LastLines(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var tail = string.Join(" | ", lines.Skip(Math.Max(0, lines.Count - 4)));
            if (tail.Length > 300) tail = tail.Substring(tail.Length - 300);
            return tail.Length == 0 ? string.Empty : " " + tail;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
        }

        private sealed class ProcessResult
        {
            public int ExitCode { get; }
            public string Output { get; }

            public ProcessResult(int exitCode, string output)
            {
                ExitCode = exitCode;
                Output = output ?? string.Empty;
            }
        }
    }
}
