using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nivorak
{
    // Ventana «Avisos en Telegram»: conecta la app con el Worker de Cloudflare y autoriza Outlook para la nube.
    internal sealed class TelegramDialog : Window
    {
        private readonly CloudLink _cloud;
        private readonly string _outlookEmail;
        private readonly Func<Task<bool>> _syncNow;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private readonly StackPanel _layout = new StackPanel { Margin = new Thickness(22) };
        private readonly List<Button> _actions = new List<Button>();
        private TextBlock _status;
        private bool _working;

        internal TelegramDialog(Window owner, CloudLink cloud, string outlookEmail, Func<Task<bool>> syncNow)
        {
            _cloud = cloud;
            _outlookEmail = outlookEmail;
            _syncNow = syncNow;
            Owner = owner;
            Title = "Avisos en Telegram";
            Width = 540;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = AppTheme.Panel;
            Foreground = AppTheme.Text;
            FontFamily = AppTheme.Font;
            UseLayoutRounding = true;
            Content = _layout;
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                if (_working && MessageBox.Show(this, "Hay una operación en curso. ¿Cerrar de todos modos?", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    args.Cancel = true;
            };
            Closed += delegate { _closing.Cancel(); };
            Render(null);
        }

        private void Render(string message)
        {
            _layout.Children.Clear();
            _actions.Clear();
            _layout.Children.Add(AppTheme.Label(Title, 25, AppTheme.Text, FontWeights.SemiBold));
            var intro = AppTheme.Label(
                "Cada día a las 8:00 recibirás en Telegram tus eventos de Outlook y tus recordatorios pendientes, y los domingos " +
                "a las 19:00 el resumen de la semana, aunque el portátil esté apagado.",
                14, AppTheme.Muted, FontWeights.Normal);
            intro.Margin = new Thickness(0, 9, 0, 14);
            _layout.Children.Add(intro);

            if (_cloud.IsConfigured) RenderConnected(message);
            else RenderSetup(message);
        }

        // ------------------------------------------------------------------ Sin conectar

        private void RenderSetup(string message)
        {
            const string urlName = "Dirección del Worker";
            _layout.Children.Add(FieldLabel(urlName));
            TextBox url = AppTheme.Input(CloudLink.DefaultUrl);
            AutomationProperties.SetName(url, urlName);
            _layout.Children.Add(url);

            const string keyName = "Clave secreta (CLAVE_SYNC)";
            var keyLabel = FieldLabel(keyName);
            keyLabel.Margin = new Thickness(0, 12, 0, 4);
            _layout.Children.Add(keyLabel);
            var key = new PasswordBox
            {
                Foreground = AppTheme.Text,
                Background = AppTheme.Background,
                CaretBrush = AppTheme.Text,
                BorderBrush = AppTheme.Stroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 8, 9, 8),
                FontSize = 14
            };
            AutomationProperties.SetName(key, keyName);
            _layout.Children.Add(key);

            var hint = AppTheme.Label("Al pulsar Conectar se abrirá el navegador para que autorices a la nube a leer tu calendario de Outlook " +
                "(solo lectura). Usa la misma cuenta que en la app.", 12, AppTheme.Muted, FontWeights.Normal);
            hint.Margin = new Thickness(0, 10, 0, 0);
            _layout.Children.Add(hint);

            AddStatus(message);
            var buttons = ButtonRow();
            AddAction(buttons, "Conectar", AppTheme.Cyan, AppTheme.CyanInk, delegate { Connect(url.Text, key.Password); }, true);
            AddAction(buttons, "Cancelar", AppTheme.Card, AppTheme.Text, delegate { Close(); }, false);
            Loaded += delegate { key.Focus(); };
        }

        private async void Connect(string url, string key)
        {
            if (!Begin()) return;
            try
            {
                try
                {
                    _cloud.Configure(url, key);
                    SetStatus("Comprobando la clave con la nube…", AppTheme.Muted);
                    await _cloud.StatusAsync(_closing.Token);
                }
                catch (Exception)
                {
                    _cloud.ForgetLocal();
                    throw;
                }

                await AuthorizeOutlook();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                End();
                Render(error.Message);
                return;
            }
            End();
        }

        // ------------------------------------------------------------------ Conectado

        private void RenderConnected(string message)
        {
            var where = AppTheme.Label("Conectado a " + _cloud.Url, 13, AppTheme.Mint, FontWeights.SemiBold);
            where.TextWrapping = TextWrapping.Wrap;
            _layout.Children.Add(where);
            AddStatus(message);

            var buttons = ButtonRow();
            AddAction(buttons, "Cerrar", AppTheme.Cyan, AppTheme.CyanInk, delegate { Close(); }, true);
            AddAction(buttons, "Enviar avance de hoy", AppTheme.Card, AppTheme.Text, SendPreview, false);
            AddAction(buttons, "Autorizar Outlook", AppTheme.Card, AppTheme.Text, delegate { Reauthorize(); }, false);
            var disconnect = AppTheme.Button("Desconectar", Brushes.Transparent, AppTheme.Rose, Disconnect);
            disconnect.Padding = new Thickness(0, 7, 7, 7);
            buttons.Children.Add(disconnect);
            _actions.Add(disconnect);

            if (message == null) RefreshStatus();
        }

        private async void RefreshStatus()
        {
            if (!Begin()) return;
            SetStatus("Sincronizando con la nube…", AppTheme.Muted);
            try
            {
                bool synced = await _syncNow();
                Dictionary<string, object> state = await _cloud.StatusAsync(_closing.Token);
                SetStatus(Describe(state, synced), AppTheme.Muted);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { SetStatus(error.Message, AppTheme.Amber); }
            End();
        }

        private async void SendPreview()
        {
            if (!Begin()) return;
            SetStatus("Enviando el avance de hoy a Telegram…", AppTheme.Muted);
            try
            {
                await _syncNow();
                await _cloud.SendTestAsync("diario", _closing.Token);
                SetStatus("Enviado. Revisa Telegram.", AppTheme.Mint);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { SetStatus(error.Message, AppTheme.Amber); }
            End();
        }

        private async void Reauthorize()
        {
            if (!Begin()) return;
            try { await AuthorizeOutlook(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { SetStatus(error.Message, AppTheme.Amber); }
            End();
        }

        private async void Disconnect()
        {
            if (MessageBox.Show(this, "¿Dejar de enviar tus recordatorios a la nube? Los avisos de Telegram seguirán llegando " +
                "con la última información enviada hasta que borres el Worker, pero sin acceso a Outlook.", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!Begin()) return;
            SetStatus("Desconectando…", AppTheme.Muted);
            await _cloud.DisconnectAsync();
            End();
            Render("Desconectado. Tus recordatorios ya no se envían a la nube.");
        }

        // Pide el acceso de solo lectura en el navegador, lo entrega al Worker, sincroniza y manda un avance.
        private async Task AuthorizeOutlook()
        {
            SetStatus("Autoriza Outlook en el navegador con tu cuenta" +
                (String.IsNullOrWhiteSpace(_outlookEmail) ? "" : " (" + _outlookEmail + ")") + "…", AppTheme.Muted);
            int events = await _cloud.ConnectOutlookAsync(_outlookEmail, _closing.Token);
            SetStatus("Enviando tus recordatorios a la nube…", AppTheme.Muted);
            bool synced = await _syncNow();
            await _cloud.SendTestAsync("diario", _closing.Token);
            End();
            Render("Listo. La nube lee tu calendario (" + (events == 1 ? "1 evento" : events + " eventos") + " hoy)" +
                (synced ? " y tiene tus recordatorios." : ". Los recordatorios se enviarán en cuanto haya conexión.") +
                " Te he enviado a Telegram un avance de la agenda de hoy.");
        }

        private static string Describe(Dictionary<string, object> state, bool synced)
        {
            var lines = new List<string>();
            var outlook = Child(state, "outlook");
            object connected;
            if (outlook != null && outlook.TryGetValue("conectado", out connected) && connected is bool && (bool)connected)
                lines.Add("Outlook en la nube: conectado.");
            else
            {
                string error = CloudLink.GetString(outlook, "error");
                lines.Add("Outlook en la nube: sin autorizar" + (String.IsNullOrEmpty(error) ? "" : " (" + error + ")") +
                    ". Pulsa «Autorizar Outlook».");
            }

            var reminders = Child(state, "recordatorios");
            string updated = CloudLink.GetString(reminders, "actualizado");
            DateTimeOffset sentAt;
            if (!String.IsNullOrEmpty(updated) && DateTimeOffset.TryParse(updated, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out sentAt))
            {
                lines.Add("Recordatorios en la nube: " + Number(reminders, "pendientes") + " pendientes y " +
                    Number(reminders, "completados") + " completados (enviados el " +
                    sentAt.ToLocalTime().ToString("d MMM 'a las' HH:mm", AppTheme.Spanish) + ").");
            }
            else lines.Add("La nube todavía no tiene tus recordatorios.");
            if (!synced) lines.Add("Hay cambios pendientes de enviar: se reintentará automáticamente.");
            return String.Join("\n", lines);
        }

        private static Dictionary<string, object> Child(Dictionary<string, object> source, string name)
        {
            object value;
            return source != null && source.TryGetValue(name, out value) ? value as Dictionary<string, object> : null;
        }

        private static string Number(Dictionary<string, object> source, string name)
        {
            object value;
            return source != null && source.TryGetValue(name, out value) && value != null ?
                Convert.ToString(value, CultureInfo.InvariantCulture) : "0";
        }

        // ------------------------------------------------------------------ Utilidades de la ventana

        private static TextBlock FieldLabel(string text)
        {
            var label = AppTheme.Label(text, 12, AppTheme.Muted, FontWeights.SemiBold);
            label.Margin = new Thickness(0, 0, 0, 4);
            return label;
        }

        private void AddStatus(string message)
        {
            _status = AppTheme.Label(message ?? "", 13, AppTheme.Amber, FontWeights.Normal);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.Margin = new Thickness(0, 12, 0, 0);
            _status.Visibility = String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            if (message != null && message.StartsWith("Listo", StringComparison.Ordinal)) _status.Foreground = AppTheme.Mint;
            _layout.Children.Add(_status);
        }

        private void SetStatus(string message, Brush color)
        {
            if (_status == null) return;
            _status.Text = message;
            _status.Foreground = color;
            _status.Visibility = Visibility.Visible;
        }

        private DockPanel ButtonRow()
        {
            var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 16, 0, 0) };
            _layout.Children.Add(row);
            return row;
        }

        private void AddAction(DockPanel row, string text, Brush background, Brush foreground, Action onClick, bool isDefault)
        {
            var button = AppTheme.Button(text, background, foreground, onClick);
            button.IsDefault = isDefault;
            button.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            _actions.Add(button);
        }

        private bool Begin()
        {
            if (_working) return false;
            _working = true;
            foreach (Button button in _actions) button.IsEnabled = false;
            return true;
        }

        private void End()
        {
            _working = false;
            foreach (Button button in _actions) button.IsEnabled = true;
        }
    }
}
