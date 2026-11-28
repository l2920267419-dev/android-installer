using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AndroidInstaller.Dialogs;
using AndroidInstaller.Localization;
using AndroidInstaller.Models;
using AndroidInstaller.Services;
using Microsoft.Win32;

namespace AndroidInstaller
{
    public partial class MainWindow : Window
    {
        private enum UiState
        {
            NoDevice,
            NoApk,
            Ready,
            Inspecting,
            Installing,
            Uninstalling,
            Launching,
            Success,
            Failure,
            Warning
        }

        private readonly AdbService _adb = new AdbService();
        private readonly EmulatorService _emulator;
        private readonly ObservableCollection<DeviceInfo> _devices = new ObservableCollection<DeviceInfo>();
        private readonly ObservableCollection<ApkItem> _items = new ObservableCollection<ApkItem>();

        private DispatcherTimer _pollTimer;
        private DispatcherTimer _hintTimer;

        private bool _suppressSelection;
        private bool _busy;
        private bool _inspecting;
        private bool _refreshing;
        private bool _applyingLanguage;
        private bool _adbReady;
        private bool _allowClose;
        private bool _progressAnimating;
        private bool _emulatorBusy;
        private bool _emulatorStopping;
        private bool _emulatorProgressAnimating;
        private CancellationTokenSource _emulatorCts;
        private string _emulatorMessage = string.Empty;
        private string _emulatorError = string.Empty;

        private string _selectedSerial = string.Empty;
        private string _lastInstalledPackage = string.Empty;
        private int _detailsToken;
        private EngineCenterWindow _engineWindow;

        private UiState _uiState = UiState.NoDevice;
        private string _stateItemName = string.Empty;
        private string _stateDetail = string.Empty;
        private string _stateTitleOverride = string.Empty;
        private int _stateIndex;
        private int _stateTotal;

        public MainWindow()
        {
            InitializeComponent();
            _emulator = new EmulatorService(_adb);

            SettingsStore.Load();
            Width = Math.Min(SettingsStore.Current.WindowWidth, Math.Max(900, SystemParameters.WorkArea.Width - 24));
            Height = Math.Min(SettingsStore.Current.WindowHeight, Math.Max(640, SystemParameters.WorkArea.Height - 24));

            DeviceList.ItemsSource = _devices;
            ApkList.ItemsSource = _items;
            OptAutoRun.IsChecked = SettingsStore.Current.AutoLaunch;

            Title = Loc.T("AppTitle");
            ApplyLanguageChrome();
            SetState(UiState.NoDevice);
            RenderEmulatorUi();
            UpdateFooter();
            UpdateControls();

            // App.xaml's merged dictionaries are materialized lazily. Re-apply
            // here so a dark theme saved from the previous session is not
            // silently replaced by the light dictionary during startup.
            ThemeManager.Apply(SettingsStore.Current.Theme);
        }

        private DeviceInfo SelectedDevice => DeviceList.SelectedItem as DeviceInfo;

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            NativeTheme.ApplyTitleBar(this, ThemeManager.Current == "dark");

            if (!_adb.Available)
            {
                AppendLog("adb.exe not found");
                SetState(UiState.Failure, Loc.T("AdbMissingHint"), null, Loc.T("AdbMissing"));
                UpdateFooter();
                UpdateControls();
                return;
            }

            AppendLog("Android Installer 2.1.0");
            AppendLog("adb: " + _adb.AdbPath);

            try
            {
                await _adb.DetectVersionAsync();
                _adbReady = true;
                AppendLog("adb version: " + (string.IsNullOrEmpty(_adb.Version) ? "unknown" : _adb.Version));
                await _adb.StartServerAsync();
            }
            catch (Exception ex)
            {
                AppendLog("adb init: " + ex.Message);
            }

            UpdateFooter();
            await RefreshDevicesAsync(true);
            RenderEmulatorUi();
            StartPolling();
        }

        private void StartPolling()
        {
            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _pollTimer.Tick += async (s, e) =>
            {
                if (!_busy && !_inspecting) await RefreshDevicesAsync(false);
            };
            _pollTimer.Start();
        }

        // ---------------------------------------------------------------- devices

        private static string DeviceSignature(IEnumerable<DeviceInfo> devices)
        {
            return string.Join("|", devices.Select(d => d.Serial + ":" + d.State + ":" + d.Model + ":" + d.IsBuiltInEmulator));
        }

        private async Task RefreshDevicesAsync(bool userInitiated)
        {
            if (!_adbReady || _busy || _inspecting || _refreshing) return;
            _refreshing = true;

            try
            {
                var devices = await _adb.GetDevicesAsync();
                if (devices == null) devices = new List<DeviceInfo>();

                // Mark the app-owned emulator before the collection is (re)built,
                // otherwise the item template would briefly show every emulator
                // as the built-in one.
                _emulator.RefreshFromDevices(devices);

                var newSignature = DeviceSignature(devices);
                var oldSignature = DeviceSignature(_devices);
                var keepSerial = SelectedDevice?.Serial ?? _selectedSerial;

                if (newSignature != oldSignature)
                {
                    _suppressSelection = true;
                    _devices.Clear();
                    foreach (var device in devices) _devices.Add(device);
                    _suppressSelection = false;
                }

                DeviceEmpty.Visibility = _devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                var target = _devices.FirstOrDefault(d => d.Serial == keepSerial)
                             ?? _devices.FirstOrDefault(d => d.IsReady)
                             ?? _devices.FirstOrDefault();

                if (target == null)
                {
                    _selectedSerial = string.Empty;
                    _suppressSelection = true;
                    DeviceList.SelectedItem = null;
                    _suppressSelection = false;
                    DeviceInfoBody.Visibility = Visibility.Collapsed;
                    DeviceInfoEmpty.Visibility = Visibility.Visible;
                    DeviceNotice.Visibility = Visibility.Collapsed;
                    if (_uiState == UiState.NoDevice || _uiState == UiState.NoApk || _uiState == UiState.Ready || _uiState == UiState.Inspecting)
                        ApplyIdleState();
                }
                else if (!ReferenceEquals(DeviceList.SelectedItem, target))
                {
                    _suppressSelection = true;
                    DeviceList.SelectedItem = target;
                    _suppressSelection = false;
                    _selectedSerial = target.Serial;
                    await OnDeviceSelectedAsync();
                }
                else if (newSignature != oldSignature)
                {
                    await OnDeviceSelectedAsync();
                }
                else
                {
                    UpdateDeviceNotice(target);
                }

                RenderEmulatorUi();
                UpdateFooter();
            }
            catch (Exception ex)
            {
                AppendLog("devices: " + ex.Message);
            }
            finally
            {
                _refreshing = false;
            }

            if (userInitiated) UpdateControls();
        }

