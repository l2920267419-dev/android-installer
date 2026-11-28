using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AndroidInstaller.Localization;
using AndroidInstaller.Services;
using Microsoft.Win32;

namespace AndroidInstaller.Dialogs
{
    public partial class EngineCenterWindow : Window
    {
        private readonly EmulatorService _emulator;
        private readonly AdbService _adb;
        private readonly VmEngineService _vm = new VmEngineService();

        public EngineCenterWindow(EmulatorService emulator, AdbService adb)
        {
            _emulator = emulator;
            _adb = adb;
            InitializeComponent();
            ApplyText();
            RefreshAll();
            Loc.Instance.PropertyChanged += OnLanguageChanged;
            Closed += (_, __) => Loc.Instance.PropertyChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Strings")
            {
                ApplyText();
                RefreshAll();
            }
        }

        private string T(string zh, string en) =>
            Loc.CurrentLanguage == "zh" ? zh : en;

        private void ApplyText()
        {
            Title = T("三引擎中心", "Engine center");
            FontFamily = new FontFamily(Loc.CurrentLanguage == "zh" ? "Microsoft YaHei UI" : "Segoe UI");

            PageTitle.Text = T("三引擎中心", "Engine center");
            PageSubtitle.Text = T(
                "官方模拟器随程序内置，可直接在主界面安装 APK；Android-x86 / Bliss OS 为实验性开源 VM 引擎，需要 VirtualBox，并在虚拟机内完成首次系统安装。",
                "The official emulator is built in and installs APKs from the main window. Android-x86 / Bliss OS are experimental open-source VM engines: they require VirtualBox and a one-time in-VM system install.");
            HeaderBadge.Text = T("轻量三引擎", "Light 3-engine");

            OfficialTitle.Text = T("Google 官方模拟器", "Google official emulator");
            OfficialSubtitle.Text = T("Android Studio / Android Emulator", "Android Studio / Android Emulator");
            OfficialDesc.Text = T(
                "与主界面同一引擎，支持 APK / APKS / XAPK / APKM、OBB 和安装后自动打开。",
                "Same engine as the main window; APK / APKS / XAPK / APKM, OBB and open-after-install.");
            OfficialUseButton.Content = T("返回主界面使用", "Use in main window");
            OfficialSiteButton.Content = T("官方页面", "Official page");

            X86Title.Text = "Android-x86";
            X86Subtitle.Text = T("开源 VM · Android 9.0-r2 归档版", "Open-source VM · Android 9.0-r2 archive");
            X86Desc.Text = T(
                "开源 x86 镜像，需要 VirtualBox；首次在虚拟机窗口完成系统安装，之后可长期复用。",
                "Open-source x86 image; needs VirtualBox and a one-time in-VM install, then reusable.");
            X86DownloadButton.Content = T("下载页面", "Download page");
            X86ImportButton.Content = T("导入 OVA", "Import OVA");
            X86AdbButton.Content = T("连接 ADB", "Connect ADB");
            X86DiskBootButton.Content = T("切换硬盘启动", "Boot from disk");

            BlissTitle.Text = "Bliss OS";
            BlissSubtitle.Text = T("开源 VM · 归档镜像", "Open-source VM · archived image");
            BlissDesc.Text = T(
                "官方公共镜像已暂停，仅存归档版；同样需要 VirtualBox，兼容性有限，建议实验使用。",
                "Public images paused; archive only. Also needs VirtualBox; limited compatibility, experimental.");
            BlissDownloadButton.Content = T("下载页面", "Download page");
            BlissImportButton.Content = T("导入 OVA", "Import OVA");
            BlissAdbButton.Content = T("连接 ADB", "Connect ADB");
            BlissDiskBootButton.Content = T("切换硬盘启动", "Boot from disk");

            VBoxDownloadButton.Content = T("VirtualBox 官网", "VirtualBox site");
            RefreshButton.Content = T("刷新", "Refresh");
            CloseButton.Content = T("关闭", "Close");
        }

        private void RefreshAll()
        {
            _vm.LocateVirtualBox();
            UpdateOfficialCard();
            UpdateVmCard(VmEngineKind.AndroidX86, X86Pill, X86ActionButton, X86AdbButton, X86DiskBootButton);
            UpdateVmCard(VmEngineKind.BlissOs, BlissPill, BlissActionButton, BlissAdbButton, BlissDiskBootButton);
            UpdateVirtualBoxStatus();
        }

