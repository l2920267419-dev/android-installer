using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AndroidInstaller.Services
{
    public static class ThemeManager
    {
        public static string Current { get; private set; } = "light";

        public static void Apply(string theme)
        {
            bool dark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
            var uri = dark
                ? new Uri("pack://application:,,,/AndroidInstaller;component/Themes/Dark.xaml", UriKind.Absolute)
                : new Uri("pack://application:,,,/AndroidInstaller;component/Themes/Light.xaml", UriKind.Absolute);

            var dictionary = new ResourceDictionary { Source = uri };
            var merged = Application.Current.Resources.MergedDictionaries;
            if (merged.Count > 0) merged[0] = dictionary;
            else merged.Add(dictionary);

            Current = dark ? "dark" : "light";

            if (Application.Current != null)
            {
                foreach (Window window in Application.Current.Windows)
                {
                    NativeTheme.ApplyTitleBar(window, dark);
                }
            }
        }
    }

    public static class NativeTheme
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void ApplyTitleBar(Window window, bool dark)
        {
            if (window == null) return;
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero) return;
                int value = dark ? 1 : 0;
                if (DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref value, sizeof(int));
                }
            }
            catch
            {
                // Non-Windows 11 systems simply keep the native title bar.
            }
        }
    }
}
