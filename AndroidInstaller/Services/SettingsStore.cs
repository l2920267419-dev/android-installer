using System;
using System.IO;
using System.Text.Json;

namespace AndroidInstaller.Services
{
    public sealed class AppSettings
    {
        public string Theme { get; set; } = "light";
        public string Language { get; set; } = "zh";
        public double WindowWidth { get; set; } = 1020;
        public double WindowHeight { get; set; } = 920;
        public bool AutoLaunch { get; set; } = true;
    }

    public static class SettingsStore
    {
        private static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AndroidInstaller");

        private static readonly string FilePath = Path.Combine(Folder, "settings.json");

        public static AppSettings Current { get; private set; } = new AppSettings();

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var json = File.ReadAllText(FilePath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings != null) Current = settings;
                }
            }
            catch
            {
                Current = new AppSettings();
            }

            if (!string.Equals(Current.Theme, "dark", StringComparison.OrdinalIgnoreCase))
                Current.Theme = "light";
            if (!string.Equals(Current.Language, "en", StringComparison.OrdinalIgnoreCase))
                Current.Language = "zh";
            if (Current.WindowWidth < 900 || Current.WindowWidth > 4000) Current.WindowWidth = 1020;
            if (Current.WindowHeight < 640 || Current.WindowHeight > 3000) Current.WindowHeight = 920;
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // Settings are best-effort only.
            }
        }
    }
}