        private void UpdateOfficialCard()
        {
            if (_emulator.IsRunning)
                OfficialPill.Text = T("运行中", "Running");
            else if (_emulator.IsProvisioned)
                OfficialPill.Text = T("已安装", "Installed");
            else
                OfficialPill.Text = T("未安装", "Not installed");
        }

        private void UpdateVmCard(VmEngineKind kind, TextBlock pill, Button action, Button adb, Button diskBoot)
        {
            var state = _vm.GetState(kind);
            if (state == VmEngineState.VirtualBoxMissing)
            {
                pill.Text = T("需要 VirtualBox", "VirtualBox required");
                action.Content = T("获取 VirtualBox", "Get VirtualBox");
                adb.Visibility = Visibility.Collapsed;
                diskBoot.Visibility = Visibility.Collapsed;
            }
            else if (state == VmEngineState.VmMissing)
            {
                pill.Text = T("未配置", "Not configured");
                action.Content = T("选择 ISO 创建", "Create from ISO");
                adb.Visibility = Visibility.Collapsed;
                diskBoot.Visibility = Visibility.Collapsed;
            }
            else
            {
                pill.Text = T("虚拟机已创建", "VM created");
                action.Content = T("启动虚拟机", "Start VM");
                adb.Visibility = Visibility.Visible;
                diskBoot.Visibility = Visibility.Visible;
            }
        }

        private void UpdateVirtualBoxStatus()
        {
            if (!_vm.VirtualBoxInstalled)
            {
                VBoxStatusText.Text = T("VirtualBox：未检测到", "VirtualBox: not detected");
                VBoxHintText.Text = T(
                    "开源 VM 引擎需要 VirtualBox：点「获取 VirtualBox」安装后回来刷新。Android-x86 / Bliss OS 镜像不随安装包分发。",
                    "The open-source VM engines require VirtualBox. Install it from the official site, then Refresh. Android-x86 / Bliss OS images are not bundled.");
                VBoxDownloadButton.Content = T("获取 VirtualBox", "Get VirtualBox");
            }
            else
            {
                VBoxStatusText.Text = T("VirtualBox：已安装", "VirtualBox: installed");
                VBoxHintText.Text = T(
                    "已检测到 VirtualBox。创建 VM 后，在虚拟机窗口内完成首次系统安装；在系统里开启开发者调试后，可尝试用 ADB 连接本机 5555 端口。",
                    "VirtualBox detected. After creating a VM, complete the first in-VM install. Enable developer debugging in the guest before trying ADB on port 5555.");
                VBoxDownloadButton.Content = T("打开 VirtualBox", "Open VirtualBox");
            }
        }

        private async Task ConfigureVmAsync(VmEngineKind kind)
        {
            _vm.LocateVirtualBox();
            if (!_vm.VirtualBoxInstalled)
            {
                _vm.OpenUrl(_vm.VirtualBoxPage);
                SetStatus(T("已打开 VirtualBox 下载页，安装完成后点「刷新」。",
                    "Opened the VirtualBox download page. Install it, then click Refresh."));
                return;
            }

            if (_vm.GetState(kind) == VmEngineState.VmReady)
            {
                SetStatus(T("正在启动虚拟机…", "Starting the VM…"));
                var error = await _vm.StartVmAsync(kind);
                SetStatus(error.Length == 0
                    ? T("已发送启动命令，请在 VirtualBox 窗口中完成系统启动。", "Start command sent. Finish booting in the VirtualBox window.")
                    : error);
                RefreshAll();
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = T("选择 Android-x86 / Bliss OS ISO", "Select an Android-x86 / Bliss OS ISO"),
                Filter = T("Android 系统镜像 (*.iso)|*.iso", "Android system image (*.iso)|*.iso")
            };
            if (dialog.ShowDialog(this) != true) return;

            var action = kind == VmEngineKind.AndroidX86 ? X86ActionButton : BlissActionButton;
            action.IsEnabled = false;
            action.Content = T("正在创建…", "Creating…");
            SetStatus(T("正在创建 VirtualBox 虚拟机，请稍候…", "Creating the VirtualBox VM. Please wait…"));

            var createError = await _vm.CreateVmAsync(kind, dialog.FileName);
            action.IsEnabled = true;

            if (createError.Length > 0)
            {
                SetStatus(createError);
                RefreshAll();
                return;
            }

            SetStatus(T(
                "虚拟机已创建并启动。请在 VirtualBox 窗口里完成首次系统安装；安装完成后可点「切换硬盘启动」。",
                "VM created and started. Complete the one-time system install in the VirtualBox window, then use Boot from disk."));
            RefreshAll();
        }

