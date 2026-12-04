using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Xml;

namespace Nivorak
{
    internal enum Priority
    {
        Normal,
        Urgent,
        Critical
    }

    internal enum CalendarSync
    {
        None,
        Save,
        Remove
    }

    internal sealed class Reminder
    {
        public Reminder()
        {
            Id = Guid.NewGuid().ToString("N");
            Title = String.Empty;
            Notes = String.Empty;
            CalendarAccountId = String.Empty;
            CalendarEventId = String.Empty;
            CreatedAt = DateTimeOffset.Now;
            DurationMinutes = 30;
        }

        public string Id { get; set; }
        public string Title { get; set; }
        public string Notes { get; set; }
        public Priority Priority { get; set; }
        public bool IsDone { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? StartsAt { get; set; }
        public int DurationMinutes { get; set; }
        public string CalendarAccountId { get; set; }
        public string CalendarEventId { get; set; }
        public CalendarSync PendingSync { get; set; }
        public bool DeleteAfterSync { get; set; }
        // Cuándo se marcó como hecho (null si está pendiente o se completó antes de la versión 1.0.4.0).
        public DateTimeOffset? CompletedAt { get; set; }
    }

    internal sealed class ReminderStore
    {
        private const int FormatVersion = 1;
        private readonly string directory;
        private readonly string filePath;
        private readonly string backupPath;

        public ReminderStore(string directory)
        {
            this.directory = Path.GetFullPath(directory);
            filePath = Path.Combine(this.directory, "recordatorios.json");
            backupPath = filePath + ".bak";
        }

        public string DataDirectory
        {
            get { return directory; }
        }

        public List<Reminder> Load()
        {
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var document = CreateSerializer().ReadObject(stream) as StoreDocument;
                    if (document == null || document.Version != FormatVersion || document.Reminders == null)
                    {
                        throw new InvalidDataException("El formato del archivo no es compatible.");
                    }

                    var reminders = new List<Reminder>(document.Reminders.Count);
                    foreach (var entry in document.Reminders)
                    {
                        if (entry == null)
                        {
                            throw new InvalidDataException("Hay un recordatorio vacío en el archivo.");
                        }
                        reminders.Add(entry.ToReminder());
                    }
                    Validate(reminders);
                    return reminders;
                }
            }
            catch (FileNotFoundException ex)
            {
                return OpenNewStore(ex);
            }
            catch (DirectoryNotFoundException ex)
            {
                return OpenNewStore(ex);
            }
            catch (Exception ex)
            {
                if (!IsStorageError(ex))
                {
                    throw;
                }
                throw CanNotRead(ex);
            }
        }

        public void Save(List<Reminder> reminders)
        {
            string temporaryPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Validate(reminders);
                var document = new StoreDocument
                {
                    Version = FormatVersion,
                    Reminders = reminders.ConvertAll(StoredReminder.FromReminder)
                };
                Directory.CreateDirectory(directory);
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    CreateSerializer().WriteObject(stream, document);
                    stream.Flush(true);
                }

