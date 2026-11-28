using System;
using System.Collections.Generic;
using System.Linq;
using AndroidInstaller.Localization;

namespace AndroidInstaller.Models
{
    public sealed class DeviceInfo
    {
        public string Serial { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Product { get; set; } = string.Empty;
        public string Device { get; set; } = string.Empty;
        public string TransportId { get; set; } = string.Empty;

        public bool IsWireless => !string.IsNullOrEmpty(Serial) && Serial.Contains(":");

        public bool IsEmulator =>
            !string.IsNullOrEmpty(Serial) &&
            Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase);

        // True only for the emulator owned by this app. Other emulators (for
        // example Android Studio or a third-party front end) are still listed
        // and can receive APKs, but must not be stopped by our emulator card.
        public bool IsBuiltInEmulator { get; set; }

        public bool IsReady => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);

        public string Title
        {
            get
            {
                if (IsBuiltInEmulator) return Loc.T("BuiltInEmulatorName");
                if (IsEmulator) return Loc.T("EmulatorOtherName");
                var model = string.IsNullOrWhiteSpace(Model) ? Serial : Model.Replace('_', ' ').Trim();
                return model;
            }
        }

        public string Subtitle =>
            $"{Serial}   ·   {(IsEmulator ? Loc.T("EmulatorConn") : IsWireless ? Loc.T("WirelessConn") : Loc.T("UsbConn"))}";

        public string StateLabel
        {
            get
            {
                switch (State)
                {
                    case "device": return Loc.T("DeviceReady");
                    case "unauthorized": return Loc.T("DeviceUnauthorized");
                    case "offline": return Loc.T("DeviceOffline");
                    default: return Loc.T("DeviceBlocked");
                }
            }
        }

        public int StateRank
        {
            get
            {
                switch (State)
                {
                    case "device": return 0;
                    case "unauthorized": return 1;
                    case "offline": return 2;
                    default: return 3;
                }
            }
        }

        // Filled after querying getprop / df / wm density.
        public string DetailModel { get; set; } = string.Empty;
        public string DetailSystem { get; set; } = string.Empty;
        public string DetailArch { get; set; } = string.Empty;
        public string DetailSerial { get; set; } = string.Empty;
        public string DetailStorage { get; set; } = string.Empty;

        // Used to pick the right split APKs from bundles.
        public List<string> Abis { get; } = new List<string>();
        public int Density { get; set; }
        public List<string> Locales { get; } = new List<string>();
        public int SdkVersion { get; set; }

        public override string ToString() => Title;
    }

    public sealed class ApkItem
    {
        public string Id { get; } = Guid.NewGuid().ToString("n");
        public string FileName { get; set; } = string.Empty;
        public string PackageName { get; set; } = string.Empty;
        public string VersionName { get; set; } = string.Empty;
        public int VersionCode { get; set; } = -1;
        public int MinSdk { get; set; } = -1;
        public long TotalSize { get; set; }
        public List<string> ApkPaths { get; } = new List<string>();
        public List<string> SplitNames { get; } = new List<string>();
        public Dictionary<string, string> SplitNameByPath { get; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool HasBase { get; set; }
        public List<ObbFile> ObbFiles { get; } = new List<ObbFile>();
        public bool FromArchive { get; set; }
        public string ArchiveKind { get; set; } = string.Empty;
        public string TempDir { get; set; } = string.Empty;

        public string Title => string.IsNullOrWhiteSpace(FileName) ? PackageName : FileName;

        public string MetaText
        {
            get
            {
                var package = string.IsNullOrWhiteSpace(PackageName) ? Loc.T("UnknownPackage") : PackageName;
                var version = string.IsNullOrWhiteSpace(VersionName) ? "—" : "v" + VersionName;
                var size = FormatSize(TotalSize);
                if (SplitNames.Count > 1 || (FromArchive && ApkPaths.Count > 1))
                {
                    return Loc.F("ApkMetaSplit", package, version, size, ApkPaths.Count);
                }
                return Loc.F("ApkMeta", package, version, size);
            }
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 MB";
            double mb = bytes / 1024.0 / 1024.0;
            if (mb >= 1024) return (mb / 1024.0).ToString("0.00") + " GB";
            if (mb >= 100) return mb.ToString("0") + " MB";
            return mb.ToString("0.0") + " MB";
        }

        public void AddPart(string path, string splitName = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!ApkPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) ApkPaths.Add(path);
            if (!string.IsNullOrWhiteSpace(splitName)) SplitNameByPath[path] = splitName;
        }
    }

    public sealed class ObbFile
    {
        public string Path { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string PackageName { get; set; } = string.Empty;
    }

    public sealed class InstallOptions
    {
        public bool Replace { get; set; } = true;
        public bool Downgrade { get; set; }
        public bool Grant { get; set; }
        public bool TestOnly { get; set; }
    }
}
