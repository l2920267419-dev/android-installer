using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using AndroidInstaller.Localization;
using AndroidInstaller.Services;

namespace AndroidInstaller.Dialogs
{
    public partial class WirelessWindow : Window
    {
        private readonly AdbService _adb;
        private bool _working;

        public WirelessWindow(AdbService adbService)
        {
            InitializeComponent();
            _adb = adbService;
            Title = Loc.T("WirelessTitle");
            Loaded += (s, e) =>
            {
                NativeTheme.ApplyTitleBar(this, ThemeManager.Current == "dark");
                AddressBox.Focus();
            };
            FontFamily = new FontFamily(Loc.CurrentLanguage == "en" ? "Segoe UI" : "Microsoft YaHei UI");
            UpdateButtonText();
        }

        private void PairToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (PairPanel == null) return;
            PairPanel.Visibility = PairToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtonText();
        }

        private void UpdateButtonText()
        {
            if (ConnectButton == null) return;
            ConnectButton.Content = Loc.T(PairToggle.IsChecked == true ? "PairConnect" : "Connect");
        }

        private void SetWorking(bool working)
        {
            _working = working;
            AddressBox.IsEnabled = !working;
            PairToggle.IsEnabled = !working;
            PairPortBox.IsEnabled = !working;
            PairCodeBox.IsEnabled = !working;
            ConnectButton.IsEnabled = !working;
        }

        private async void Connect_Click(object sender, RoutedEventArgs e)
        {
            if (_working) return;

            var address = AddressBox.Text.Trim();
            if (string.IsNullOrEmpty(address))
            {
                StatusText.Text = Loc.T("AddressHint");
                AddressBox.Focus();
                return;
            }

            bool pairing = PairToggle.IsChecked == true;

            if (pairing)
            {
                var pairPort = PairPortBox.Text.Trim();
                var code = PairCodeBox.Text.Trim();
                if (string.IsNullOrEmpty(pairPort) || string.IsNullOrEmpty(code))
                {
                    StatusText.Text = Loc.T("PairHint");
                    return;
                }

                int colon = address.LastIndexOf(':');
                var host = colon > 0 ? address.Substring(0, colon) : address;
                var pairAddress = host + ":" + pairPort;

                SetWorking(true);
                StatusText.Text = Loc.T("Pairing");

                var pairResult = await _adb.PairAsync(pairAddress, code);
                bool paired = pairResult.Success
                              || (pairResult.Output ?? string.Empty).IndexOf("Successfully paired", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!paired)
                {
                    StatusText.Text = Loc.F("PairFailed", (pairResult.Output ?? string.Empty).Trim());
                    SetWorking(false);
                    return;
                }
            }

            SetWorking(true);
            StatusText.Text = Loc.T("Connecting");

            var result = await _adb.ConnectAsync(address);
            var output = result.Output ?? string.Empty;
            bool failed = output.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0
                          || output.IndexOf("cannot", StringComparison.OrdinalIgnoreCase) >= 0
                          || output.IndexOf("refused", StringComparison.OrdinalIgnoreCase) >= 0;

            if (!result.Success || failed)
            {
                StatusText.Text = Loc.F("ConnectFailed", output.Trim());
                SetWorking(false);
                return;
            }

            StatusText.Text = Loc.T("Connected");
            await Task.Delay(500);
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
