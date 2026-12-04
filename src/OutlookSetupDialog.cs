using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nivorak
{
    internal sealed class OutlookSetupDialog : Window
    {
        private readonly TextBox _clientId;
        private readonly TextBlock _error;

        internal string ClientId { get; private set; }
        internal bool UseGoogle { get; private set; }

        internal OutlookSetupDialog(Window owner)
        {
            Owner = owner;
            Title = "Conectar Outlook";
            Width = 530;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = AppTheme.Panel;
            FontFamily = AppTheme.Font;
            UseLayoutRounding = true;

            var layout = new StackPanel { Margin = new Thickness(22) };
            layout.Children.Add(AppTheme.Label(Title, 25, AppTheme.Text, FontWeights.SemiBold));
            var explanation = AppTheme.Label(
                "Pega el identificador de tu registro de aplicación en Microsoft Entra. Después, autoriza tu cuenta de Outlook en el navegador.",
                14, AppTheme.Muted, FontWeights.Normal);
            explanation.Margin = new Thickness(0, 9, 0, 12);
            layout.Children.Add(explanation);

            const string name = "Id. de aplicación (cliente)";
            var label = AppTheme.Label(name, 12, AppTheme.Muted, FontWeights.SemiBold);
            label.Margin = new Thickness(0, 0, 0, 4);
            layout.Children.Add(label);
            _clientId = AppTheme.Input("");
            _clientId.MaxLength = 70;
            AutomationProperties.SetName(_clientId, name);
            layout.Children.Add(_clientId);

            _error = AppTheme.Label("", 12, AppTheme.Rose, FontWeights.SemiBold);
            _error.Margin = new Thickness(0, 6, 0, 0);
            _error.Visibility = Visibility.Collapsed;
            layout.Children.Add(_error);

            var guide = AppTheme.Button("Ver la guía de Microsoft", Brushes.Transparent, AppTheme.Cyan, OpenGuide);
            guide.HorizontalAlignment = HorizontalAlignment.Left;
            guide.Padding = new Thickness(0, 7, 7, 7);
            guide.Margin = new Thickness(0, 4, 0, 0);
            layout.Children.Add(guide);

            var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
            var connect = AppTheme.Button("Conectar", AppTheme.Cyan, AppTheme.CyanInk, Connect);
            connect.IsDefault = true;
            DockPanel.SetDock(connect, Dock.Right);
            buttons.Children.Add(connect);
            var cancel = AppTheme.Button("Cancelar", AppTheme.Card, AppTheme.Text, null);
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(cancel);
            var google = AppTheme.Button("Usar Google Calendar", Brushes.Transparent, AppTheme.Muted, delegate
            {
                UseGoogle = true;
                DialogResult = true;
            });
            google.Padding = new Thickness(0, 7, 7, 7);
            buttons.Children.Add(google);
            layout.Children.Add(buttons);
            Content = layout;
            Loaded += delegate { _clientId.Focus(); };
        }

        private void Connect()
        {
            Guid clientId;
            if (!Guid.TryParseExact(_clientId.Text.Trim(), "D", out clientId) || clientId == Guid.Empty)
            {
                ShowError("Copia el Id. de aplicación (cliente) desde la página de información general de Microsoft Entra.");
                _clientId.Focus();
                return;
            }
            ClientId = clientId.ToString("D");
            DialogResult = true;
        }

        private void OpenGuide()
        {
            try
            {
                Process.Start(new ProcessStartInfo(
                    "https://learn.microsoft.com/es-es/entra/identity-platform/scenario-desktop-app-registration")
                    { UseShellExecute = true });
            }
            catch (Exception)
            {
                ShowError("Windows no pudo abrir la guía de Microsoft en el navegador.");
            }
        }

        private void ShowError(string text)
        {
            _error.Text = text;
            _error.Visibility = Visibility.Visible;
        }
    }
}
