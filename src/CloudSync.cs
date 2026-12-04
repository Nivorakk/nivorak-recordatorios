using System;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Nivorak
{
    // Envío de los recordatorios a la nube (Worker de Cloudflare) para los avisos de Telegram.
    // Tras cada cambio y cada 35 segundos se compara la lista con la última enviada; si hay diferencias
    // se manda completa. Sin conexión se reintenta cada 2 minutos, también tras reiniciar la app.
    internal sealed partial class MainWindow
    {
        private static readonly TimeSpan CloudRetryDelay = TimeSpan.FromMinutes(2);

        private readonly CloudLink _cloud;
        private Button _telegramButton;
        private bool _cloudBusy;
        private bool _cloudAgain;
        private bool _cloudPending;
        private DateTime _cloudRetryAt;

        private async void SyncCloud()
        {
            await SyncCloudAsync();
        }

        private async Task<bool> SyncCloudAsync()
        {
            if (!_cloud.IsConfigured || _closingWindow) return true;
            if (_cloudBusy)
            {
                _cloudAgain = true;
                return false;
            }

            _cloudBusy = true;
            bool ok = false;
            try
            {
                do
                {
                    _cloudAgain = false;
                    ok = await _cloud.SyncAsync(_reminders, _closing.Token);
                } while (ok && _cloudAgain && !_closingWindow);
            }
            catch (OperationCanceledException) { ok = false; }
            catch (InvalidOperationException) { ok = false; }
            finally { _cloudBusy = false; }

            _cloudRetryAt = ok ? DateTime.MinValue : DateTime.Now + CloudRetryDelay;
            _cloudPending = !ok;
            if (!_closingWindow) RenderTelegramButton();
            return ok;
        }

        // Para la ventana de Telegram: espera a que termine un envío en curso y sincroniza.
        private async Task<bool> SyncCloudNowAsync()
        {
            while (_cloudBusy && !_closingWindow) await Task.Delay(150);
            return await SyncCloudAsync();
        }

        private void OpenTelegram()
        {
            string email = _outlook.IsConnected ? _outlook.AccountEmail : null;
            new TelegramDialog(this, _cloud, email, SyncCloudNowAsync).ShowDialog();
            RenderTelegramButton();
        }

        private void RenderTelegramButton()
        {
            if (_telegramButton == null) return;
            if (!_cloud.IsConfigured)
            {
                _telegramButton.Content = "Conectar Telegram";
                _telegramButton.ToolTip = "Recibe tu agenda y tus recordatorios en Telegram aunque el portátil esté apagado.";
            }
            else if (_cloudPending)
            {
                _telegramButton.Content = "Telegram · pendiente";
                _telegramButton.ToolTip = "Hay cambios que no se han podido enviar a la nube. Se reintentará automáticamente.";
            }
            else
            {
                _telegramButton.Content = "Telegram ✓";
                _telegramButton.ToolTip = "Avisos de Telegram activos. Tus recordatorios están al día en la nube.";
            }
        }
    }
}
