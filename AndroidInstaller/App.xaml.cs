using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AndroidInstaller.Localization;
using AndroidInstaller.Services;

namespace AndroidInstaller
{
    public partial class App : Application
    {
        private const string SingleInstanceMutexName = "AndroidInstaller_SingleInstance";
        private Mutex _singleInstanceMutex;
        private bool _ownsSingleInstance;
        private SingleInstanceIpc.Server _singleInstanceServer;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            DispatcherUnhandledException += OnDispatcherUnhandledException;

            try
            {
                _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out _ownsSingleInstance);
            }
            catch (Exception ex)
            {
                WriteCrashLog(ex, "SingleInstance");
                _ownsSingleInstance = true;
            }

            if (!_ownsSingleInstance)
            {
                var incomingFiles = GetSupportedFileArguments(e.Args);
                var delegated = SingleInstanceIpc.TrySend(incomingFiles);

                if (delegated)
                {
                    Shutdown(0);
                    return;
                }

                MessageBox.Show(
                    "安卓安装器已经在运行。\nAndroid Installer is already running.",
                    "安卓安装器 / Android Installer",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            if (e.Args.Any(a => string.Equals(a, "--safe", StringComparison.OrdinalIgnoreCase)))
            {
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            }

            SettingsStore.Load();
            Loc.SetLanguage(SettingsStore.Current.Language);
            ThemeManager.Apply(SettingsStore.Current.Theme);

            if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--inspect", StringComparison.OrdinalIgnoreCase))
            {
                RunInspect(e.Args[1], e.Args.Length >= 3 ? e.Args[2] : null);
                Shutdown(0);
                return;
            }

            if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--emu-test", StringComparison.OrdinalIgnoreCase))
            {
                RunEmulatorTest(e.Args[1]);
                return;
            }

            if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--shot", StringComparison.OrdinalIgnoreCase))
            {
                RunShot(e.Args);
                return;
            }

            var window = new MainWindow();
            MainWindow = window;

            _singleInstanceServer = new SingleInstanceIpc.Server(
                paths => Dispatcher.BeginInvoke(new Action(() => HandleExternalFiles(paths))),
                () => Dispatcher.BeginInvoke(new Action(ActivateMainWindow)));
            _singleInstanceServer.Start();

            window.Show();

            var startupFiles = GetSupportedFileArguments(e.Args);
            if (startupFiles.Length > 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _ = window.AddFilesFromExternalAsync(startupFiles);
                }), DispatcherPriority.ApplicationIdle);
            }
        }

        private static string[] GetSupportedFileArguments(IEnumerable<string> args)
        {
            return (args ?? Array.Empty<string>())
                .Where(a => !a.StartsWith("--", StringComparison.Ordinal))
                .Where(File.Exists)
                .Where(ApkInspector.IsSupported)
                .ToArray();
        }

        private void HandleExternalFiles(string[] files)
        {
            ActivateMainWindow();
            if (MainWindow is MainWindow window && files != null && files.Length > 0)
            {
                _ = window.AddFilesFromExternalAsync(files);
            }
        }

        private void ActivateMainWindow()
        {
            if (MainWindow is MainWindow window)
            {
                window.ActivateFromExternal();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _singleInstanceServer?.Dispose(); } catch { }
            _singleInstanceServer = null;

            if (_singleInstanceMutex != null)
            {
                try
                {
                    if (_ownsSingleInstance)
                    {
                        _singleInstanceMutex.ReleaseMutex();
                    }
                }
                catch
                {
                    // ignored
                }
                finally
                {
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                }
            }

            base.OnExit(e);
        }

        private async void RunEmulatorTest(string output)
        {
            var text = new StringBuilder();
            var gate = new object();
            void Write(string line)
            {
                lock (gate) text.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            }

            var adb = new AdbService();
            var emulator = new EmulatorService(adb);
            var progress = new InlineProgress(p => Write("[stage] " + p.Message));

            try
            {
                Write("data: " + emulator.DataRoot);
                await adb.DetectVersionAsync();
                Write("adb: " + adb.Version + " / " + adb.AdbPath);
                await adb.StartServerAsync();

                await emulator.EnsureReadyAsync(progress, Write, CancellationToken.None);
                Write("provisioned: " + emulator.IsProvisioned);

                await emulator.StartAsync(progress, Write, CancellationToken.None);
                Write("serial: " + emulator.Serial);

                var devices = await adb.GetDevicesAsync();
                foreach (var device in devices) Write("device: " + device.Serial + " / " + device.State);

                var target = devices.FirstOrDefault(d => d.Serial == emulator.Serial);
                if (target != null)
                {
                    await adb.FillDetailsAsync(target);
                    Write("model: " + target.DetailModel + " / " + target.DetailSystem + " / " + target.DetailArch);
                }

                Write("RESULT: OK");
                File.WriteAllText(output, text.ToString());
                emulator.Dispose();
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Write("RESULT: FAIL " + ex);
                try { File.WriteAllText(output, text.ToString()); } catch { }
                emulator.Dispose();
                Shutdown(2);
            }
        }

        private sealed class InlineProgress : IProgress<EmulatorProgress>
        {
            private readonly Action<EmulatorProgress> _report;

            public InlineProgress(Action<EmulatorProgress> report)
            {
                _report = report;
            }

            public void Report(EmulatorProgress value)
            {
                _report?.Invoke(value);
            }
        }

        private async void RunShot(string[] args)
        {
            string output = args[1];
            string theme = args.Length > 2 ? args[2] : SettingsStore.Current.Theme;
            string language = args.Length > 3 ? args[3] : SettingsStore.Current.Language;
            double width = args.Length > 4 ? double.Parse(args[4]) : 1020;
            double height = args.Length > 5 ? double.Parse(args[5]) : 780;

            ThemeManager.Apply(theme);
            Loc.SetLanguage(language);

            var window = new MainWindow();
            window.Width = width;
            window.Height = height;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -4000;
            window.Top = -4000;
            window.ShowInTaskbar = false;
            window.Show();

            if (args.Length > 6 && !string.IsNullOrWhiteSpace(args[6]))
            {
                await window.AddFilesForDiagnosticsAsync(args[6]);
            }

            await Task.Delay(3000);
            window.UpdateLayout();

            var root = window.Content as FrameworkElement;
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var dc = background.RenderOpen())
            {
                dc.DrawRectangle(window.Background, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
            }
            bitmap.Render(background);
            if (root != null) bitmap.Render(root);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(output))
            {
                encoder.Save(stream);
            }

            try
            {
                File.WriteAllText(output + ".txt",
                    "theme=" + ThemeManager.Current + Environment.NewLine +
                    "lang=" + Loc.CurrentLanguage + Environment.NewLine +
                    "installLabel.text=" + window.InstallLabel.Text + Environment.NewLine +
                    "installLabel.size=" + window.InstallLabel.ActualWidth + "x" + window.InstallLabel.ActualHeight + Environment.NewLine +
                    "installLabel.visibility=" + window.InstallLabel.Visibility + Environment.NewLine +
                    "installButton.enabled=" + window.InstallButton.IsEnabled + Environment.NewLine +
                    "status=" + window.StatusTitle.Text + " / " + window.StatusDetail.Text + Environment.NewLine);
            }
            catch
            {
                // ignored
            }

            window.Close();
            Shutdown(0);
        }

        private static void RunInspect(string path, string outputPath)
        {
            string resultPath = outputPath ?? Path.Combine(Path.GetTempPath(), "android_installer_inspect.json");
            try
            {
                var item = ApkInspector.Inspect(path);
                var payload = new
                {
                    ok = true,
                    file = item.FileName,
                    packageName = item.PackageName,
                    versionName = item.VersionName,
                    versionCode = item.VersionCode,
                    minSdk = item.MinSdk,
                    fromArchive = item.FromArchive,
                    archiveKind = item.ArchiveKind,
                    apkCount = item.ApkPaths.Count,
                    splitNames = item.SplitNames,
                    obbCount = item.ObbFiles.Count,
                    totalSize = item.TotalSize,
                    meta = item.MetaText
                };
                File.WriteAllText(resultPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                try
                {
                    File.WriteAllText(resultPath, JsonSerializer.Serialize(new { ok = false, error = ex.GetType().Name, message = ex.Message }));
                }
                catch
                {
                    // ignored
                }
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            WriteCrashLog(e.Exception, "Dispatcher");
            MessageBox.Show(e.Exception.Message, "安卓安装器 / Android Installer", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }

        private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                WriteCrashLog(exception, "AppDomain");
            }
        }

        private static void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception != null)
            {
                WriteCrashLog(e.Exception, "TaskScheduler");
            }
            e.SetObserved();
        }

        private static void WriteCrashLog(Exception exception, string source)
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AndroidInstaller");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + source + "]" + Environment.NewLine +
                    exception + Environment.NewLine + Environment.NewLine);
            }
            catch
            {
                // ignored
            }
        }
    }
}
