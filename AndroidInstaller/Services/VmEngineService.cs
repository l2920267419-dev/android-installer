using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AndroidInstaller.Services
{
    public enum VmEngineKind
    {
        AndroidX86,
        BlissOs
    }

    public enum VmEngineState
    {
        VirtualBoxMissing,
        VmMissing,
        VmReady
    }

    /// <summary>
    /// Lightweight manager for the two open-source Android VM engines.
    /// The VM images are intentionally not bundled; the user obtains the ISO
    /// from the upstream project and this class creates/launches a VirtualBox VM.
    /// </summary>
    public sealed class VmEngineService
    {
        private readonly string _dataRoot =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidInstaller");

        public string VirtualBoxPath { get; private set; } = string.Empty;
        public bool VirtualBoxInstalled => !string.IsNullOrEmpty(VirtualBoxPath);

        public string VmRoot => Path.Combine(_dataRoot, "vm-engines");

        public string VmName(VmEngineKind kind) =>
            kind == VmEngineKind.AndroidX86 ? "AndroidInstaller-AndroidX86" : "AndroidInstaller-BlissOS";

        public string VmFolder(VmEngineKind kind) => Path.Combine(VmRoot, VmName(kind));

        public string DiskPath(VmEngineKind kind) =>
            Path.Combine(VmFolder(kind), "disk.vdi");

        public string OfficialPage(VmEngineKind kind) =>
            kind == VmEngineKind.AndroidX86
                ? "https://www.android-x86.org/download.html"
                : "https://blissos.org/download.html";

        public string VirtualBoxPage => "https://www.virtualbox.org/wiki/Downloads";

        public VmEngineService()
        {
            LocateVirtualBox();
        }

        public void LocateVirtualBox()
        {
            var candidates = new[]
            {
                Environment.GetEnvironmentVariable("VBOX_MSI_INSTALL_PATH"),
                Environment.GetEnvironmentVariable("VBOX_INSTALL_PATH"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Oracle", "VirtualBox"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Oracle", "VirtualBox")
            };

            foreach (var folder in candidates.Where(f => !string.IsNullOrWhiteSpace(f)))
            {
                var exe = Path.Combine(folder, "VBoxManage.exe");
                if (File.Exists(exe))
                {
                    VirtualBoxPath = exe;
                    return;
                }
            }

            VirtualBoxPath = string.Empty;
        }

        public VmEngineState GetState(VmEngineKind kind)
        {
            LocateVirtualBox();
            if (!VirtualBoxInstalled) return VmEngineState.VirtualBoxMissing;
            return HasVm(kind) ? VmEngineState.VmReady : VmEngineState.VmMissing;
        }

        public bool HasVm(VmEngineKind kind)
        {
            if (!VirtualBoxInstalled) return false;
            var result = RunVBox("list vms");
            return result.Output.IndexOf("\"" + VmName(kind) + "\"", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public string StartVm(VmEngineKind kind)
        {
            LocateVirtualBox();
            if (!VirtualBoxInstalled) return "VirtualBox is not installed.";
            if (!HasVm(kind)) return "The virtual machine has not been created.";
            var result = RunVBox("startvm \"" + VmName(kind) + "\" --type gui");
            return result.ExitCode == 0 ? string.Empty : CleanError(result);
        }

        public async Task<string> StartVmAsync(VmEngineKind kind)
        {
            return await Task.Run(() => StartVm(kind));
        }

        public async Task<string> CreateVmAsync(VmEngineKind kind, string isoPath)
        {
            return await Task.Run(() =>
            {
                LocateVirtualBox();
                if (!VirtualBoxInstalled) return "VirtualBox is not installed.";
                if (string.IsNullOrWhiteSpace(isoPath) || !File.Exists(isoPath))
                    return "The ISO file was not found.";
                if (!isoPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    return "Please select an .iso image.";
                if (HasVm(kind)) return string.Empty;

                try
                {
                    Directory.CreateDirectory(VmFolder(kind));
                    Directory.CreateDirectory(Path.Combine(VmFolder(kind), "disks"));

                    var vmName = VmName(kind);
                    var disk = DiskPath(kind);
                    var nameArg = "\"" + vmName + "\"";
                    var folderArg = "\"" + VmFolder(kind) + "\"";

                    var create = RunVBox("createvm --name " + nameArg + " --ostype Linux26_64 --register --basefolder " + folderArg);
                    if (create.ExitCode != 0) return CleanError(create);

                    if (!File.Exists(disk))
                    {
                        var medium = RunVBox("createmedium disk --filename \"" + disk + "\" --size 20480 --format VDI");
                        if (medium.ExitCode != 0) return CleanError(medium);
                    }

                    var controller = RunVBox("storagectl " + nameArg + " --name SATA --add sata --controller IntelAhci --portcount 2");
                    if (controller.ExitCode != 0) return CleanError(controller);

                    var attachDisk = RunVBox("storageattach " + nameArg + " --storagectl SATA --port 0 --device 0 --type hdd --medium \"" + disk + "\"");
                    if (attachDisk.ExitCode != 0) return CleanError(attachDisk);

                    var attachIso = RunVBox("storageattach " + nameArg + " --storagectl SATA --port 1 --device 0 --type dvddrive --medium \"" + isoPath + "\"");
                    if (attachIso.ExitCode != 0) return CleanError(attachIso);

                    var modify = RunVBox(
                        "modifyvm " + nameArg +
                        " --memory 3072 --cpus 2 --vram 128 --graphicscontroller vboxvga" +
                        " --audio hda --audioout on --nic1 nat --natpf1 adb,tcp,*,5555,*,5555" +
                        " --boot1 dvd --boot2 disk");
                    if (modify.ExitCode != 0) return CleanError(modify);

                    var start = RunVBox("startvm " + nameArg + " --type gui");
                    return start.ExitCode == 0 ? string.Empty : CleanError(start);
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            });
        }

        public async Task<string> SwitchToDiskBootAsync(VmEngineKind kind)
        {
            return await Task.Run(() =>
            {
                LocateVirtualBox();
                if (!VirtualBoxInstalled) return "VirtualBox is not installed.";
                if (!HasVm(kind)) return "The virtual machine has not been created.";
                var result = RunVBox("modifyvm \"" + VmName(kind) + "\" --boot1 disk --boot2 dvd");
                return result.ExitCode == 0 ? string.Empty : CleanError(result);
            });
        }

        public async Task<string> ImportOvaAsync(string ovaPath)
        {
            return await Task.Run(() =>
            {
                LocateVirtualBox();
                if (!VirtualBoxInstalled) return "VirtualBox is not installed.";
                if (string.IsNullOrWhiteSpace(ovaPath) || !File.Exists(ovaPath))
                    return "The OVA file was not found.";
                var result = RunVBox("import \"" + ovaPath + "\"");
                return result.ExitCode == 0 ? string.Empty : CleanError(result);
            });
        }

        public void OpenVirtualBox()
        {
            LocateVirtualBox();
            if (VirtualBoxInstalled)
            {
                var exe = Path.Combine(Path.GetDirectoryName(VirtualBoxPath) ?? string.Empty, "VirtualBox.exe");
                if (File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                    return;
                }
            }

            OpenUrl(VirtualBoxPage);
        }

        public void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                // The UI reports the problem via the status text.
            }
        }

        private VBoxResult RunVBox(string arguments)
        {
            if (!VirtualBoxInstalled) return new VBoxResult(-1, string.Empty, "VirtualBox is not installed.");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = VirtualBoxPath,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(VirtualBoxPath) ?? AppContext.BaseDirectory
                };
                using var process = Process.Start(psi);
                if (process == null) return new VBoxResult(-1, string.Empty, "Could not start VBoxManage.");
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(15000))
                {
                    try { process.Kill(); } catch { }
                    return new VBoxResult(-1, output, "VBoxManage timed out.");
                }
                return new VBoxResult(process.ExitCode, output, error);
            }
            catch (Exception ex)
            {
                return new VBoxResult(-1, string.Empty, ex.Message);
            }
        }

        private static string CleanError(VBoxResult result)
        {
            var text = (result.Error ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) text = (result.Output ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) return "VirtualBox returned an error.";
            return text.Length > 500 ? text.Substring(0, 500) : text;
        }

        private sealed class VBoxResult
        {
            public int ExitCode { get; }
            public string Output { get; }
            public string Error { get; }

            public VBoxResult(int exitCode, string output, string error)
            {
                ExitCode = exitCode;
                Output = output ?? string.Empty;
                Error = error ?? string.Empty;
            }
        }
    }
}
