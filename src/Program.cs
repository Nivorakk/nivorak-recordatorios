using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

namespace Nivorak
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            string dataPath = Environment.GetEnvironmentVariable("NIVORAK_DATA_DIR");
            if (string.IsNullOrWhiteSpace(dataPath))
                dataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NivorakRecordatorios");

            try
            {
                dataPath = Path.GetFullPath(dataPath);
                string key;
                using (var hash = SHA256.Create())
                    key = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(dataPath.ToUpperInvariant())))
                        .Replace('/', '_');

                bool ownsMutex;
                using (var mutex = new Mutex(true, @"Local\NivorakRecordatorios-" + key, out ownsMutex))
                {
                    if (!ownsMutex)
                    {
                        MessageBox.Show("La aplicación ya está abierta para este perfil de Windows.",
                            "nivorak recordatorios");
                        return;
                    }

                    Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
                    Thread.CurrentThread.CurrentUICulture = Thread.CurrentThread.CurrentCulture;
                    FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
                        new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("es-ES")));
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var store = new ReminderStore(dataPath);
                    app.Run(new MainWindow(store, new OutlookCalendar(dataPath), new GoogleCalendar(dataPath), store.Load()));
                }
            }
            catch (Exception error)
            {
                MessageBox.Show("No se pudo abrir nivorak recordatorios.\n\n" + error.Message,
                    "nivorak recordatorios", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
