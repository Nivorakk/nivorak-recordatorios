using System;
using System.Collections.Generic;
using System.IO;

namespace Nivorak
{
    internal static class ReminderStoreTests
    {
        private const string StoreFileName = "recordatorios.json";

        public static int Main(string[] args)
        {
            string root = args.Length == 0 ? Path.GetTempPath() : args[0];
            string directory = Path.Combine(Path.GetFullPath(root), "nivorak-prueba-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, StoreFileName);
            string backup = path + ".bak";
            try
            {
                var store = new ReminderStore(directory);
                Check(store.Load().Count == 0, "La primera apertura debe devolver una lista vacía.");
                Check(!Directory.Exists(directory), "Abrir una app sin datos no debe crear la carpeta.");

                string notes = "Mañana, a las 08:30.\r\nLleva la revisión de la presentación.\r\n" + new string('á', 20000);
                var firstClockChange = new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2));
                var secondClockChange = new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1));
                var items = new List<Reminder>
                {
                    new Reminder
                    {
                        Title = "Revisión 🦉", Notes = notes, Priority = Priority.Normal, IsDone = true,
                        CompletedAt = new DateTimeOffset(2026, 12, 3, 18, 45, 0, TimeSpan.FromHours(1))
                    },
                    new Reminder
                    {
                        Title = "Preparar presentación", Priority = Priority.Urgent, CreatedAt = firstClockChange,
                        StartsAt = secondClockChange, DurationMinutes = 45, CalendarEventId = "offlineevent",
                        PendingSync = CalendarSync.Save
                    },
                    new Reminder
                    {
                        Title = "Entregar versión final", Priority = Priority.Critical,
                        CalendarAccountId = "test-subject", CalendarEventId = "third",
                        PendingSync = CalendarSync.Remove, DeleteAfterSync = true
                    }
                };
                store.Save(items);
                var restored = new ReminderStore(directory).Load();
                Check(restored.Count == 3, "Los tres recordatorios deben recuperarse.");
                for (int i = 0; i < items.Count; i++)
                {
                    Reminder expected = items[i];
                    Reminder actual = restored[i];
                    Check(expected.Id == actual.Id && expected.Title == actual.Title &&
                        expected.Notes == actual.Notes && expected.Priority == actual.Priority &&
                        expected.IsDone == actual.IsDone && expected.CreatedAt.EqualsExact(actual.CreatedAt) &&
                        expected.DurationMinutes == actual.DurationMinutes &&
                        expected.CalendarAccountId == actual.CalendarAccountId &&
                        expected.CalendarEventId == actual.CalendarEventId && expected.PendingSync == actual.PendingSync &&
                        expected.DeleteAfterSync == actual.DeleteAfterSync, "Se deben conservar los campos del recordatorio.");
                }
                Check(restored[1].StartsAt.HasValue && restored[1].StartsAt.Value.EqualsExact(secondClockChange),
                    "Se debe conservar el desfase UTC de cada fecha.");
                Check(!restored[0].StartsAt.HasValue, "Un recordatorio sin fecha debe seguir sin fecha.");
                Check(Nullable.Equals(restored[0].CompletedAt, items[0].CompletedAt) &&
                    restored[0].CompletedAt.Value.EqualsExact(items[0].CompletedAt.Value),
                    "Se debe conservar la fecha de completado.");
                Check(!restored[1].CompletedAt.HasValue, "Un pendiente no debe tener fecha de completado.");

                // Los archivos de versiones anteriores no tienen «completado» y se deben seguir abriendo.
                string legacyDirectory = directory + "-antiguo";
                Directory.CreateDirectory(legacyDirectory);
                try
                {
                    File.WriteAllText(Path.Combine(legacyDirectory, StoreFileName),
                        "{\"version\":1,\"recordatorios\":[{\"id\":\"" + Guid.NewGuid().ToString("N") +
                        "\",\"titulo\":\"Antiguo\",\"notas\":\"\",\"prioridad\":2,\"hecho\":true," +
                        "\"creado\":\"2026-11-20T10:00:00.0000000+01:00\",\"inicio\":null,\"duracionMinutos\":30," +
                        "\"cuentaCalendar\":\"\",\"eventoCalendar\":\"\",\"sincronizacionPendiente\":0,\"borrarTrasSincronizar\":false}]}");
                    var legacy = new ReminderStore(legacyDirectory).Load();
                    Check(legacy.Count == 1 && legacy[0].IsDone && !legacy[0].CompletedAt.HasValue,
                        "Un archivo anterior a la fecha de completado se debe abrir sin ella.");
                }
                finally
                {
                    Directory.Delete(legacyDirectory, true);
                }

                string previous = File.ReadAllText(path);
                restored[0].Title = "Recordatorio editado";
                store.Save(restored);
                Check(File.ReadAllText(backup) == previous, "El respaldo debe conservar la versión previa.");
                string secondVersion = File.ReadAllText(path);
                restored.RemoveAt(1);
                store.Save(restored);
                Check(store.Load().Count == 2 && File.ReadAllText(backup) == secondVersion,
                    "Un segundo reemplazo debe actualizar los datos y el respaldo.");

                restored[0].Title = " ";
                ExpectIOException(() => store.Save(restored), "Un guardado inválido debe fallar.");
                Check(store.Load()[0].Title == "Recordatorio editado",
                    "El guardado fallido no debe sustituir los datos.");

                File.WriteAllText(path, secondVersion + "texto fuera del documento");
                ExpectIOException(() => store.Load(), "El contenido después del JSON debe detectarse.");

                const string broken = "{\"version\":1,\"recordatorios\":[";
                File.WriteAllText(path, broken);
                IOException corrupted = ExpectIOException(() => store.Load(), "Los datos corruptos deben detectarse.");
                Check(corrupted.Message.Contains(backup), "El error debe localizar el respaldo.");
                Check(File.ReadAllText(path) == broken && File.ReadAllText(backup) == secondVersion,
                    "La lectura fallida debe conservar los archivos.");
                File.Delete(path);
                ExpectIOException(() => store.Load(), "Faltar el archivo principal con respaldo no debe ocultar la pérdida.");

                Console.WriteLine("Pruebas de persistencia superadas.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    File.Delete(path);
                    File.Delete(backup);
                    Directory.Delete(directory);
                }
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static IOException ExpectIOException(Action action, string message)
        {
            try
            {
                action();
            }
            catch (IOException ex)
            {
                return ex;
            }
            throw new InvalidOperationException(message);
        }
    }
}
