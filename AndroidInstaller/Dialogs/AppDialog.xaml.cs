using System.Windows;
using System.Windows.Media;
using AndroidInstaller.Localization;
using AndroidInstaller.Services;

namespace AndroidInstaller.Dialogs
{
    public partial class AppDialog : Window
    {
        public int Result { get; private set; } = 1;

        public AppDialog()
        {
            InitializeComponent();
            Loaded += (s, e) => NativeTheme.ApplyTitleBar(this, ThemeManager.Current == "dark");
        }

        public static int Show(Window owner, string title, string message, string primaryText, string secondaryText = null)
        {
            var dialog = new AppDialog();
            if (owner != null) dialog.Owner = owner;
            dialog.Title = Loc.T("AppTitle");
            dialog.TitleText.Text = title;
            dialog.MessageText.Text = message;
            dialog.PrimaryButton.Content = primaryText;

            if (!string.IsNullOrEmpty(secondaryText))
            {
                dialog.SecondaryButton.Content = secondaryText;
                dialog.SecondaryButton.Visibility = Visibility.Visible;
            }
            else
            {
                dialog.SecondaryButton.Visibility = Visibility.Collapsed;
            }

            dialog.FontFamily = new FontFamily(Loc.CurrentLanguage == "en" ? "Segoe UI" : "Microsoft YaHei UI");
            dialog.ShowDialog();
            return dialog.Result;
        }

        private void Primary_Click(object sender, RoutedEventArgs e)
        {
            Result = 0;
            DialogResult = true;
            Close();
        }

        private void Secondary_Click(object sender, RoutedEventArgs e)
        {
            Result = 1;
            DialogResult = false;
            Close();
        }
    }
}