        private async Task ImportVmAsync(VmEngineKind kind)
        {
            _vm.LocateVirtualBox();
            if (!_vm.VirtualBoxInstalled)
            {
                _vm.OpenUrl(_vm.VirtualBoxPage);
                SetStatus(T("请先安装 VirtualBox，再导入 OVA。", "Install VirtualBox before importing an OVA."));
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = T("导入 VirtualBox 虚拟机", "Import a VirtualBox appliance"),
                Filter = T("VirtualBox 虚拟机 (*.ova;*.ovf)|*.ova;*.ovf", "VirtualBox appliance (*.ova;*.ovf)|*.ova;*.ovf")
            };
            if (dialog.ShowDialog(this) != true) return;

            SetStatus(T("正在导入虚拟机，请稍候…", "Importing the VM. Please wait…"));
            var error = await _vm.ImportOvaAsync(dialog.FileName);
            SetStatus(error.Length == 0
                ? T("OVA 已导入。请在 VirtualBox 中启动它。", "OVA imported. Start it from VirtualBox.")
                : error);
            RefreshAll();
        }

        private async Task ConnectAdbAsync()
        {
            if (!_adb.Available)
            {
                SetStatus(T("内置 ADB 不可用。", "Built-in ADB is unavailable."));
                return;
            }

            SetStatus(T("正在连接 127.0.0.1:5555…", "Connecting to 127.0.0.1:5555…"));
            var result = await _adb.ConnectAsync("127.0.0.1:5555");
            var text = (result.Output ?? string.Empty).Trim();
            if (result.Success)
            {
                SetStatus(T(
                    "ADB 连接成功。请返回主界面点「刷新」，设备列表会出现该 VM；若 VM 内未开启调试，请先在开发者选项里启用。",
                    "ADB connected. Return to the main window and Refresh to see the VM. If debugging is off in the VM, enable it in Developer options first."));
            }
            else
            {
                SetStatus(text.Length > 0 ? text : T("ADB 连接失败；请确认 VM 已开启调试并监听 5555。", "ADB connection failed. Make sure debugging is enabled and listening on 5555."));
            }
        }

        private async Task SwitchDiskBootAsync(VmEngineKind kind)
        {
            var error = await _vm.SwitchToDiskBootAsync(kind);
            SetStatus(error.Length == 0
                ? T("已改为优先从虚拟硬盘启动。", "Boot order set to disk first.")
                : error);
            RefreshAll();
        }

        private void SetStatus(string text)
        {
            VBoxHintText.Text = text ?? string.Empty;
        }

        private void OfficialUse_Click(object sender, RoutedEventArgs e) => Close();

        private void OfficialSite_Click(object sender, RoutedEventArgs e) =>
            _vm.OpenUrl("https://developer.android.com/studio");

        private async void X86Action_Click(object sender, RoutedEventArgs e) =>
            await ConfigureVmAsync(VmEngineKind.AndroidX86);

        private async void BlissAction_Click(object sender, RoutedEventArgs e) =>
            await ConfigureVmAsync(VmEngineKind.BlissOs);

        private void X86Download_Click(object sender, RoutedEventArgs e) =>
            _vm.OpenUrl(_vm.OfficialPage(VmEngineKind.AndroidX86));

        private void BlissDownload_Click(object sender, RoutedEventArgs e) =>
            _vm.OpenUrl(_vm.OfficialPage(VmEngineKind.BlissOs));

        private async void VmImport_Click(object sender, RoutedEventArgs e)
        {
            var kind = ReferenceEquals(sender, X86ImportButton) ? VmEngineKind.AndroidX86 : VmEngineKind.BlissOs;
            await ImportVmAsync(kind);
        }

        private async void VmAdb_Click(object sender, RoutedEventArgs e)
        {
            await ConnectAdbAsync();
        }

        private async void X86DiskBoot_Click(object sender, RoutedEventArgs e) =>
            await SwitchDiskBootAsync(VmEngineKind.AndroidX86);

        private async void BlissDiskBoot_Click(object sender, RoutedEventArgs e) =>
            await SwitchDiskBootAsync(VmEngineKind.BlissOs);

        private void VBoxDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_vm.VirtualBoxInstalled) _vm.OpenVirtualBox();
            else _vm.OpenUrl(_vm.VirtualBoxPage);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshAll();

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
