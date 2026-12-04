using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Nivorak
{
    internal sealed class OutlookCalendar : ICalendarService
    {
        private const string Graph = "https://graph.microsoft.com/v1.0/";
        private const string Events = Graph + "me/events";
        private const string ExternalIdPrefix = "ms:";
        private const string Marker = "String {77681eeb-92ad-410d-bef0-af2d88ea5dca} Name NivorakReminderId";
        private const string EventFields = "id,subject,isAllDay,isCancelled,start,end,isOrganizer,attendees,type,isDraft,isOnlineMeeting,hideAttendees";
        private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF";

        private static readonly string ExpandMarker =
            "singleValueExtendedProperties($filter=id eq '" + Marker + "')";
        private static readonly HttpMethod Patch = new HttpMethod("PATCH");
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private readonly MicrosoftSession session;

        public OutlookCalendar(string dataDirectory)
        {
            session = new MicrosoftSession(dataDirectory);
        }

        public bool IsConnected { get { return session.IsConnected; } }
        public string AccountId { get { return session.AccountId; } }
        public string AccountEmail { get { return session.AccountEmail; } }

        public Task ConnectAsync(string options, CancellationToken token)
        {
            return session.ConnectAsync(options, token);
        }

        public void Disconnect()
        {
            session.Disconnect();
        }

        public async Task<List<CalendarEvent>> ListDayAsync(DateTime localDay)
        {
            string account = GetAccount();
            var zone = TimeZoneInfo.Local;
            DateTimeOffset start = DayBoundary(localDay, zone);
            DateTimeOffset end = DayBoundary(localDay.AddDays(1), zone);
            if (start >= end)
                return new List<CalendarEvent>();

            string url = Graph + "me/calendarView?startDateTime=" + Encode(start.ToString("o", CultureInfo.InvariantCulture)) +
                "&endDateTime=" + Encode(end.ToString("o", CultureInfo.InvariantCulture)) +
                "&$select=" + EventFields + "&$expand=" + Encode(ExpandMarker) + "&$top=100";

            var items = await ListAsync(account, url).ConfigureAwait(false);
            var events = new List<CalendarEvent>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                string graphId = Text(item, "id");
                if (String.IsNullOrEmpty(graphId) || !seen.Add(graphId) || Flag(item, "isCancelled"))
                    continue;
                events.Add(ToCalendarEvent(graphId, item));
            }
            return events;
        }

        public async Task SaveEventAsync(string eventId, string title, string notes, DateTimeOffset start, DateTimeOffset end)
        {
            if (!IsLocalId(eventId) || String.IsNullOrWhiteSpace(title) || start >= end)
                throw new ArgumentException("El recordatorio necesita un título y una hora válidos.");

            string account = GetAccount();
            var fields = new Dictionary<string, object>
            {
                { "subject", title },
                { "body", new { contentType = "text", content = notes ?? String.Empty } },
                { "start", GraphDate(start) },
                { "end", GraphDate(end) }
            };
            var existing = await FindOwnedAsync(account, eventId).ConfigureAwait(false);
            if (existing == null)
            {
                var newEvent = new Dictionary<string, object>(fields)
                {
                    { "transactionId", eventId },
                    { "singleValueExtendedProperties", new[] { new { id = Marker, value = eventId } } }
                };
                using (var response = await SendAsync(account, HttpMethod.Post, Events, newEvent).ConfigureAwait(false))
                {
                    if (response.StatusCode != HttpStatusCode.Conflict)
                    {
                        CheckSuccess(response);
                        return;
                    }
                }
                existing = await FindOwnedAsync(account, eventId).ConfigureAwait(false);
                if (existing == null)
                    throw new InvalidOperationException("Outlook todavía no puede confirmar el evento. Vuelve a sincronizar en unos segundos.");
            }

            CheckEditable(existing);
            using (var response = await SendAsync(account, Patch,
                EventUrl(Text(existing, "id")), fields, ReadEtag(existing)).ConfigureAwait(false))
            {
                CheckSuccess(response);
            }
        }

        public async Task DeleteEventAsync(string eventId)
        {
            string account = GetAccount();
            Dictionary<string, object> existing;
            if (IsLocalId(eventId))
            {
                existing = await FindOwnedAsync(account, eventId).ConfigureAwait(false);
            }
            else if (eventId != null && eventId.StartsWith(ExternalIdPrefix, StringComparison.Ordinal) &&
                eventId.Length > ExternalIdPrefix.Length)
            {
                string graphId = eventId.Substring(ExternalIdPrefix.Length);
                existing = await GetEventAsync(account, graphId).ConfigureAwait(false);
                if (existing != null && GetMarker(existing) != null)
                    throw new InvalidOperationException("El evento está vinculado a un recordatorio. Actualiza la agenda antes de quitarlo.");
            }
            else
            {
                throw new ArgumentException("El identificador del evento de Outlook no es válido.");
            }

            if (existing == null)
                return;

            CheckEditable(existing);
            using (var response = await SendAsync(account, HttpMethod.Delete, EventUrl(Text(existing, "id")),
                null, ReadEtag(existing)).ConfigureAwait(false))
            {
                if (response.StatusCode != HttpStatusCode.NotFound && response.StatusCode != HttpStatusCode.Gone)
                    CheckSuccess(response);
            }
        }

        private async Task<Dictionary<string, object>> FindOwnedAsync(string account, string eventId)
        {
            string filter = "singleValueExtendedProperties/any(ep: ep/id eq '" + Marker + "' and ep/value eq '" + eventId + "')";
            string url = Events + "?$select=id&$filter=" + Encode(filter);
            var matches = await ListAsync(account, url).ConfigureAwait(false);
            if (matches.Count == 0)
                return null;
            if (matches.Count != 1)
                throw new InvalidOperationException("Outlook devolvió varios eventos vinculados al mismo recordatorio. Revísalos en Outlook.");

            var candidate = await GetEventAsync(account, Text(matches[0], "id")).ConfigureAwait(false);
            if (candidate != null && !String.Equals(eventId, GetMarker(candidate), StringComparison.Ordinal))
                throw new InvalidOperationException("El vínculo del evento de Outlook cambió. Actualiza la agenda antes de continuar.");
            return candidate;
        }

        private async Task<Dictionary<string, object>> GetEventAsync(string account, string graphId)
        {
            string url = EventUrl(graphId) + "?$select=" + EventFields + "&$expand=" + Encode(ExpandMarker);
            using (var response = await SendAsync(account, HttpMethod.Get, url).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone)
                    return null;
                CheckSuccess(response);
                var item = await ReadObjectAsync(response).ConfigureAwait(false);
                if (!String.Equals(Text(item, "id"), graphId, StringComparison.Ordinal))
                    throw new InvalidOperationException("Outlook devolvió un identificador distinto al evento solicitado.");
                return item;
            }
        }

        private async Task<List<Dictionary<string, object>>> ListAsync(string account, string url)
        {
            var items = new List<Dictionary<string, object>>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (!String.IsNullOrEmpty(url))
            {
                if (!visited.Add(url))
                    throw new InvalidOperationException("Outlook devolvió un enlace de página repetido. Actualiza la agenda.");
                using (var response = await SendAsync(account, HttpMethod.Get, url).ConfigureAwait(false))
                {
                    CheckSuccess(response);
                    var page = await ReadObjectAsync(response).ConfigureAwait(false);
                    IList values = Value(page, "value") as IList;
                    if (values == null)
                        throw InvalidResponse();
                    foreach (object value in values)
                    {
                        var item = value as Dictionary<string, object>;
                        if (item == null)
                            throw InvalidResponse();
                        items.Add(item);
                    }
                    url = Text(page, "@odata.nextLink");
                }
            }
            return items;
        }

        private async Task<HttpResponseMessage> SendAsync(string account, HttpMethod method, string url,
            object body = null, EntityTagHeaderValue etag = null)
        {
            Uri uri = GraphUri(url);
            string rejectedToken = null;
            for (int attempt = 0; ; attempt++)
            {
                CheckAccount(account);
                string token = await session.AccessTokenAsync(rejectedToken).ConfigureAwait(false);
                CheckAccount(account);

                using (var request = new HttpRequestMessage(method, uri))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    request.Headers.TryAddWithoutValidation("Prefer", "IdType=\"ImmutableId\"");
                    if (body != null)
                        request.Content = new StringContent(new JavaScriptSerializer().Serialize(body), Encoding.UTF8, "application/json");
                    if (etag != null)
                        request.Headers.IfMatch.Add(etag);

                    HttpResponseMessage response;
                    try
                    {
                        response = await Client.SendAsync(request).ConfigureAwait(false);
                    }
                    catch (HttpRequestException ex)
                    {
                        throw new InvalidOperationException("No se pudo contactar con Outlook. Comprueba la conexión e inténtalo de nuevo.", ex);
                    }
                    catch (TaskCanceledException ex)
                    {
                        throw new InvalidOperationException("Outlook tardó demasiado en responder. Inténtalo de nuevo.", ex);
                    }

                    try
                    {
                        CheckAccount(account);
                    }
                    catch (InvalidOperationException)
                    {
                        response.Dispose();
                        throw;
                    }
                    if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                    {
                        response.Dispose();
                        rejectedToken = token;
                        continue;
                    }
                    return response;
                }
            }
        }

        private string GetAccount()
        {
            string account = AccountId;
            if (String.IsNullOrEmpty(account))
                throw new InvalidOperationException("Conecta tu cuenta de Outlook para sincronizar el calendario.");
            return account;
        }

        private void CheckAccount(string account)
        {
            if (!String.Equals(account, AccountId, StringComparison.Ordinal))
                throw new InvalidOperationException("Cambió la cuenta de Outlook durante la operación. Actualiza la agenda.");
        }

        private static void CheckSuccess(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode)
                return;
            switch ((int)response.StatusCode)
            {
                case 401:
                    throw new InvalidOperationException("Outlook rechazó la sesión. Vuelve a conectar tu cuenta.");
                case 403:
                    throw new InvalidOperationException("Outlook no permite esta operación. Revisa el permiso Calendars.ReadWrite de la conexión.");
                case 404:
                case 410:
                    throw new InvalidOperationException("Outlook ya no encuentra el calendario o el evento. Actualiza la agenda.");
                case 409:
                case 412:
                    throw new InvalidOperationException("El evento de Outlook cambió durante la operación. Actualiza la agenda e inténtalo de nuevo.");
                case 429:
                    throw new InvalidOperationException("Outlook está limitando temporalmente las solicitudes. Vuelve a sincronizar más tarde.");
                default:
                    throw new InvalidOperationException("Outlook no pudo completar la operación (HTTP " +
                        ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ").");
            }
        }

        private static async Task<Dictionary<string, object>> ReadObjectAsync(HttpResponseMessage response)
        {
            string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            try
            {
                var document = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (document != null)
                    return document;
            }
            catch (ArgumentException ex)
            {
                throw InvalidResponse(ex);
            }
            catch (InvalidOperationException ex)
            {
                throw InvalidResponse(ex);
            }
            throw InvalidResponse();
        }

        private static InvalidOperationException InvalidResponse(Exception reason = null)
        {
            return new InvalidOperationException("Outlook devolvió una respuesta que la aplicación no pudo leer.", reason);
        }

        private static Uri GraphUri(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                !String.Equals(uri.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                !uri.AbsolutePath.StartsWith("/v1.0/", StringComparison.Ordinal))
                throw new InvalidOperationException("Outlook devolvió un enlace que no pertenece a Microsoft Graph.");
            return uri;
        }

        private static string EventUrl(string graphId)
        {
            if (String.IsNullOrEmpty(graphId) || graphId == "." || graphId == "..")
                throw InvalidResponse();
            return Events + "/" + Encode(graphId);
        }

        private static string Encode(string value)
        {
            return Uri.EscapeDataString(value);
        }

        private static DateTimeOffset DayBoundary(DateTime day, TimeZoneInfo zone)
        {
            DateTime midnight = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(midnight))
                midnight = midnight.AddMinutes(1);

            TimeSpan offset = zone.GetUtcOffset(midnight);
            if (zone.IsAmbiguousTime(midnight))
            {
                TimeSpan[] choices = zone.GetAmbiguousTimeOffsets(midnight);
                offset = choices[0] > choices[1] ? choices[0] : choices[1];
            }
            return new DateTimeOffset(midnight, offset);
        }

        private static object GraphDate(DateTimeOffset date)
        {
            return new
            {
                dateTime = date.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture),
                timeZone = "UTC"
            };
        }

        private static DateTimeOffset? ParseDate(Dictionary<string, object> item, string name)
        {
            var part = Value(item, name) as Dictionary<string, object>;
            if (part == null)
                return null;

            string date = Text(part, "dateTime");
            string zoneName = Text(part, "timeZone");
            DateTime result;
            if (DateTime.TryParseExact(date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
            {
                if (String.Equals(zoneName, "UTC", StringComparison.OrdinalIgnoreCase))
                    return new DateTimeOffset(result, TimeSpan.Zero);
                if (String.IsNullOrEmpty(zoneName))
                    return null;
                try
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
                    if (zone.IsInvalidTime(result) || zone.IsAmbiguousTime(result))
                        return null;
                    return new DateTimeOffset(result, zone.GetUtcOffset(result));
                }
                catch (TimeZoneNotFoundException) { return null; }
                catch (InvalidTimeZoneException) { return null; }
            }
            DateTimeOffset explicitOffset;
            if (DateTimeOffset.TryParseExact(date, new[] { DateFormat + "zzz", DateFormat + "'Z'" },
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out explicitOffset))
                return explicitOffset;
            return null;
        }

        private static CalendarEvent ToCalendarEvent(string graphId, Dictionary<string, object> item)
        {
            string subject = Text(item, "subject");
            return new CalendarEvent
            {
                Id = GetMarker(item) ?? ExternalIdPrefix + graphId,
                Title = String.IsNullOrWhiteSpace(subject) ? "Evento sin título" : subject,
                AllDay = Flag(item, "isAllDay"),
                Start = ParseDate(item, "start"),
                End = ParseDate(item, "end"),
                CanDelete = CanEdit(item)
            };
        }

        private static bool IsLocalId(string value)
        {
            Guid id;
            return Guid.TryParseExact(value, "N", out id) && id != Guid.Empty && value == id.ToString("N");
        }

        private static string GetMarker(Dictionary<string, object> item)
        {
            IList properties = Value(item, "singleValueExtendedProperties") as IList;
            if (properties == null)
                return null;
            foreach (object value in properties)
            {
                var property = value as Dictionary<string, object>;
                if (property != null && String.Equals(Text(property, "id"), Marker, StringComparison.OrdinalIgnoreCase))
                {
                    string marker = Text(property, "value");
                    if (IsLocalId(marker))
                        return marker;
                }
            }
            return null;
        }

        private static bool CanEdit(Dictionary<string, object> item)
        {
            IList attendees = Value(item, "attendees") as IList;
            return Flag(item, "isOrganizer") && attendees != null && attendees.Count == 0 &&
                !Flag(item, "isCancelled") && !Flag(item, "isDraft") && !Flag(item, "isOnlineMeeting") &&
                !Flag(item, "hideAttendees") && String.Equals(Text(item, "type"), "singleInstance", StringComparison.Ordinal);
        }

        private static void CheckEditable(Dictionary<string, object> item)
        {
            if (!CanEdit(item))
                throw new InvalidOperationException("Gestiona este evento desde Outlook. La app solo cambia citas propias, individuales y sin invitados.");
        }

        private static EntityTagHeaderValue ReadEtag(Dictionary<string, object> item)
        {
            EntityTagHeaderValue etag;
            return EntityTagHeaderValue.TryParse(Text(item, "@odata.etag"), out etag) ? etag : null;
        }

        private static object Value(Dictionary<string, object> item, string key)
        {
            object value;
            return item.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(Dictionary<string, object> item, string key)
        {
            return Value(item, key) as string;
        }

        private static bool Flag(Dictionary<string, object> item, string key)
        {
            object value = Value(item, key);
            return value is bool && (bool)value;
        }
    }
}
