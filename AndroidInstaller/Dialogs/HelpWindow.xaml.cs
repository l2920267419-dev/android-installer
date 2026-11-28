using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AndroidInstaller.Localization;
using AndroidInstaller.Services;

namespace AndroidInstaller.Dialogs
{
    public partial class HelpWindow : Window
    {
        public HelpWindow()
        {
            InitializeComponent();
            Title = Loc.T("HelpTitle");
            FontFamily = new FontFamily(Loc.CurrentLanguage == "en" ? "Segoe UI" : "Microsoft YaHei UI");
            Loaded += (s, e) => NativeTheme.ApplyTitleBar(this, ThemeManager.Current == "dark");
            BuildContent();
        }

        private void BuildContent()
        {
            AddParagraph(Loc.T("HelpIntro"), true);
            AddSection("HelpSec1", new[] { "Help1", "Help2", "Help3" });
            AddSection("HelpSec2", new[] { "Help4", "Help5", "Help6" });
            AddSection("HelpSec5", new[] { "Help14", "Help15", "Help16" });
            AddSection("HelpSec3", new[] { "Help7", "Help8", "Help9" });
            AddSection("HelpSec4", new[] { "Help10", "Help11", "Help12", "Help13" });
        }

        private void AddSection(string titleKey, string[] bodyKeys)
        {
            var title = new TextBlock
            {
                Text = Loc.T(titleKey),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 18, 0, 7)
            };
            ContentStack.Children.Add(title);

            foreach (var key in bodyKeys)
            {
                AddParagraph(Loc.T(key), false);
            }
        }

        private void AddParagraph(string text, bool intro)
        {
            var block = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = intro ? 12.5 : 11.8,
                Foreground = intro
                    ? (Brush)FindResource("TextSecondary")
                    : (Brush)FindResource("TextPrimary"),
                LineHeight = 20,
                Margin = new Thickness(0, 0, 0, intro ? 4 : 6)
            };
            ContentStack.Children.Add(block);
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
