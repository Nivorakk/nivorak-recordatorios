using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Nivorak
{
    internal sealed partial class MainWindow : Window
    {
        private readonly ReminderStore _store;
        private readonly ICalendarService _outlook;
        private readonly ICalendarService _google;
        private ICalendarService _calendar;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private readonly DispatcherTimer _timer;
        private List<Reminder> _reminders;
        private bool _showDone;
        private bool _busy;
        private bool _refreshAgain;
        private bool _closingWindow;
        private string _calendarStatus;
        private DateTime _agendaDay;
        private DateTime _lastRefresh;
        private List<CalendarEvent> _events = new List<CalendarEvent>();

        internal MainWindow(ReminderStore store, ICalendarService outlook, ICalendarService google, List<Reminder> reminders)
        {
            _store = store;
            _outlook = outlook;
            _google = google;
            _calendar = PreferredCalendar();
            _reminders = reminders;
            _cloud = new CloudLink(store.DataDirectory);
            Title = "nivorak recordatorios";
            Width = Math.Min(1380, SystemParameters.WorkArea.Width - 30);
            Height = Math.Min(850, SystemParameters.WorkArea.Height - 26);
            MinWidth = Math.Min(940, SystemParameters.WorkArea.Width);
            MinHeight = Math.Min(590, SystemParameters.WorkArea.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = AppTheme.Background;
            Foreground = AppTheme.Text;
            FontFamily = AppTheme.Font;
            FontSize = 14;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            BitmapImage image = AppTheme.Brand();
            if (image != null) Icon = image;
            Content = BuildDashboard(image);
            RenderBoard();
            RenderAgenda();

            PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    args.Handled = true;
                    EditReminder(null, Priority.Normal);
                }
            };
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
            _timer.Tick += delegate
            {
                if (_agendaDay != DateTime.Today || DateTime.Now - _lastRefresh >= TimeSpan.FromMinutes(3))
                    RefreshCalendar();
                if (DateTime.Now >= _cloudRetryAt) SyncCloud();
            };
            Loaded += delegate { _timer.Start(); RefreshCalendar(); SyncCloud(); };
            Closed += delegate
            {
                _closingWindow = true;
                _timer.Stop();
                _closing.Cancel();
            };
        }

        private void EditReminder(string id, Priority priority)
        {
            Reminder original = Find(id);
            if (id != null && original == null) return;
            string account = original == null ? null : original.CalendarAccountId;
            bool connected = _calendar.IsConnected &&
                (string.IsNullOrEmpty(account) || account == _calendar.AccountId);
            string calendar = !string.IsNullOrEmpty(account) ? CalendarNameFor(account) :
                _calendar.IsConnected ? ActiveCalendarName : null;
            var editor = new ReminderEditor(this, original, priority, connected, calendar);
            if (editor.ShowDialog() != true) return;
            original = Find(id);
            if (id != null && original == null) return;
            if (editor.DeleteRequested)
            {
                DeleteReminder(original);
                return;
            }

            Reminder edited = original == null ? new Reminder
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTimeOffset.Now
            } : Copy(original);
            edited.Title = editor.ReminderTitle;
            edited.Notes = editor.Notes;
            edited.Priority = editor.Priority;
            edited.StartsAt = editor.StartsAt;
            edited.DurationMinutes = editor.DurationMinutes;

            if (edited.StartsAt.HasValue)
            {
                if (edited.PendingSync == CalendarSync.Remove)
                {
                    Inform("Primero se debe quitar el evento anterior. Actualiza la agenda con la cuenta vinculada y vuelve a programar el recordatorio.");
                    return;
                }
                bool changed = original == null || original.Title != edited.Title || original.Notes != edited.Notes ||
                    !Nullable.Equals(original.StartsAt, edited.StartsAt) ||
                    original.DurationMinutes != edited.DurationMinutes;
                if (string.IsNullOrEmpty(edited.CalendarEventId))
                    edited.CalendarEventId = Guid.NewGuid().ToString("N");
                if (string.IsNullOrEmpty(edited.CalendarAccountId) && _calendar.IsConnected)
                    edited.CalendarAccountId = _calendar.AccountId;
                if (changed) edited.PendingSync = CalendarSync.Save;
            }
            else if (HasEvent(edited))
            {
                RemoveLink(edited, false);
            }
            else
            {
                ClearLink(edited);
            }

            if (Commit(original, edited))
            {
                if (original == null && _showDone)
                {
                    _showDone = false;
                    RenderBoard();
                }
                if (edited.PendingSync != CalendarSync.None) RefreshCalendar();
            }
        }

        private void SetDone(string id)
        {
            Reminder original = Find(id);
            if (original == null) return;
            Reminder edited = Copy(original);
            edited.IsDone = !edited.IsDone;
            edited.CompletedAt = edited.IsDone ? DateTimeOffset.Now : (DateTimeOffset?)null;
            if (Commit(original, edited) && edited.PendingSync != CalendarSync.None) RefreshCalendar();
        }

        private void DeleteReminder(Reminder original)
        {
            bool linked = HasEvent(original);
            string message = linked
                ? "¿Eliminar «" + original.Title + "» y quitar su evento de " + CalendarNameFor(original.CalendarAccountId) + "?"
                : "¿Eliminar «" + original.Title + "»?";
            if (!Confirm(message)) return;
            original = Find(original.Id);
            if (original == null) return;
            if (!HasEvent(original))
            {
                Commit(original, null);
                return;
            }
            Reminder item = Copy(original);
            RemoveLink(item, true);
            if (Commit(original, item)) RefreshCalendar();
        }

        private static bool HasEvent(Reminder item)
        {
            return !string.IsNullOrEmpty(item.CalendarAccountId) && !string.IsNullOrEmpty(item.CalendarEventId);
        }

        private string ActiveCalendarName
        {
            get { return _calendar == _outlook ? "Outlook" : "Google Calendar"; }
        }

        private ICalendarService PreferredCalendar()
        {
            return _outlook.IsConnected || !_google.IsConnected ? _outlook : _google;
        }

        private static string CalendarNameFor(string account)
        {
            return account.StartsWith("outlook:", StringComparison.Ordinal) ? "Outlook" : "Google Calendar";
        }

        private static void RemoveLink(Reminder item, bool deleteAfter)
        {
            item.StartsAt = null;
            item.PendingSync = CalendarSync.Remove;
            item.DeleteAfterSync = deleteAfter;
        }

        private static void ClearLink(Reminder item)
        {
            item.CalendarAccountId = "";
            item.CalendarEventId = "";
            item.PendingSync = CalendarSync.None;
            item.DeleteAfterSync = false;
        }

        private Reminder Find(string id)
        {
            return id == null ? null : _reminders.FirstOrDefault(item => item.Id == id);
        }

        private static Reminder Copy(Reminder item)
        {
            return new Reminder
            {
                Id = item.Id,
                Title = item.Title,
                Notes = item.Notes,
                Priority = item.Priority,
                IsDone = item.IsDone,
                CreatedAt = item.CreatedAt,
                StartsAt = item.StartsAt,
                DurationMinutes = item.DurationMinutes,
                CalendarAccountId = item.CalendarAccountId,
                CalendarEventId = item.CalendarEventId,
                PendingSync = item.PendingSync,
                DeleteAfterSync = item.DeleteAfterSync,
                CompletedAt = item.CompletedAt
            };
        }

        private bool Commit(Reminder original, Reminder replacement, bool showError = true)
        {
            var next = new List<Reminder>(_reminders);
            int index = original == null ? -1 : next.IndexOf(original);
            if (original != null && index < 0) return false;
            if (replacement == null) next.RemoveAt(index);
            else if (index < 0) next.Add(replacement);
            else next[index] = replacement;
            try
            {
                _store.Save(next);
            }
            catch (Exception error)
            {
                if (showError) Inform(error.Message);
                else _calendarStatus = "Se reintentará guardar el estado de sincronización. " + error.Message;
                return false;
            }
            _reminders = next;
            RenderBoard();
            RenderAgenda();
            SyncCloud();
            return true;
        }

        private async void RefreshCalendar()
        {
            if (_closingWindow) return;
            if (_busy)
            {
                _refreshAgain = true;
                return;
            }

            if (_agendaDay != DateTime.Today)
            {
                _agendaDay = DateTime.Today;
                _events.Clear();
            }
            _lastRefresh = DateTime.Now;
            if (!_calendar.IsConnected)
            {
                RenderAgenda();
                CreateDailySummaryIfDue(false);
                return;
            }

            bool agendaLoaded = false;
            _busy = true;
            _calendarStatus = "";
            RenderAgenda();
            try
            {
                foreach (Reminder entry in _reminders.Where(item => item.PendingSync != CalendarSync.None).ToList())
                {
                    if (_closingWindow) return;
                    Reminder pending = Find(entry.Id);
                    if (pending == null || pending.PendingSync == CalendarSync.None) continue;
                    if (pending.PendingSync == CalendarSync.Save && string.IsNullOrEmpty(pending.CalendarAccountId))
                    {
                        Reminder assigned = Copy(pending);
                        assigned.CalendarAccountId = _calendar.AccountId;
                        if (!Commit(pending, assigned, false)) continue;
                        pending = assigned;
                    }
                    if (pending.CalendarAccountId != _calendar.AccountId)
                    {
                        _calendarStatus = "Hay cambios pendientes para otra cuenta de calendario.";
                        continue;
                    }
                    try
                    {
                        Reminder synced = Copy(pending);
                        synced.PendingSync = CalendarSync.None;
                        if (pending.PendingSync == CalendarSync.Save)
                        {
                            DateTimeOffset start = pending.StartsAt.Value;
                            await _calendar.SaveEventAsync(pending.CalendarEventId, pending.Title, pending.Notes,
                                start, start.AddMinutes(pending.DurationMinutes));
                        }
                        else
                        {
                            await _calendar.DeleteEventAsync(pending.CalendarEventId);
                            ClearLink(synced);
                        }
                        if (_closingWindow) return;
                        Commit(pending, pending.DeleteAfterSync ? null : synced, false);
                    }
                    catch (Exception error)
                    {
                        _calendarStatus = "Cambios pendientes. " + error.Message;
                        if (!_calendar.IsConnected) return;
                    }
                }
                if (_closingWindow) return;
                _events = await _calendar.ListDayAsync(_agendaDay);
                agendaLoaded = true;
            }
            catch (Exception error)
            {
                _calendarStatus = "No se pudo actualizar la agenda. " + error.Message;
            }
            finally
            {
                if (!_calendar.IsConnected) _events.Clear();
                CreateDailySummaryIfDue(agendaLoaded && _calendar.IsConnected);
                EndCalendarOperation();
            }
        }

        private async void ConnectCalendar()
        {
            if (_busy || _closingWindow) return;
            if (_calendar.IsConnected)
            {
                ICalendarService connected = _calendar;
                if (Confirm("¿Desconectar " + ActiveCalendarName + " (" + _calendar.AccountEmail +
                    ") de esta app? Tus recordatorios seguirán guardados en este equipo.") &&
                    !_busy && _calendar == connected && connected.IsConnected)
                {
                    try
                    {
                        connected.Disconnect();
                        _calendar = PreferredCalendar();
                        _events.Clear();
                        _calendarStatus = "";
                        RefreshCalendar();
                    }
                    catch (Exception error) { Inform(error.Message); }
                }
                return;
            }

            var outlookDialog = new OutlookSetupDialog(this);
            if (outlookDialog.ShowDialog() != true) return;
            ICalendarService selected = _outlook;
            string options = outlookDialog.ClientId;
            if (outlookDialog.UseGoogle)
            {
                selected = _google;
                if (!selected.IsConnected)
                {
                    if (!ShowGoogleCalendarSetup()) return;
                    var chooser = new OpenFileDialog
                    {
                        Title = "Selecciona el JSON de cliente OAuth de escritorio de Google",
                        Filter = "Cliente OAuth de Google (*.json)|*.json",
                        CheckFileExists = true
                    };
                    if (chooser.ShowDialog(this) != true) return;
                    options = chooser.FileName;
                }
            }
            if (_busy || _calendar.IsConnected) return;
            _busy = true;
            _calendarStatus = "Completa el acceso en tu navegador.";
            RenderAgenda();
            try
            {
                if (!selected.IsConnected) await selected.ConnectAsync(options, _closing.Token);
                _calendar = selected;
                _events.Clear();
                _calendarStatus = "";
                _refreshAgain = true;
            }
            catch (OperationCanceledException) { _calendarStatus = "Conexión cancelada."; }
            catch (Exception error) { _calendarStatus = error.Message; }
            finally { EndCalendarOperation(); }
        }

        private bool ShowGoogleCalendarSetup()
        {
            var window = new Window
            {
                Title = "Conectar Google Calendar",
                Owner = this,
                Width = 485,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = AppTheme.Panel,
                FontFamily = AppTheme.Font,
                UseLayoutRounding = true
            };
            var layout = new StackPanel { Margin = new Thickness(22) };
            layout.Children.Add(AppTheme.Label(window.Title, 24, AppTheme.Text, FontWeights.SemiBold));
            var text = AppTheme.Label(
                "Selecciona el archivo JSON de un cliente OAuth de escritorio de Google Cloud. Después, autoriza tu cuenta en el navegador.",
                14, AppTheme.Muted, FontWeights.Normal);
            text.Margin = new Thickness(0, 9, 0, 11);
            layout.Children.Add(text);
            var link = AppTheme.Button("Ver la guía de Google", Brushes.Transparent, AppTheme.Cyan, delegate
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://developers.google.com/workspace/guides/create-credentials#desktop-app")
                    { UseShellExecute = true });
                }
                catch (Exception error) { Inform(error.Message); }
            });
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.Padding = new Thickness(0, 5, 7, 5);
            layout.Children.Add(link);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 13, 0, 0)
            };
            var cancel = AppTheme.Button("Cancelar", AppTheme.Card, AppTheme.Text, null);
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(cancel);
            var select = AppTheme.Button("Elegir archivo JSON", AppTheme.Cyan, AppTheme.CyanInk,
                delegate { window.DialogResult = true; });
            select.IsDefault = true;
            buttons.Children.Add(select);
            layout.Children.Add(buttons);
            window.Content = layout;
            return window.ShowDialog() == true;
        }

        private async void DeleteCalendarEvent(CalendarEvent item)
        {
            if (_busy || !_calendar.IsConnected || !item.CanDelete) return;
            if (!Confirm("¿Quitar «" + item.Title + "» de " + ActiveCalendarName + "?")) return;
            if (_busy || !_calendar.IsConnected) return;
            Reminder linked = _reminders.FirstOrDefault(entry => entry.CalendarAccountId == _calendar.AccountId &&
                entry.CalendarEventId == item.Id);
            if (linked != null)
            {
                Reminder change = Copy(linked);
                RemoveLink(change, linked.DeleteAfterSync);
                if (Commit(linked, change)) RefreshCalendar();
                return;
            }

            _busy = true;
            RenderAgenda();
            try
            {
                await _calendar.DeleteEventAsync(item.Id);
                _events.Remove(item);
                _refreshAgain = true;
            }
            catch (Exception error) { _calendarStatus = error.Message; }
            finally { EndCalendarOperation(); }
        }

        private void EndCalendarOperation()
        {
            _busy = false;
            if (_closingWindow) return;
            RenderAgenda();
            if (!_refreshAgain) return;
            _refreshAgain = false;
            RefreshCalendar();
        }

        private bool Confirm(string text)
        {
            return MessageBox.Show(this, text, Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        private void Inform(string text)
        {
            if (!_closingWindow) MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
