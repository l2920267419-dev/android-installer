using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace AndroidInstaller.Localization
{
    /// <summary>XAML helper: Text="{loc:Tr SomeKey}" binds to Loc.Strings.SomeKey.</summary>
    [MarkupExtensionReturnType(typeof(Binding))]
    public sealed class TrExtension : MarkupExtension
    {
        public TrExtension()
        {
        }

        public TrExtension(string key)
        {
            Key = key;
        }

        public string Key { get; set; } = string.Empty;

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            if (string.IsNullOrEmpty(Key)) return string.Empty;
            var binding = new Binding("Strings." + Key)
            {
                Source = Loc.Instance,
                Mode = BindingMode.OneWay
            };
            return binding.ProvideValue(serviceProvider);
        }
    }
}
