using AndroidInstaller.Localization;

namespace AndroidInstaller.Services
{
    public static class InstallErrors
    {
        public static string Describe(string code)
        {
            if (!string.IsNullOrWhiteSpace(code))
            {
                var key = "Err_" + code.Trim();
                if (Loc.Has(key)) return Loc.T(key);
                return Loc.F("ErrUnknown", code.Trim());
            }
            return Loc.F("ErrUnknown", "unknown");
        }
    }
}