        private void DeviceIssueCard(bool visible, DeviceInfo device)
        {
            if (!visible || device == null)
            {
                DeviceNotice.Visibility = Visibility.Collapsed;
                return;
            }
            DeviceNotice.Visibility = Visibility.Visible;
        }

        private void UpdateDeviceNotice(DeviceInfo device)
        {
            if (device == null || device.IsReady)
            {
                DeviceNotice.Visibility = Visibility.Collapsed;
                return;
            }

            string key = device.State == "unauthorized"
                ? "NoticeUnauthorized"
                : device.State == "offline"
                    ? "NoticeOffline"
                    : "NoticeUnavailable";
            DeviceNoticeText.Text = Loc.T(key);
            DeviceNotice.Visibility = Visibility.Visible;
        }

        private async Task OnDeviceSelectedAsync()
        {
            var device = SelectedDevice;
            if (device == null)
            {
                _selectedSerial = string.Empty;
                DeviceInfoEmpty.Visibility = Visibility.Visible;
                DeviceInfoBody.Visibility = Visibility.Collapsed;
                DeviceNotice.Visibility = Visibility.Collapsed;
                ApplyIdleState();
                UpdateControls();
                return;
            }

            _selectedSerial = device.Serial;
            UpdateDeviceNotice(device);

            if (!device.IsReady)
            {
                DeviceInfoEmpty.Visibility = Visibility.Visible;
                DeviceInfoBody.Visibility = Visibility.Collapsed;
                ApplyIdleState();
                UpdateControls();
                return;
            }

            DeviceInfoEmpty.Visibility = Visibility.Collapsed;
            DeviceInfoBody.Visibility = Visibility.Visible;
            InfoModelValue.Text = string.IsNullOrEmpty(device.DetailModel) ? device.Title : device.DetailModel;
            InfoSystemValue.Text = string.IsNullOrEmpty(device.DetailSystem) ? "—" : device.DetailSystem;
            InfoArchValue.Text = string.IsNullOrEmpty(device.DetailArch) ? "—" : device.DetailArch;
            InfoSerialValue.Text = string.IsNullOrEmpty(device.DetailSerial) ? device.Serial : device.DetailSerial;
            InfoStorageValue.Text = string.IsNullOrEmpty(device.DetailStorage) ? "—" : device.DetailStorage;

            await LoadDeviceDetailsAsync(device);

            ApplyIdleState();
            UpdateControls();
        }

        private async Task LoadDeviceDetailsAsync(DeviceInfo device)
        {
            int token = ++_detailsToken;
            var filled = await _adb.FillDetailsAsync(device);
            if (token != _detailsToken) return;
            if (SelectedDevice == null || SelectedDevice.Serial != device.Serial) return;

            InfoModelValue.Text = string.IsNullOrEmpty(filled.DetailModel) ? "—" : filled.DetailModel;
            InfoSystemValue.Text = string.IsNullOrEmpty(filled.DetailSystem) ? "—" : filled.DetailSystem;
            InfoArchValue.Text = string.IsNullOrEmpty(filled.DetailArch) ? "—" : filled.DetailArch;
            InfoSerialValue.Text = string.IsNullOrEmpty(filled.DetailSerial) ? filled.Serial : filled.DetailSerial;
            InfoStorageValue.Text = string.IsNullOrEmpty(filled.DetailStorage) ? "—" : filled.DetailStorage;
        }

