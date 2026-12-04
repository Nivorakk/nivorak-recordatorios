using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Nivorak
{
    // Resumen diario: la primera vez que la app actualiza la agenda cada mañana crea un
    // recordatorio «Agenda de hoy» con los eventos del calendario y los recordatorios pendientes.
    internal sealed partial class MainWindow
    {
        internal const string SummaryTitlePrefix = "Agenda de hoy";
        private const string SummaryMarkerFile = "resumen-diario.txt";
        private const int SummaryEarliestHour = 5;
        private const int SummaryNotesLimit = 3900;
        private static readonly TimeSpan SummaryCalendarWait = TimeSpan.FromMinutes(15);

        private DateTime _summaryDay;
        private DateTime? _summaryWaitingSince;

        private void CreateDailySummaryIfDue(bool agendaLoaded)
        {
            if (_closingWindow) return;
            DateTime today = DateTime.Today;
            if (_summaryDay == today || _agendaDay != today) return;

            // Si la app se queda abierta por la noche, el resumen se espera hasta la mañana.
            if (DateTime.Now.Hour < SummaryEarliestHour) return;

            string markerPath = Path.Combine(_store.DataDirectory, SummaryMarkerFile);
            string previousId;
            DateTime lastDay = ReadSummaryMarker(markerPath, out previousId);
            if (lastDay == today || _reminders.Any(item => IsSummary(item) && item.CreatedAt.LocalDateTime.Date == today))
            {
                _summaryDay = today;
                return;
            }

            // Al encender el portátil la red puede tardar un poco: se espera a que el calendario
            // responda y, si no lo hace en unos minutos, se crea el resumen sin los eventos.
            if (_calendar.IsConnected && !agendaLoaded)
            {
                if (!_summaryWaitingSince.HasValue || _summaryWaitingSince.Value.Date != today)
                    _summaryWaitingSince = DateTime.Now;
                if (DateTime.Now - _summaryWaitingSince.Value < SummaryCalendarWait) return;
            }

            var summary = new Reminder
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTimeOffset.Now,
                Title = SummaryTitlePrefix + " · " + AppTheme.DayLabel(today),
                Notes = BuildSummaryNotes(agendaLoaded),
                Priority = Priority.Normal
            };
            if (!Commit(null, summary, false)) return;
            _summaryDay = today;
            _summaryWaitingSince = null;
            WriteSummaryMarker(markerPath, today, summary.Id);

            // El resumen del día anterior ya no sirve: se marca como hecho para no acumularlos.
            Reminder previous = Find(previousId);
            if (previous != null && !previous.IsDone && previous.PendingSync == CalendarSync.None)
            {
                Reminder done = Copy(previous);
                done.IsDone = true;
                done.CompletedAt = DateTimeOffset.Now;
                Commit(previous, done, false);
            }
        }

        private string BuildSummaryNotes(bool agendaLoaded)
        {
            var text = new StringBuilder();
            bool connected = _calendar.IsConnected;
            text.Append("Eventos de hoy");
            if (connected) text.Append(" (" + ActiveCalendarName + ")");
            text.AppendLine(":");

            var eventIds = new HashSet<string>(StringComparer.Ordinal);
            if (!connected)
            {
                text.AppendLine("• No hay ningún calendario conectado.");
            }
            else if (!agendaLoaded)
            {
                text.AppendLine("• No se pudo leer el calendario. Revisa la agenda de la app.");
            }
            else if (_events.Count == 0)
            {
                text.AppendLine("• No tienes eventos hoy.");
            }
            else
            {
                foreach (CalendarEvent item in _events.OrderBy(entry => entry.AllDay ? 0 : 1).ThenBy(entry => entry.Start))
                {
                    if (!string.IsNullOrEmpty(item.Id)) eventIds.Add(item.Id);
                    string title = string.IsNullOrWhiteSpace(item.Title) ? "(Sin título)" : item.Title.Trim();
                    text.AppendLine("• " + SummaryEventTime(item) + "  " + title);
                }
            }

            // Los recordatorios que ya aparecen como evento de hoy no se repiten.
            List<Reminder> pending = _reminders
                .Where(item => !item.IsDone && !item.DeleteAfterSync && !IsSummary(item) &&
                    (string.IsNullOrEmpty(item.CalendarEventId) || !eventIds.Contains(item.CalendarEventId)))
                .OrderByDescending(item => item.Priority)
                .ThenBy(item => item.StartsAt.HasValue ? 0 : 1)
                .ThenBy(item => item.StartsAt)
                .ThenBy(item => item.CreatedAt)
                .ToList();

            text.AppendLine();
            text.AppendLine("Recordatorios pendientes (" + pending.Count + "):");
            if (pending.Count == 0) text.AppendLine("• No tienes recordatorios pendientes.");
            foreach (Reminder item in pending)
            {
                string line = "• [" + AppTheme.PriorityName(item.Priority) + "] " + item.Title.Trim();
                if (item.StartsAt.HasValue)
                    line += " · " + item.StartsAt.Value.ToLocalTime().ToString("d MMM HH:mm", AppTheme.Spanish);
                if (text.Length + line.Length > SummaryNotesLimit)
                {
                    text.AppendLine("• …y más en la app.");
                    break;
                }
                text.AppendLine(line);
            }
            return text.ToString().TrimEnd();
        }

        private string SummaryEventTime(CalendarEvent item)
        {
            if (item.AllDay || !item.Start.HasValue) return "Todo el día";
            string time = item.Start.Value.ToLocalTime().ToString("HH:mm", AppTheme.Spanish);
            if (item.End.HasValue)
            {
                DateTime end = item.End.Value.LocalDateTime;
                time += "–" + end.ToString(end.Date == _agendaDay ? "HH:mm" : "d MMM HH:mm", AppTheme.Spanish);
            }
            return time;
        }

        internal static bool IsSummary(Reminder item)
        {
            return item.Title != null && item.Title.StartsWith(SummaryTitlePrefix + " · ", StringComparison.Ordinal) &&
                !item.StartsAt.HasValue;
        }

        private static DateTime ReadSummaryMarker(string path, out string reminderId)
        {
            reminderId = null;
            try
            {
                string[] parts = File.ReadAllText(path, Encoding.UTF8).Trim().Split(';');
                DateTime day;
                if (parts.Length >= 1 && DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out day))
                {
                    if (parts.Length >= 2) reminderId = parts[1];
                    return day.Date;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            return DateTime.MinValue;
        }

        private static void WriteSummaryMarker(string path, DateTime day, string reminderId)
        {
            try
            {
                File.WriteAllText(path, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ";" + reminderId,
                    new UTF8Encoding(false));
            }
            catch (IOException)
            {
                // Si no se puede guardar la marca, el título del recordatorio evita duplicarlo hoy.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