                if (File.Exists(filePath))
                {
                    File.Replace(temporaryPath, filePath, backupPath);
                }
                else
                {
                    File.Move(temporaryPath, filePath);
                }
            }
            catch (Exception ex)
            {
                if (!IsStorageError(ex))
                {
                    throw;
                }
                throw new IOException("No se pudieron guardar los recordatorios en “" + directory +
                    "”. Comprueba los permisos y el espacio disponible e inténtalo de nuevo.", ex);
            }
            finally
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                    // La limpieza no debe sustituir el error de escritura.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        private List<Reminder> OpenNewStore(Exception cause)
        {
            if (File.Exists(backupPath))
            {
                throw CanNotRead(cause);
            }
            return new List<Reminder>();
        }

        private IOException CanNotRead(Exception cause)
        {
            string message = "No se pudo abrir el archivo de recordatorios “" + filePath + "”.";
            if (File.Exists(backupPath))
            {
                message += " Hay una copia anterior en “" + backupPath +
                    "”. Cierra la app y guarda una copia de los archivos antes de restaurarla.";
            }
            else
            {
                message += " Comprueba que tienes acceso a esa carpeta y conserva el archivo para recuperarlo.";
            }
            return new IOException(message, cause);
        }

        private static DataContractJsonSerializer CreateSerializer()
        {
            return new DataContractJsonSerializer(typeof(StoreDocument));
        }

        private static bool IsStorageError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException ||
                error is SecurityException || error is SerializationException ||
                error is XmlException || error is InvalidDataException;
        }

        private static void Validate(List<Reminder> reminders)
        {
            if (reminders == null)
            {
                throw new InvalidDataException("Falta la lista de recordatorios.");
            }

            var savedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in reminders)
            {
                Guid id;
                if (item == null ||
                    !Guid.TryParseExact(item.Id, "N", out id) ||
                    id == Guid.Empty ||
                    item.Id != id.ToString("N") ||
                    !savedIds.Add(item.Id) ||
                    String.IsNullOrWhiteSpace(item.Title) ||
                    !Enum.IsDefined(typeof(Priority), item.Priority) ||
                    !Enum.IsDefined(typeof(CalendarSync), item.PendingSync) ||
                    item.DurationMinutes < 0 ||
                    (item.StartsAt.HasValue && item.DurationMinutes == 0))
                {
                    throw new InvalidDataException("El archivo contiene datos de recordatorios no válidos.");
                }
            }
        }

        [DataContract]
        private sealed class StoreDocument
        {
            [DataMember(Name = "version", Order = 0, IsRequired = true)]
            public int Version { get; set; }

            [DataMember(Name = "recordatorios", Order = 1, IsRequired = true)]
            public List<StoredReminder> Reminders { get; set; }
        }

        [DataContract]
        private sealed class StoredReminder
        {
            [DataMember(Name = "id", Order = 0, IsRequired = true)]
            public string Id { get; set; }

            [DataMember(Name = "titulo", Order = 1, IsRequired = true)]
            public string Title { get; set; }

            [DataMember(Name = "notas", Order = 2)]
            public string Notes { get; set; }

            [DataMember(Name = "prioridad", Order = 3, IsRequired = true)]
            public Priority Priority { get; set; }

            [DataMember(Name = "hecho", Order = 4)]
            public bool IsDone { get; set; }

            [DataMember(Name = "creado", Order = 5, IsRequired = true)]
            public string CreatedAt { get; set; }

            [DataMember(Name = "inicio", Order = 6)]
            public string StartsAt { get; set; }

            [DataMember(Name = "duracionMinutos", Order = 7, IsRequired = true)]
            public int DurationMinutes { get; set; }

            [DataMember(Name = "cuentaCalendar", Order = 8)]
            public string CalendarAccountId { get; set; }

            [DataMember(Name = "eventoCalendar", Order = 9)]
            public string CalendarEventId { get; set; }

            [DataMember(Name = "sincronizacionPendiente", Order = 10)]
            public CalendarSync PendingSync { get; set; }

            [DataMember(Name = "borrarTrasSincronizar", Order = 11)]
            public bool DeleteAfterSync { get; set; }

            // Opcional: los archivos de versiones anteriores no lo tienen y se siguen leyendo igual.
            [DataMember(Name = "completado", Order = 12, EmitDefaultValue = false)]
            public string CompletedAt { get; set; }

            public Reminder ToReminder()
            {
                return new Reminder
                {
                    Id = Id,
                    Title = Title,
                    Notes = Notes ?? String.Empty,
                    Priority = Priority,
                    IsDone = IsDone,
                    CreatedAt = ParseDate(CreatedAt),
                    StartsAt = StartsAt == null ? (DateTimeOffset?)null : ParseDate(StartsAt),
                    DurationMinutes = DurationMinutes,
                    CalendarAccountId = CalendarAccountId ?? String.Empty,
                    CalendarEventId = CalendarEventId ?? String.Empty,
                    PendingSync = PendingSync,
                    DeleteAfterSync = DeleteAfterSync,
                    CompletedAt = CompletedAt == null ? (DateTimeOffset?)null : ParseDate(CompletedAt)
                };
            }

            public static StoredReminder FromReminder(Reminder reminder)
            {
                return new StoredReminder
                {
                    Id = reminder.Id,
                    Title = reminder.Title,
                    Notes = reminder.Notes ?? String.Empty,
                    Priority = reminder.Priority,
                    IsDone = reminder.IsDone,
                    CreatedAt = reminder.CreatedAt.ToString("o", CultureInfo.InvariantCulture),
                    StartsAt = reminder.StartsAt.HasValue
                        ? reminder.StartsAt.Value.ToString("o", CultureInfo.InvariantCulture)
                        : null,
                    DurationMinutes = reminder.DurationMinutes,
                    CalendarAccountId = reminder.CalendarAccountId ?? String.Empty,
                    CalendarEventId = reminder.CalendarEventId ?? String.Empty,
                    PendingSync = reminder.PendingSync,
                    DeleteAfterSync = reminder.DeleteAfterSync,
                    CompletedAt = reminder.CompletedAt.HasValue
                        ? reminder.CompletedAt.Value.ToString("o", CultureInfo.InvariantCulture)
                        : null
                };
            }

            private static DateTimeOffset ParseDate(string value)
            {
                DateTimeOffset date;
                if (!DateTimeOffset.TryParseExact(value, "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                {
                    throw new InvalidDataException("Hay una fecha de recordatorio con formato no válido.");
                }
                return date;
            }
        }
    }
}
