using System;
using System.Windows;

namespace PhraseNow
{
    public partial class LicenseDialog : Window
    {
        internal LicenseDialog(string text, bool agreement)
        {
            InitializeComponent();
            Width = Math.Min(Width,SystemParameters.WorkArea.Width-12);
            Height = Math.Min(Height,SystemParameters.WorkArea.Height-12);
            Terms.Text = text;
            if (agreement)
            {
                Title = Heading.Text = "NVIDIA CUDA license";
                Explanation.Text = "GPU acceleration includes NVIDIA components. Review these terms and accept them to install those components with PhraseNow.";
                Accept.Content = "Accept and install";
            }
            else
            {
                Explanation.Text = "PhraseNow and the software and speech models included in this installer.";
                Decline.Visibility = Visibility.Collapsed;
                Accept.IsDefault = true;
            }
        }

        private void Finish(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