        private async void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            _selectedSerial = SelectedDevice?.Serial ?? string.Empty;
            await OnDeviceSelectedAsync();
        }

        private async void RefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            await RefreshDevicesAsync(true);
            AppendLog("devices refreshed");
        }

        private async void Wireless_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WirelessWindow(_adb) { Owner = this };
            var result = dialog.ShowDialog();
            if (result == true)
            {
                await RefreshDevicesAsync(true);
            }
        }

        private void UpdateFooter()
        {
            FooterAdb.Text = Loc.F("AdbVersionText", string.IsNullOrEmpty(_adb.Version) ? "—" : _adb.Version);
            FooterDevices.Text = _devices.Count + " " + Loc.T("FooterDevice");
            var anyReady = _devices.Any(d => d.IsReady);
            FooterDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, anyReady ? "TextPrimary" : "TextTertiary");
        }

        // ---------------------------------------------------------------- packages

        // Used by the --shot diagnostic mode to render the package list.
        internal async Task AddFilesForDiagnosticsAsync(string path)
        {
            if (File.Exists(path) && ApkInspector.IsSupported(path))
                await AddFilesAsync(new[] { path });
        }

        internal Task AddFilesFromExternalAsync(IEnumerable<string> paths)
        {
            return AddFilesAsync(paths);
        }

        internal void ActivateFromExternal()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Show();
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private async Task AddFilesAsync(IEnumerable<string> paths)
        {
            if (_busy || _inspecting) return;

            var all = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var supported = new List<string>();
            var invalid = new List<string>();

            foreach (var path in all)
            {
                if (File.Exists(path) && ApkInspector.IsSupported(path)) supported.Add(path);
                else invalid.Add(path);
            }

            foreach (var path in invalid)
            {
                AppendLog(Loc.F("InvalidFiles", Path.GetFileName(path)));
            }

            if (supported.Count == 0)
            {
                if (invalid.Count > 0) SetState(UiState.Failure, Loc.T("NoSupportedFile"));
                return;
            }

            _inspecting = true;
            UpdateControls();
            SetState(UiState.Inspecting);

            var errors = new List<string>();
            foreach (var path in supported)
            {
                try
                {
                    var item = await ApkInspector.InspectAsync(path);
                    MergeOrAdd(item);
                    AppendLog("[package] " + item.MetaText);
                }
                catch (Exception ex)
                {
                    var reason = ex is InvalidDataException ? Loc.T("ParseFailed") : ex.Message;
                    var message = Loc.F("InspectFailed", Path.GetFileName(path), reason);
                    errors.Add(message);
                    AppendLog(message);
                }
            }

            _inspecting = false;
            UpdateControls();

            if (errors.Count > 0) SetState(UiState.Failure, string.Join("   ", errors));
            else ApplyIdleState();

            RefreshPackageChrome();
        }

        private void MergeOrAdd(ApkItem item)
        {
            if (item.FromArchive)
            {
                _items.Add(item);
                RefreshPackageChrome();
                return;
            }

            var existing = _items.FirstOrDefault(i => !i.FromArchive
                                                      && string.Equals(i.PackageName, item.PackageName, StringComparison.Ordinal)
                                                      && i.VersionCode == item.VersionCode);

            if (existing == null)
            {
                _items.Add(item);
                RefreshPackageChrome();
                return;
            }

            if (item.HasBase && existing.HasBase)
            {
                AppendLog(Loc.F("DuplicateFile", item.Title));
                ApkInspector.Cleanup(item);
                return;
            }

            bool duplicateSplit = false;
            foreach (var apk in item.ApkPaths)
            {
                if (existing.ApkPaths.Contains(apk, StringComparer.OrdinalIgnoreCase))
                {
                    duplicateSplit = true;
                    continue;
                }
                existing.AddPart(apk, item.SplitNameByPath.TryGetValue(apk, out var split) ? split : null);
            }

            foreach (var split in item.SplitNames)
            {
                if (!existing.SplitNames.Contains(split, StringComparer.OrdinalIgnoreCase)) existing.SplitNames.Add(split);
            }

            existing.HasBase = existing.HasBase || item.HasBase;
            existing.TotalSize += item.TotalSize;
            ApkInspector.Cleanup(item);
            ApkList.Items.Refresh();
            RefreshPackageChrome();

            if (duplicateSplit) AppendLog(Loc.F("DuplicateFile", item.Title));
        }

        private void RefreshPackageChrome()
        {
            bool hasItems = _items.Count > 0;
            ApkList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            ClearApkButton.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            DropZone.Height = hasItems ? 74 : 94;
            UpdateControls();
        }

        private async void DropZone_Click(object sender, MouseButtonEventArgs e)
        {
            if (_busy || _inspecting) return;
            var dialog = new OpenFileDialog
            {
                Multiselect = true,
                Title = Loc.T("SelectFileTitle"),
                Filter = Loc.T("FileFilter"),
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) == true)
            {
                await AddFilesAsync(dialog.FileNames);
            }
        }

        private void RemoveApk_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _inspecting) return;
            var button = sender as FrameworkElement;
            var item = button?.Tag as ApkItem;
            if (item == null) return;
            _items.Remove(item);
            ApkInspector.Cleanup(item);
            _lastInstalledPackage = string.Empty;
            RefreshPackageChrome();
            ApplyIdleState();
        }

        private void ClearApk_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _inspecting) return;
            foreach (var item in _items.ToList()) ApkInspector.Cleanup(item);
            _items.Clear();
            _lastInstalledPackage = string.Empty;
            RefreshPackageChrome();
            ApplyIdleState();
        }

        // ---------------------------------------------------------------- drag/drop

        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            if (_busy || _inspecting) return;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                SetDropHighlight(true);
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (_busy || _inspecting) return;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_DragLeave(object sender, DragEventArgs e)
        {
            SetDropHighlight(false);
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            SetDropHighlight(false);
            if (_busy || _inspecting) return;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0)
            {
                await AddFilesAsync(files);
            }
        }

        private void SetDropHighlight(bool active)
        {
            if (DropNormal == null) return;
            DropNormal.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            DropOverlay.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- install

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _inspecting) return;

            var device = SelectedDevice;
            if (device == null || !device.IsReady)
            {
                SetState(UiState.NoDevice);
                return;
            }
            if (_items.Count == 0)
            {
                SetState(UiState.NoApk);
                return;
            }

            _busy = true;
            _lastInstalledPackage = string.Empty;
            bool autoRun = OptAutoRun.IsChecked == true;
            UpdateControls();

            // Device specs are needed to choose the correct split APKs from a bundle.
            if (string.IsNullOrEmpty(device.DetailArch) || device.Abis.Count == 0 || device.Density <= 0)
            {
                try
                {
                    await _adb.FillDetailsAsync(device);
                    InfoModelValue.Text = string.IsNullOrEmpty(device.DetailModel) ? "—" : device.DetailModel;
                    InfoSystemValue.Text = string.IsNullOrEmpty(device.DetailSystem) ? "—" : device.DetailSystem;
                    InfoArchValue.Text = string.IsNullOrEmpty(device.DetailArch) ? "—" : device.DetailArch;
                    InfoSerialValue.Text = string.IsNullOrEmpty(device.DetailSerial) ? device.Serial : device.DetailSerial;
                    InfoStorageValue.Text = string.IsNullOrEmpty(device.DetailStorage) ? "—" : device.DetailStorage;
                }
                catch
                {
                    // The installer still works for plain APKs if details cannot be read.
                }
            }

            var options = new InstallOptions
            {
                Replace = OptReplace.IsChecked == true,
                Downgrade = OptDowngrade.IsChecked == true,
                Grant = OptGrant.IsChecked == true,
                TestOnly = OptTest.IsChecked == true
            };

            int total = _items.Count;
            bool failed = false;
            bool warned = false;
            string warningText = string.Empty;

            AppendLog("────────────────────────────────────────");
            AppendLog("ADB " + (string.IsNullOrEmpty(_adb.Version) ? "—" : _adb.Version)
                       + "   ·   " + total + " " + Loc.T("FooterDevice"));

            try
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    var item = _items[i];

                    if (!item.HasBase)
                    {
                        AppendLog(Loc.T("MissingBase"));
                        SetState(UiState.Failure, Loc.T("MissingBase"));
                        failed = true;
                        break;
                    }

                    bool ok = await InstallOneAsync(device, item, options, i + 1, total);
                    if (!ok)
                    {
                        failed = true;
                        break;
                    }

                    _lastInstalledPackage = item.PackageName;

                    if (item.ObbFiles.Count > 0)
                    {
                        _stateIndex = i + 1;
                        _stateTotal = total;
                        SetState(UiState.Installing, null, Loc.T("StatusPushObb"));
                        foreach (var obb in item.ObbFiles)
                        {
                            AppendLog("> adb push " + obb.FileName);
                            var push = await _adb.PushObbAsync(device, obb, AppendLogFromWorker);
                            if (push.Success)
                            {
                                AppendLog(Loc.F("ObbPushed", obb.FileName));
                            }
                            else
                            {
                                warned = true;
                                warningText = Loc.F("ObbPushFailed", obb.FileName);
                                AppendLog(warningText);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog(ex.ToString());
                SetState(UiState.Failure, ex.Message);
                failed = true;
            }
            finally
            {
                _busy = false;
                UpdateControls();
            }

            if (!failed)
            {
                bool launched = true;
                if (autoRun && !string.IsNullOrEmpty(_lastInstalledPackage))
                {
                    _busy = true;
                    UpdateControls();
                    SetState(UiState.Launching, null, _lastInstalledPackage);
                    launched = await LaunchLastAppAsync();
                    _busy = false;
                    UpdateControls();
                }

                if (launched)
                {
                    if (warned) SetState(UiState.Warning, warningText);
                    else SetState(UiState.Success);
                }
            }
        }

        private async Task<bool> InstallOneAsync(DeviceInfo device, ApkItem item, InstallOptions options, int index, int total)
        {
            _stateIndex = index;
            _stateTotal = total;
            SetState(UiState.Installing, null, item.Title);

            var selection = SplitSelector.Select(item, device);
            if (selection.Paths.Count == 0)
            {
                SetState(UiState.Failure, Loc.T("MissingBase"));
                return false;
            }

            AppendLog("────────────────────────────────────────");
            AppendLog("> adb " + (selection.Paths.Count > 1 ? "install-multiple" : "install")
                       + "  " + (string.IsNullOrEmpty(item.PackageName) ? item.Title : item.PackageName));

            if (selection.Total > 1)
                AppendLog(Loc.F("SplitSelected", selection.Summary));

            var result = await _adb.InstallAsync(device, item, options, AppendLogFromWorker, selection.Paths);

            if (AdbService.IsInstallSuccess(result))
            {
                AppendLog("Success");
                return true;
            }

            string code = AdbService.ExtractErrorCode(result.Output);
            string advice = InstallErrors.Describe(code);

            if (result.TimedOut) advice = Loc.T("ErrTimeout");
            else if (string.IsNullOrEmpty(code))
            {
                var raw = result.Output ?? string.Empty;
                if (raw.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0) advice = Loc.T("ErrUnauthorized");
                else if (raw.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0 || raw.IndexOf("no devices", StringComparison.OrdinalIgnoreCase) >= 0)
                    advice = Loc.T("ErrNoDevice");
            }

            if (code == "INSTALL_FAILED_UPDATE_INCOMPATIBLE" && !string.IsNullOrEmpty(item.PackageName))
            {
                var choice = AppDialog.Show(this,
                    Loc.T("ConflictTitle"),
                    Loc.F("ConflictMsg", item.PackageName),
                    Loc.T("UninstallRetry"),
                    Loc.T("Cancel"));

                if (choice == 0)
                {
                    SetState(UiState.Uninstalling, null, item.Title);
                    AppendLog("> adb uninstall " + item.PackageName);
                    var uninstall = await _adb.UninstallAsync(device, item.PackageName, AppendLogFromWorker);
                    bool uninstalled = uninstall.Success
                                       || (uninstall.Output ?? string.Empty).IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (uninstalled)
                    {
                        AppendLog(Loc.T("UninstallSuccess"));
                        SetState(UiState.Installing, null, item.Title);
                        result = await _adb.InstallAsync(device, item, options, AppendLogFromWorker, selection.Paths);
                        if (AdbService.IsInstallSuccess(result))
                        {
                            AppendLog("Success");
                            return true;
                        }
                        code = AdbService.ExtractErrorCode(result.Output);
                        advice = InstallErrors.Describe(code);
                    }
                    else
                    {
                        advice = Loc.F("UninstallFailed", (uninstall.Output ?? string.Empty).Trim());
                        AppendLog(advice);
                        SetState(UiState.Failure, advice);
                        return false;
                    }
                }
            }

            AppendLog(advice);
            SetState(UiState.Failure, advice);
            return false;
        }

        private void OpenApp_Click(object sender, RoutedEventArgs e)
        {
            _ = LaunchLastAppAsync();
        }

        private async Task<bool> LaunchLastAppAsync()
        {
            var device = SelectedDevice;
            if (device == null || !device.IsReady || string.IsNullOrEmpty(_lastInstalledPackage)) return false;

            AppendLog("> adb shell monkey -p " + _lastInstalledPackage);
            var result = await _adb.LaunchAppAsync(device, _lastInstalledPackage);
            if (!result.Success)
            {
                var message = Loc.F("OpenAppFailed", (result.Output ?? string.Empty).Trim());
                AppendLog(message);
                SetState(UiState.Warning, message);
                return false;
            }

            AppendLog("launched " + _lastInstalledPackage);
            return true;
        }

        // ---------------------------------------------------------------- status / controls

        private void SetState(UiState state, string detail = null, string item = null, string title = null)
        {
            _uiState = state;
            _stateDetail = detail ?? string.Empty;
            _stateTitleOverride = title ?? string.Empty;
            if (item != null) _stateItemName = item;
            RenderStatus();
            UpdateControls();
        }

        private void RenderStatus()
        {
            string title;
            string detail;

            switch (_uiState)
            {
                case UiState.NoDevice:
                    title = Loc.T("WaitDevice");
                    detail = Loc.T("WaitDeviceHint");
                    break;
                case UiState.NoApk:
                    title = Loc.T("Ready");
                    detail = Loc.T("NoApkHint");
                    break;
                case UiState.Ready:
                    title = Loc.T("Ready");
                    detail = Loc.T("ReadyHint");
                    break;
                case UiState.Inspecting:
                    title = Loc.T("Inspecting");
                    detail = Loc.T("InspectingHint");
                    break;
                case UiState.Installing:
                    title = Loc.F("InstallProgress", _stateIndex, _stateTotal);
                    detail = string.IsNullOrEmpty(_stateItemName) ? Loc.T("Installing") : _stateItemName;
                    break;
                case UiState.Uninstalling:
                    title = Loc.T("StatusUninstall");
                    detail = _stateItemName;
                    break;
                case UiState.Launching:
                    title = Loc.T("StatusLaunching");
                    detail = _stateItemName;
                    break;
                case UiState.Success:
                    title = Loc.T("InstallSuccess");
                    detail = Loc.F("InstallSuccessHint",
                        string.IsNullOrEmpty(_lastInstalledPackage) ? _stateItemName : _lastInstalledPackage);
                    break;
                case UiState.Warning:
                    title = Loc.T("InstallPartial");
                    detail = _stateDetail;
                    break;
                case UiState.Failure:
                    title = Loc.T("InstallFailure");
                    detail = _stateDetail;
                    break;
                default:
                    title = string.Empty;
                    detail = string.Empty;
                    break;
            }

            if (!string.IsNullOrEmpty(_stateTitleOverride)) title = _stateTitleOverride;

            StatusTitle.Text = title;
            StatusDetail.Text = detail;
            StatusDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateControls()
        {
            bool idle = !_busy && !_inspecting;
            bool ready = SelectedDevice != null && SelectedDevice.IsReady;

            InstallButton.IsEnabled = idle && !_emulatorBusy && ready && _items.Count > 0;
            InstallLabel.Text = _busy
                ? Loc.T("Installing")
                : (OptAutoRun.IsChecked == true ? Loc.T("InstallRun") : Loc.T("Install"));
            DeviceList.IsEnabled = idle && !_emulatorBusy;
            EmuButton.IsEnabled = idle && !_emulatorBusy;

            bool hasItems = _items.Count > 0;
            ApkList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            ClearApkButton.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;

            OpenAppButton.Visibility = idle && ready && !string.IsNullOrEmpty(_lastInstalledPackage)
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (_busy)
            {
                ProgressTrack.Visibility = Visibility.Visible;
                StartProgressAnimation();
            }
            else
            {
                ProgressTrack.Visibility = Visibility.Collapsed;
                StopProgressAnimation();
            }

            if (_emulatorBusy)
            {
                EmuProgressTrack.Visibility = Visibility.Visible;
                StartEmulatorProgressAnimation();
            }
            else
            {
                EmuProgressTrack.Visibility = Visibility.Collapsed;
                StopEmulatorProgressAnimation();
            }
        }

        private void StartEmulatorProgressAnimation()
        {
            if (_emulatorProgressAnimating) return;
            _emulatorProgressAnimating = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_emulatorBusy)
                {
                    _emulatorProgressAnimating = false;
                    return;
                }
                double width = EmuProgressTrack.ActualWidth;
                if (width < 120) width = 600;
                var animation = new DoubleAnimation(-100, width + 12, new Duration(TimeSpan.FromSeconds(1.35)))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                EmuProgressTransform.BeginAnimation(TranslateTransform.XProperty, animation);
            }));
        }

        private void StopEmulatorProgressAnimation()
        {
            if (!_emulatorProgressAnimating) return;
            _emulatorProgressAnimating = false;
            EmuProgressTransform.BeginAnimation(TranslateTransform.XProperty, null);
        }

        // ---------------------------------------------------------------- emulator

        private static bool IsEmulatorDevice(DeviceInfo device)
        {
            return device != null && device.IsBuiltInEmulator;
        }

        private bool IsEmulatorRunning()
        {
            return _emulator.IsRunning;
        }

        private DeviceInfo CurrentEmulatorDevice()
        {
            return _devices.FirstOrDefault(d => IsEmulatorDevice(d) && d.IsReady)
                   ?? _devices.FirstOrDefault(IsEmulatorDevice);
        }

        private async void Emulator_Click(object sender, RoutedEventArgs e)
        {
            if (_emulatorBusy || _busy) return;

            if (IsEmulatorRunning())
            {
                await StopEmulatorAsync();
            }
            else
            {
                await StartEmulatorAsync();
            }
        }

        private void EngineCenter_Click(object sender, RoutedEventArgs e)
        {
            if (_engineWindow != null)
            {
                _engineWindow.Activate();
                return;
            }

            _engineWindow = new EngineCenterWindow(_emulator, _adb) { Owner = this };
            _engineWindow.Closed += async (_, __) =>
            {
                _engineWindow = null;
                await RefreshDevicesAsync(true);
            };
            _engineWindow.Show();
            _engineWindow.Activate();
        }

        private async Task StartEmulatorAsync()
        {
            if (_emulatorBusy || _busy) return;

            if (!_adb.Available)
            {
                _emulatorError = Loc.T("AdbMissingHint");
                RenderEmulatorUi();
                return;
            }

            _emulatorBusy = true;
            _emulatorStopping = false;
            _emulatorError = string.Empty;
            _emulatorMessage = Loc.T("EmulatorStartingDetail");
            RenderEmulatorUi();
            UpdateControls();

            AppendLog("────────────────────────────────────────");
            AppendLog("emulator: " + _emulator.DataRoot);

            _emulatorCts = new CancellationTokenSource();
            var cts = _emulatorCts;
            var progress = new Progress<EmulatorProgress>(OnEmulatorProgress);
            bool setupCompleted = false;

            try
            {
                await _emulator.EnsureReadyAsync(progress, AppendLogFromWorker, cts.Token);
                setupCompleted = true;
                await _emulator.StartAsync(progress, AppendLogFromWorker, cts.Token);

                _emulatorMessage = Loc.T("EmulatorProgressReady");
                AppendLog("emulator ready: " + _emulator.Serial);

                await RefreshDevicesAsync(true);
                var emulator = CurrentEmulatorDevice();
                if (emulator != null)
                {
                    _suppressSelection = true;
                    DeviceList.SelectedItem = emulator;
                    _suppressSelection = false;
                    _selectedSerial = emulator.Serial;
                    await OnDeviceSelectedAsync();
                }
            }
            catch (OperationCanceledException)
            {
                AppendLog("emulator setup canceled");
                _emulatorMessage = string.Empty;
            }
            catch (Exception ex)
            {
                AppendLog(ex.ToString());
                var reason = ex is TimeoutException ? Loc.T("EmulatorTimeout") : ex.Message;
                _emulatorError = Loc.F(
                    setupCompleted ? "EmulatorStartFailed" : "EmulatorInitFailed",
                    reason);
                _emulatorMessage = string.Empty;
            }
            finally
            {
                _emulatorBusy = false;
                try { cts.Dispose(); } catch { }
                if (ReferenceEquals(_emulatorCts, cts)) _emulatorCts = null;

                if (!_allowClose)
                {
                    RenderEmulatorUi();
                    UpdateControls();
                }
            }
        }

        private async Task StopEmulatorAsync()
        {
            if (_emulatorBusy || _busy) return;

            _emulatorBusy = true;
            _emulatorStopping = true;
            _emulatorError = string.Empty;
            _emulatorMessage = Loc.T("EmulatorStoppingDetail");
            RenderEmulatorUi();
            UpdateControls();

            try
            {
                await _emulator.StopAsync(AppendLogFromWorker);
                _emulatorMessage = string.Empty;
                await RefreshDevicesAsync(true);
            }
            catch (Exception ex)
            {
                AppendLog(ex.ToString());
                _emulatorError = Loc.F("EmulatorStopFailed", ex.Message);
            }
            finally
            {
                _emulatorBusy = false;
                _emulatorStopping = false;
                if (!_allowClose)
                {
                    RenderEmulatorUi();
                    UpdateControls();
                }
            }
        }

        private void OnEmulatorProgress(EmulatorProgress progress)
        {
            if (progress == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnEmulatorProgress(progress)));
                return;
            }
            if (!_emulatorBusy) return;

            _emulatorMessage = progress.Message;
            RenderEmulatorUi();
        }

        private void RenderEmulatorUi()
        {
            if (EmuStatusTitle == null) return;

            bool running = IsEmulatorRunning();
            bool ready = _emulator.IsProvisioned;
            bool primaryAction = false;

            if (_emulatorBusy)
            {
                if (_emulatorStopping)
                {
                    EmuStatusPill.Text = Loc.T("EmulatorStatusStopping");
                    EmuStatusTitle.Text = Loc.T("EmulatorStatusStoppingTitle");
                    EmuStatusDetail.Text = string.IsNullOrEmpty(_emulatorMessage)
                        ? Loc.T("EmulatorStoppingDetail")
                        : _emulatorMessage;
                    EmuButton.Content = Loc.T("EmulatorStopping");
                }
                else
                {
                    EmuStatusPill.Text = Loc.T("EmulatorStatusStarting");
                    EmuStatusTitle.Text = Loc.T("EmulatorStatusStartingTitle");
                    EmuStatusDetail.Text = string.IsNullOrEmpty(_emulatorMessage)
                        ? Loc.T("EmulatorStartingDetail")
                        : _emulatorMessage;
                    EmuButton.Content = Loc.T("EmulatorStarting");
                }
            }
            else if (!string.IsNullOrEmpty(_emulatorError))
            {
                EmuStatusPill.Text = Loc.T("EmulatorStatusError");
                EmuStatusTitle.Text = Loc.T("EmulatorStatusErrorTitle");
                EmuStatusDetail.Text = _emulatorError;
                EmuButton.Content = Loc.T("EmulatorRetry");
                primaryAction = true;
            }
            else if (running)
            {
                var device = CurrentEmulatorDevice();
                var serial = device?.Serial ?? _emulator.Serial;
                var system = device != null && !string.IsNullOrEmpty(device.DetailSystem)
                    ? device.DetailSystem
                    : "Android";
                EmuStatusPill.Text = Loc.T("EmulatorStatusRunning");
                EmuStatusTitle.Text = Loc.T("EmulatorStatusRunningTitle");
                EmuStatusDetail.Text = Loc.F("EmulatorRunningDetail", serial, system);
                EmuButton.Content = Loc.T("EmulatorStop");
            }
            else if (ready)
            {
                EmuStatusPill.Text = Loc.T("EmulatorStatusReady");
                EmuStatusTitle.Text = Loc.T("EmulatorStatusReadyTitle");
                EmuStatusDetail.Text = Loc.T("EmulatorReadyDetail");
                EmuButton.Content = Loc.T("EmulatorStart");
                primaryAction = true;
            }
            else
            {
                EmuStatusPill.Text = Loc.T("EmulatorStatusNotReady");
                EmuStatusTitle.Text = Loc.T("EmulatorStatusNotReadyTitle");
                EmuStatusDetail.Text = Loc.T("EmulatorFirstRunDetail");
                EmuButton.Content = Loc.T("EmulatorInstallStart");
                primaryAction = true;
            }

            EmuStatusPill.SetResourceReference(
                TextBlock.ForegroundProperty,
                running || (ready && string.IsNullOrEmpty(_emulatorError)) ? "TextPrimary" : "TextSecondary");

            var buttonStyle = (Style)TryFindResource(primaryAction ? "PrimaryButton" : "GhostButton");
            if (buttonStyle != null) EmuButton.Style = buttonStyle;

            if (NoDeviceTitle != null && NoDeviceHintText != null)
            {
                if (_emulatorBusy)
                {
                    NoDeviceTitle.Text = Loc.T(_emulatorStopping ? "NoDeviceStoppingTitle" : "NoDeviceStartingTitle");
                    NoDeviceHintText.Text = Loc.T(_emulatorStopping ? "NoDeviceStoppingHint" : "NoDeviceStartingHint");
                }
                else if (ready && string.IsNullOrEmpty(_emulatorError) && !running)
                {
                    NoDeviceTitle.Text = Loc.T("NoDeviceReadyTitle");
                    NoDeviceHintText.Text = Loc.T("NoDeviceReadyHint");
                }
                else
                {
                    NoDeviceTitle.Text = Loc.T("NoDevice");
                    NoDeviceHintText.Text = Loc.T("NoDeviceHint");
                }
            }
        }

        private void OptAutoRun_Changed(object sender, RoutedEventArgs e)
        {
            SettingsStore.Current.AutoLaunch = OptAutoRun.IsChecked == true;
            SettingsStore.Save();
            UpdateControls();
        }

        private void StartProgressAnimation()
        {
            if (_progressAnimating) return;
            _progressAnimating = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_busy)
                {
                    _progressAnimating = false;
                    return;
                }
                double width = ProgressTrack.ActualWidth;
                if (width < 120) width = 600;
                var animation = new DoubleAnimation(-100, width + 12, new Duration(TimeSpan.FromSeconds(1.35)))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                ProgressTransform.BeginAnimation(TranslateTransform.XProperty, animation);
            }));
        }

        private void StopProgressAnimation()
        {
            if (!_progressAnimating) return;
            _progressAnimating = false;
            ProgressTransform.BeginAnimation(TranslateTransform.XProperty, null);
        }

        private void ApplyIdleState()
        {
            if (_busy || _inspecting) return;

            var device = SelectedDevice;
            if (device == null || !device.IsReady) SetState(UiState.NoDevice);
            else if (_items.Count == 0) SetState(UiState.NoApk);
            else SetState(UiState.Ready);
        }

        // ---------------------------------------------------------------- language / theme

        private void ApplyLanguageChrome()
        {
            _applyingLanguage = true;
            LangZh.IsChecked = Loc.CurrentLanguage == "zh";
            LangEn.IsChecked = Loc.CurrentLanguage == "en";
            _applyingLanguage = false;

            Title = Loc.T("AppTitle");
            FontFamily = new FontFamily(Loc.CurrentLanguage == "en" ? "Segoe UI" : "Microsoft YaHei UI");
            HelpButton.ToolTip = Loc.T("HelpTitle");
            BuildInlineHelp();
            UpdateThemeChrome();
        }

        private void BuildInlineHelp()
        {
            if (InlineHelpPanel == null) return;
            InlineHelpPanel.Children.Clear();

            AddInlineHelpText(Loc.T("AllTipsTitle"), 12.5, FontWeights.SemiBold, 0, 8, false);
            AddInlineHelpText(Loc.T("HelpIntro"), 11.5, FontWeights.Normal, 0, 10, true);
            AddInlineHelpSection("HelpSec1", new[] { "Help1", "Help2", "Help3" });
            AddInlineHelpSection("HelpSec2", new[] { "Help4", "Help5", "Help6" });
            AddInlineHelpSection("HelpSec5", new[] { "Help14", "Help15", "Help16" });
            AddInlineHelpSection("HelpSec3", new[] { "Help7", "Help8", "Help9" });
            AddInlineHelpSection("HelpSec4", new[] { "Help10", "Help11", "Help12", "Help13" });
        }

        private void AddInlineHelpSection(string titleKey, string[] bodyKeys)
        {
            AddInlineHelpText(Loc.T(titleKey), 12, FontWeights.SemiBold, 14, 4, false);
            foreach (var key in bodyKeys)
            {
                AddInlineHelpText(Loc.T(key), 11.2, FontWeights.Normal, 0, 5, true);
            }
        }

        private void AddInlineHelpText(string text, double fontSize, FontWeight weight, double topMargin, double bottomMargin, bool secondary)
        {
            var block = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = fontSize,
                FontWeight = weight,
                LineHeight = 17.5,
                Margin = new Thickness(0, topMargin, 0, bottomMargin)
            };
            block.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondary" : "TextPrimary");
            InlineHelpPanel.Children.Add(block);
        }

        private void UpdateThemeChrome()
        {
            bool dark = ThemeManager.Current == "dark";
            ThemeIcon.Data = Geometry.Parse(dark
                ? "M12 4 L12 6 M12 18 L12 20 M4 12 L6 12 M18 12 L20 12 M6.4 6.4 L7.8 7.8 M16.2 16.2 L17.6 17.6 M17.6 6.4 L16.2 7.8 M7.8 16.2 L6.4 17.6 M12 8 A4 4 0 1 0 12 16 A4 4 0 0 0 12 8 Z"
                : "M21 12.79 A9 9 0 1 1 11.21 3 A7 7 0 0 0 21 12.79 Z");
            ThemeButton.ToolTip = Loc.T(dark ? "ThemeToLight" : "ThemeToDark");
        }

        private void LangZh_Checked(object sender, RoutedEventArgs e)
        {
            if (_applyingLanguage) return;
            SwitchLanguage("zh");
        }

        private void LangEn_Checked(object sender, RoutedEventArgs e)
        {
            if (_applyingLanguage) return;
            SwitchLanguage("en");
        }

        private void SwitchLanguage(string language)
        {
            Loc.SetLanguage(language);
            SettingsStore.Current.Language = Loc.CurrentLanguage;
            SettingsStore.Save();

            ApplyLanguageChrome();
            DeviceList.Items.Refresh();
            ApkList.Items.Refresh();
            RenderStatus();
            RenderEmulatorUi();
            UpdateControls();
            UpdateFooter();
        }

        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            var next = ThemeManager.Current == "dark" ? "light" : "dark";
            ThemeManager.Apply(next);
            SettingsStore.Current.Theme = next;
            SettingsStore.Save();
            UpdateThemeChrome();
        }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new HelpWindow { Owner = this };
            dialog.ShowDialog();
        }

        // ---------------------------------------------------------------- log

        private void AppendLog(string line)
        {
            if (LogBox == null || string.IsNullOrEmpty(line)) return;

            try
            {
                var text = LogBox.Text;
                if (text.Length > 0) text += Environment.NewLine;
                text += line;
                if (text.Length > 220000) text = text.Substring(text.Length - 160000);
                LogBox.Text = text;
                LogBox.ScrollToEnd();
            }
            catch
            {
                // Logging must never break the install flow.
            }
        }

        private void AppendLogFromWorker(string line)
        {
            if (Dispatcher.CheckAccess()) AppendLog(line);
            else Dispatcher.BeginInvoke(new Action(() => AppendLog(line)));
        }

        private void CopyLog_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(LogBox.Text)) return;
            try
            {
                Clipboard.SetText(LogBox.Text);
                ShowLogHint();
            }
            catch
            {
                // Clipboard can be locked by another process; ignore.
            }
        }

        private void ClearLog_Click(object sender, RoutedEventArgs e)
        {
            LogBox.Clear();
            LogHint.Visibility = Visibility.Collapsed;
        }

        private void ShowLogHint()
        {
            LogHint.Visibility = Visibility.Visible;
            if (_hintTimer != null)
            {
                _hintTimer.Stop();
            }
            _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _hintTimer.Tick += (s, e) =>
            {
                _hintTimer.Stop();
                LogHint.Visibility = Visibility.Collapsed;
            };
            _hintTimer.Start();
        }

        // ---------------------------------------------------------------- close

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if ((_busy || _emulatorBusy) && !_allowClose)
            {
                e.Cancel = true;
                var message = _emulatorBusy ? Loc.T("EmulatorExitBusyMsg") : Loc.T("ExitBusyMsg");
                var result = AppDialog.Show(this,
                    Loc.T("AppTitle"),
                    message,
                    Loc.T("ExitAnyway"),
                    Loc.T("Stay"));
                if (result == 0)
                {
                    _allowClose = true;
                    Close();
                }
                return;
            }

            try
            {
                _pollTimer?.Stop();
                _hintTimer?.Stop();
                try { _emulatorCts?.Cancel(); } catch { }
                _emulator.Dispose();

                // Release the bundled adb.exe before the installer/uninstaller
                // tries to remove the program folder. The emulator itself is left
                // running and will be picked up again on the next launch.
                try
                {
                    var killTask = _adb.KillServerAsync();
                    killTask.Wait(TimeSpan.FromSeconds(3));
                }
                catch
                {
                    // ignored
                }

                SettingsStore.Current.WindowWidth = Width;
                SettingsStore.Current.WindowHeight = Height;
                SettingsStore.Current.Language = Loc.CurrentLanguage;
                SettingsStore.Current.Theme = ThemeManager.Current;
                SettingsStore.Current.AutoLaunch = OptAutoRun.IsChecked == true;
                SettingsStore.Save();

                ApkInspector.CleanupAll(_items);
            }
            catch
            {
                // ignored
            }
        }
    }
}
