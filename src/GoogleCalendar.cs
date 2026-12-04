using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Nivorak
{
    internal sealed class CalendarEvent
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public bool AllDay { get; set; }
        public DateTimeOffset? Start { get; set; }
        public DateTimeOffset? End { get; set; }
        public bool CanDelete { get; set; }
    }

    internal sealed class GoogleCalendar : ICalendarService
    {
        private const string Events = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
        private const string CalendarScope = "https://www.googleapis.com/auth/calendar.events.owned";
        private const string EventMarker = "nivorakReminderId";
        private const string ChangeFields = "id,status,etag,eventType,organizer(self),attendees(self),attendeesOmitted,locked,recurringEventId,recurrence,start(date),extendedProperties(private)";
        private const string DayFields = "nextPageToken,items(id,summary,eventType,organizer(self),attendees(self),attendeesOmitted,locked,start,end)";
        private static readonly byte[] TokenPurpose = Encoding.UTF8.GetBytes("Nivorak Google Calendar 1");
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

        private readonly string tokenFile;
        private readonly object sessionLock = new object();
        private readonly SemaphoreSlim tokenLock = new SemaphoreSlim(1);
        private volatile CalendarSession session;
        private long connectionVersion;

        public GoogleCalendar(string dataDirectory)
        {
            tokenFile = Path.Combine(dataDirectory, "google-calendar.dat");
            if (ServicePointManager.SecurityProtocol != (SecurityProtocolType)0)
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            try
            {
                if (File.Exists(tokenFile))
                {
                    byte[] unprotected = ProtectedData.Unprotect(File.ReadAllBytes(tokenFile),
                        TokenPurpose, DataProtectionScope.CurrentUser);
                    var saved = new JavaScriptSerializer().Deserialize<CalendarSession>(Encoding.UTF8.GetString(unprotected));
                    if (saved != null && !String.IsNullOrWhiteSpace(saved.RefreshToken) &&
                        !String.IsNullOrWhiteSpace(saved.ClientId) && !String.IsNullOrWhiteSpace(saved.AccountId))
                    {
                        session = saved;
                    }
                }
            }
            catch (CryptographicException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        public bool IsConnected { get { return session != null; } }

        public string AccountId
        {
            get { CalendarSession current = session; return current == null ? null : current.AccountId; }
        }

        public string AccountEmail
        {
            get { CalendarSession current = session; return current == null ? null : current.Email; }
        }

        public async Task ConnectAsync(string desktopCredentialsJsonPath, CancellationToken cancellationToken)
        {
            CalendarSession candidate = ReadDesktopCredentials(desktopCredentialsJsonPath);
            long version;
            lock (sessionLock) version = ++connectionVersion;

            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(4));
                try
                {
                    await AuthorizeAsync(candidate, deadline.Token).ConfigureAwait(false);
                    lock (sessionLock)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        if (version != connectionVersion) throw new OperationCanceledException();
                        SaveSession(candidate);
                        session = candidate;
                    }
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested)
                        throw new InvalidOperationException("Se agotó el tiempo de autorización. Prueba a conectar Google Calendar de nuevo.");
                    throw;
                }
            }
        }

        public void Disconnect()
        {
            lock (sessionLock)
            {
                try
                {
                    if (File.Exists(tokenFile)) File.Delete(tokenFile);
                }
                catch (IOException)
                {
                    throw new InvalidOperationException("Windows no pudo quitar el acceso guardado en este equipo.");
                }
                catch (UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("Windows no pudo quitar el acceso guardado en este equipo.");
                }

                ++connectionVersion;
                session = null;
            }
        }

        public async Task<List<CalendarEvent>> ListDayAsync(DateTime localDay)
        {
            CalendarSession current = RequireSession();
            DateTime date = localDay.Date;
            DateTime tomorrow = date.AddDays(1);
            DateTimeOffset starts = LocalBoundary(date);
            DateTimeOffset ends = LocalBoundary(tomorrow);

            // Google compares all-day entries using the calendar's zone. Widen the
            // API window to allow for a different zone and then filter locally.
            string query = "?singleEvents=true&showDeleted=false&orderBy=startTime&maxResults=250&fields=" +
                Escape(DayFields) + "&timeMin=" + Escape(Timestamp(starts.AddHours(-26))) +
                "&timeMax=" + Escape(Timestamp(ends.AddHours(26)));

            var events = new List<CalendarEvent>();
            string pageToken = null;
            do
            {
                string url = Events + query;
                if (!String.IsNullOrEmpty(pageToken)) url += "&pageToken=" + Escape(pageToken);
                using (HttpResponseMessage response = await SendCalendarAsync(current, HttpMethod.Get, url).ConfigureAwait(false))
                {
                    RequireSuccess(response);
                    var page = await ReadJsonAsync(response).ConfigureAwait(false);
                    foreach (var entry in Items(page, "items"))
                    {
                        CalendarEvent item = ReadEvent(entry, date, tomorrow, starts, ends);
                        if (item != null) events.Add(item);
                    }

                    pageToken = StringValue(page, "nextPageToken");
                }
            }
            while (!String.IsNullOrEmpty(pageToken));

            return events.OrderBy(item => !item.AllDay).ThenBy(item => item.Start).ToList();
        }

        public async Task SaveEventAsync(string eventId, string title, string notes, DateTimeOffset start, DateTimeOffset end)
        {
            CalendarSession current = RequireSession();
            Guid guid;
            if (!Guid.TryParseExact(eventId, "N", out guid) || guid.ToString("N") != eventId)
                throw new ArgumentException("El identificador del recordatorio no es válido.");
            if (end <= start) throw new ArgumentException("La hora de fin debe ser posterior a la de inicio.");

            var body = new Dictionary<string, object>
            {
                { "id", eventId },
                { "summary", title },
                { "description", WebUtility.HtmlEncode(notes ?? String.Empty)
                    .Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "<br>") },
                { "start", new { dateTime = Timestamp(start) } },
                { "end", new { dateTime = Timestamp(end) } },
                { "extendedProperties", new Dictionary<string, object>
                    {
                        { "private", new Dictionary<string, string> { { EventMarker, eventId } } }
                    }
                }
            };

            string eventUrl = Events + "/" + Escape(eventId);
            using (HttpResponseMessage response = await SendCalendarAsync(current, HttpMethod.Post,
                Events + "?sendUpdates=none", body).ConfigureAwait(false))
            {
                if (response.StatusCode != HttpStatusCode.Conflict)
                {
                    RequireSuccess(response);
                    return;
                }
            }

            var item = await GetEventAsync(current, eventUrl).ConfigureAwait(false);
            if (item == null)
                throw new InvalidOperationException("El evento de Google Calendar se eliminó. Quita su programación y vuelve a añadirla desde el recordatorio.");

            if (!CanDelete(item) || StringValue(item, "recurringEventId") != null ||
                HasElements(item, "recurrence") ||
                StringValue(ObjectValue(item, "start"), "date") != null ||
                StringValue(ObjectValue(ObjectValue(item, "extendedProperties"), "private"), EventMarker) != eventId)
            {
                throw new InvalidOperationException("El evento cambió en Google Calendar. Revísalo allí antes de volver a guardarlo.");
            }

            body.Remove("id");
            body.Remove("extendedProperties");
            using (HttpResponseMessage response = await SendCalendarAsync(current, Patch, eventUrl +
                "?sendUpdates=none", body, RequireETag(item)).ConfigureAwait(false))
            {
                RequireSuccess(response);
            }
        }

        public async Task DeleteEventAsync(string eventId)
        {
            CalendarSession current = RequireSession();
            if (String.IsNullOrWhiteSpace(eventId)) throw new ArgumentException("Falta el identificador del evento.");

            string eventUrl = Events + "/" + Escape(eventId);
            var item = await GetEventAsync(current, eventUrl).ConfigureAwait(false);
            if (item == null) return;
            if (!CanDelete(item) || HasElements(item, "recurrence"))
                throw new InvalidOperationException("Gestiona este evento en Google Calendar porque es un evento especial, de otra persona o con invitados.");

            using (HttpResponseMessage response = await SendCalendarAsync(current, HttpMethod.Delete, eventUrl +
                "?sendUpdates=none", null, RequireETag(item)).ConfigureAwait(false))
            {
                if (!IsMissing(response.StatusCode)) RequireSuccess(response);
            }
        }

        private async Task<Dictionary<string, object>> GetEventAsync(CalendarSession current, string eventUrl)
        {
            using (HttpResponseMessage response = await SendCalendarAsync(current, HttpMethod.Get,
                eventUrl + "?fields=" + Escape(ChangeFields)).ConfigureAwait(false))
            {
                if (IsMissing(response.StatusCode)) return null;
                RequireSuccess(response);
                var item = await ReadJsonAsync(response).ConfigureAwait(false);
                return StringValue(item, "status") == "cancelled" ? null : item;
            }
        }

        private static CalendarEvent ReadEvent(Dictionary<string, object> entry, DateTime date,
            DateTime tomorrow, DateTimeOffset starts, DateTimeOffset ends)
        {
            string id = StringValue(entry, "id");
            if (String.IsNullOrEmpty(id)) return null;

            string dateStart = StringValue(ObjectValue(entry, "start"), "date");
            string dateEnd = StringValue(ObjectValue(entry, "end"), "date");
            bool allDay = !String.IsNullOrEmpty(dateStart);
            DateTimeOffset? start = null;
            DateTimeOffset? end = null;

            if (allDay)
            {
                DateTime allDayStart;
                DateTime allDayEnd;
                if (!DateTime.TryParseExact(dateStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out allDayStart) ||
                    !DateTime.TryParseExact(dateEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out allDayEnd) ||
                    allDayStart >= tomorrow || allDayEnd <= date)
                {
                    return null;
                }
            }
            else
            {
                start = ReadTimestamp(ObjectValue(entry, "start"));
                end = ReadTimestamp(ObjectValue(entry, "end"));
                if (!start.HasValue || start.Value >= ends) return null;
                bool overlaps = end.HasValue && end.Value > start.Value ?
                    end.Value > starts : start.Value >= starts;
                if (!overlaps) return null;
            }

            string title = StringValue(entry, "summary");
            return new CalendarEvent
            {
                Id = id,
                Title = String.IsNullOrWhiteSpace(title) ? "Evento sin título" : title,
                AllDay = allDay,
                Start = start,
                End = end,
                CanDelete = CanDelete(entry)
            };
        }

        private static bool CanDelete(Dictionary<string, object> item)
        {
            string eventType = StringValue(item, "eventType") ?? "default";
            return eventType == "default" && !IsTrue(item, "locked") && !IsTrue(item, "attendeesOmitted") &&
                IsTrue(ObjectValue(item, "organizer"), "self") &&
                !Items(item, "attendees").Any(attendee => !IsTrue(attendee, "self"));
        }

        private static string RequireETag(Dictionary<string, object> item)
        {
            string eTag = StringValue(item, "etag");
            if (String.IsNullOrEmpty(eTag))
                throw new InvalidOperationException("Google Calendar no devolvió la versión del evento. Actualiza el resumen e inténtalo de nuevo.");
            return eTag;
        }

        private static bool IsMissing(HttpStatusCode status)
        {
            return status == HttpStatusCode.NotFound || status == HttpStatusCode.Gone;
        }

        private static DateTimeOffset LocalBoundary(DateTime value)
        {
            DateTime boundary = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            TimeZoneInfo zone = TimeZoneInfo.Local;
            while (zone.IsInvalidTime(boundary)) boundary = boundary.AddMinutes(1);
            TimeSpan offset = zone.IsAmbiguousTime(boundary) ?
                zone.GetAmbiguousTimeOffsets(boundary).Max() : zone.GetUtcOffset(boundary);
            return new DateTimeOffset(boundary, offset);
        }

        private static DateTimeOffset? ReadTimestamp(Dictionary<string, object> data)
        {
            DateTimeOffset timestamp;
            if (DateTimeOffset.TryParse(StringValue(data, "dateTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out timestamp)) return timestamp.ToLocalTime();
            return null;
        }

        private static async Task AuthorizeAsync(CalendarSession candidate, CancellationToken cancellationToken)
        {
            string verifier = RandomValue();
            string state = RandomValue();
            string challenge;
            using (SHA256 hash = SHA256.Create()) challenge = Base64Url(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            string redirect;
            string code;
            try
            {
                listener.Start();
                var bind = (IPEndPoint)listener.LocalEndpoint;
                redirect = "http://127.0.0.1:" + bind.Port.ToString(CultureInfo.InvariantCulture) + "/oauth2/callback";
                string authorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth?" +
                    "response_type=code&client_id=" + Escape(candidate.ClientId) + "&redirect_uri=" + Escape(redirect) +
                    "&scope=" + Escape("openid email " + CalendarScope) + "&access_type=offline&prompt=consent%20select_account" +
                    "&code_challenge_method=S256&code_challenge=" + Escape(challenge) + "&state=" + Escape(state);

                using (cancellationToken.Register(() => listener.Stop()))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using (Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true })) { }
                    code = await WaitForCodeAsync(listener, bind.Port, state, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (SocketException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("No se pudo abrir el canal local para iniciar sesión en Google.");
            }
            catch (ObjectDisposedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException("Windows no pudo abrir el navegador predeterminado.");
            }
            finally
            {
                listener.Stop();
            }

            var form = ClientForm(candidate, "authorization_code");
            form.Add("code", code);
            form.Add("redirect_uri", redirect);
            form.Add("code_verifier", verifier);
            var token = await RequestTokenAsync(form, cancellationToken).ConfigureAwait(false);

            candidate.RefreshToken = StringValue(token, "refresh_token");
            if (String.IsNullOrWhiteSpace(candidate.RefreshToken))
                throw new InvalidOperationException("Google no concedió acceso duradero. Vuelve a conectar y acepta el acceso solicitado.");

            string scopes = StringValue(token, "scope") ?? String.Empty;
            if (!scopes.Split(' ').Contains(CalendarScope))
                throw new InvalidOperationException("Falta el permiso para gestionar tus eventos. Vuelve a conectar y activa el permiso de Google Calendar.");

            ApplyAccessToken(candidate, token);
            using (HttpResponseMessage response = await SendAsync(HttpMethod.Get,
                "https://openidconnect.googleapis.com/v1/userinfo", candidate.AccessToken, null, null,
                cancellationToken).ConfigureAwait(false))
            {
                RequireSuccess(response);
                var identity = await ReadJsonAsync(response).ConfigureAwait(false);
                candidate.AccountId = StringValue(identity, "sub");
                candidate.Email = StringValue(identity, "email");
            }

            if (String.IsNullOrWhiteSpace(candidate.AccountId) || String.IsNullOrWhiteSpace(candidate.Email))
                throw new InvalidOperationException("Google no pudo identificar la cuenta. Vuelve a conectar y permite confirmar tu correo.");
        }

        private static async Task<string> WaitForCodeAsync(TcpListener listener, int port, string state,
            CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TcpClient incoming;
                try
                {
                    incoming = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }
                using (TcpClient connection = incoming)
                using (var step = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    step.CancelAfter(TimeSpan.FromSeconds(8));
                    using (step.Token.Register(() => connection.Close()))
                    {
                        try
                        {
                            NetworkStream stream = connection.GetStream();
                            string request = await ReadHttpRequestAsync(stream, step.Token).ConfigureAwait(false);
                            string[] lines = request.Split(new[] { "\r\n" }, StringSplitOptions.None);
                            string[] firstLine = lines[0].Split(' ');
                            string expectedHost = "Host: 127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                            var callback = ParseCallback(firstLine, lines, expectedHost);
                            if (callback == null || callback["state"] != state)
                            {
                                await RespondToBrowserAsync(stream, false, step.Token).ConfigureAwait(false);
                                continue;
                            }

                            string code = callback["code"];
                            bool granted = !String.IsNullOrWhiteSpace(code) && String.IsNullOrEmpty(callback["error"]);
                            try { await RespondToBrowserAsync(stream, granted, step.Token).ConfigureAwait(false); }
                            catch (IOException) { }
                            catch (ObjectDisposedException) { }
                            catch (OperationCanceledException) { }
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!granted) throw new InvalidOperationException("Google no concedió acceso. Vuelve a conectar para continuar.");
                            return code;
                        }
                        catch (IOException) { cancellationToken.ThrowIfCancellationRequested(); }
                        catch (ObjectDisposedException) { cancellationToken.ThrowIfCancellationRequested(); }
                        catch (OperationCanceledException) { cancellationToken.ThrowIfCancellationRequested(); }
                    }
                }
            }
        }

        private static System.Collections.Specialized.NameValueCollection ParseCallback(string[] requestLine,
            string[] lines, string expectedHost)
        {
            if (requestLine.Length != 3 || requestLine[0] != "GET" ||
                !requestLine[1].StartsWith("/oauth2/callback?", StringComparison.Ordinal) ||
                !lines.Any(line => line.TrimEnd().Equals(expectedHost, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return System.Web.HttpUtility.ParseQueryString(requestLine[1].Substring("/oauth2/callback?".Length));
        }

        private static async Task<string> ReadHttpRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            var request = new StringBuilder();
            byte[] block = new byte[1024];
            while (request.Length < 10240)
            {
                int read = await stream.ReadAsync(block, 0, block.Length, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                request.Append(Encoding.ASCII.GetString(block, 0, read));
                string text = request.ToString();
                if (text.Contains("\r\n\r\n")) return text;
            }
            return String.Empty;
        }

        private static async Task RespondToBrowserAsync(NetworkStream stream, bool success, CancellationToken cancellationToken)
        {
            string message = success ? "Google ha enviado la autorización. Vuelve a Nivorak Recordatorios." :
                "Autorización pendiente. Puedes volver a Nivorak Recordatorios.";
            byte[] body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"es\"><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Nivorak Recordatorios</title>" +
                "<main style=\"max-width:42rem;margin:12vh auto;padding:1.5rem;font:1.2rem system-ui,sans-serif\">" +
                "<h1>Nivorak Recordatorios</h1><p>" + message + "</p></main></html>");
            byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n" +
                "Connection: close\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            await stream.WriteAsync(headers, 0, headers.Length, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(body, 0, body.Length, cancellationToken).ConfigureAwait(false);
        }

        private CalendarSession RequireSession()
        {
            CalendarSession current = session;
            if (current == null) throw new InvalidOperationException("Conecta Google Calendar para continuar.");
            return current;
        }

        private void EnsureCurrent(CalendarSession current)
        {
            if (session != current)
                throw new InvalidOperationException("La cuenta de Google Calendar ha cambiado. Vuelve a intentar la acción.");
        }

        private async Task<HttpResponseMessage> SendCalendarAsync(CalendarSession current, HttpMethod method,
            string url, object body = null, string eTag = null)
        {
            string token = await AccessTokenAsync(current, null).ConfigureAwait(false);
            EnsureCurrent(current);
            HttpResponseMessage response = await SendAsync(method, url, token, body, eTag, CancellationToken.None).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

            response.Dispose();
            token = await AccessTokenAsync(current, token).ConfigureAwait(false);
            EnsureCurrent(current);
            return await SendAsync(method, url, token, body, eTag, CancellationToken.None).ConfigureAwait(false);
        }

        private async Task<string> AccessTokenAsync(CalendarSession current, string rejectedToken)
        {
            await tokenLock.WaitAsync().ConfigureAwait(false);
            try
            {
                EnsureCurrent(current);
                if (!String.IsNullOrEmpty(current.AccessToken) && current.AccessToken != rejectedToken &&
                    current.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                {
                    return current.AccessToken;
                }

                var form = ClientForm(current, "refresh_token");
                form.Add("refresh_token", current.RefreshToken);
                Dictionary<string, object> token;
                try
                {
                    token = await RequestTokenAsync(form, CancellationToken.None).ConfigureAwait(false);
                }
                catch (CalendarAccessExpiredException)
                {
                    lock (sessionLock)
                    {
                        if (session == current) session = null;
                    }
                    throw;
                }

                ApplyAccessToken(current, token);
                string refresh = StringValue(token, "refresh_token");
                if (!String.IsNullOrWhiteSpace(refresh) && refresh != current.RefreshToken)
                {
                    lock (sessionLock)
                    {
                        EnsureCurrent(current);
                        current.RefreshToken = refresh;
                        SaveSession(current);
                    }
                }
                return current.AccessToken;
            }
            finally
            {
                tokenLock.Release();
            }
        }

        private static Dictionary<string, string> ClientForm(CalendarSession current, string grantType)
        {
            var form = new Dictionary<string, string>
            {
                { "client_id", current.ClientId },
                { "grant_type", grantType }
            };
            if (!String.IsNullOrEmpty(current.ClientSecret)) form.Add("client_secret", current.ClientSecret);
            return form;
        }

        private static async Task<Dictionary<string, object>> RequestTokenAsync(Dictionary<string, string> form,
            CancellationToken cancellationToken)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token"))
            {
                request.Content = new FormUrlEncodedContent(form);
                using (HttpResponseMessage response = await TransmitAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode && (int)response.StatusCode >= 500) RequireSuccess(response);
                    var token = await ReadJsonAsync(response).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        switch (StringValue(token, "error"))
                        {
                            case "invalid_grant":
                                throw new CalendarAccessExpiredException();
                            case "invalid_client":
                                throw new InvalidOperationException("Google rechazó las credenciales. Descarga de nuevo el JSON del cliente de escritorio.");
                        }
                        RequireSuccess(response);
                    }
                    return token;
                }
            }
        }

        private static void ApplyAccessToken(CalendarSession current, Dictionary<string, object> token)
        {
            string accessToken = StringValue(token, "access_token");
            if (String.IsNullOrWhiteSpace(accessToken))
                throw new InvalidOperationException("Google no devolvió un acceso válido a Calendar.");

            int lifetime;
            object timestamp;
            if (!token.TryGetValue("expires_in", out timestamp) ||
                !Int32.TryParse(Convert.ToString(timestamp, CultureInfo.InvariantCulture), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out lifetime) || lifetime <= 0)
            {
                lifetime = 3600;
            }

            current.AccessToken = accessToken;
            current.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(lifetime);
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token,
            object body, string eTag, CancellationToken cancellationToken)
        {
            using (var request = new HttpRequestMessage(method, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (!String.IsNullOrEmpty(eTag)) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(eTag));
                if (body != null)
                    request.Content = new StringContent(new JavaScriptSerializer().Serialize(body), Encoding.UTF8, "application/json");
                return await TransmitAsync(request, cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> TransmitAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("No se pudo contactar con Google. Comprueba tu conexión a Internet.");
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Google tardó demasiado en responder. Inténtalo de nuevo.");
            }
        }

        private static void RequireSuccess(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode) return;
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new CalendarAccessExpiredException();
                case HttpStatusCode.Forbidden:
                    throw new InvalidOperationException("Google rechazó el acceso. Comprueba que la API de Calendar esté habilitada y que hayas aceptado su permiso.");
                case HttpStatusCode.PreconditionFailed:
                    throw new InvalidOperationException("El evento cambió en Google Calendar. Actualiza el resumen e inténtalo de nuevo.");
                case HttpStatusCode.NotFound:
                case HttpStatusCode.Gone:
                    throw new InvalidOperationException("Google Calendar ya no encuentra el evento solicitado.");
            }

            throw new InvalidOperationException("Google Calendar no pudo completar la acción (" +
                ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + "). Inténtalo de nuevo.");
        }

        private static async Task<Dictionary<string, object>> ReadJsonAsync(HttpResponseMessage response)
        {
            var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var data = ParseObject(content);
            if (data == null) throw new InvalidOperationException("Google devolvió una respuesta inesperada. Inténtalo de nuevo.");
            return data;
        }

        private static CalendarSession ReadDesktopCredentials(string path)
        {
            Dictionary<string, object> data;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 256 * 1024)
                    throw new IOException();
                data = ParseObject(File.ReadAllText(path));
            }
            catch (IOException)
            {
                throw new InvalidOperationException("No se pudo leer el archivo de credenciales de Google.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException("No se pudo leer el archivo de credenciales de Google.");
            }

            var installed = ObjectValue(data, "installed");
            string clientId = StringValue(installed, "client_id");
            if (String.IsNullOrWhiteSpace(clientId) || !clientId.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal))
                throw new InvalidOperationException("Selecciona el JSON de un ID de cliente OAuth de tipo «Aplicación de escritorio».");

            return new CalendarSession { ClientId = clientId, ClientSecret = StringValue(installed, "client_secret") };
        }

        private void SaveSession(CalendarSession current)
        {
            string temporary = tokenFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(tokenFile));
                byte[] text = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(current));
                byte[] encrypted = ProtectedData.Protect(text, TokenPurpose, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temporary, encrypted);
                if (File.Exists(tokenFile)) File.Replace(temporary, tokenFile, null);
                else File.Move(temporary, tokenFile);
            }
            catch (IOException)
            {
                throw new InvalidOperationException("Windows no pudo guardar la conexión con Google Calendar.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Windows no pudo guardar la conexión con Google Calendar.");
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException("Windows no pudo proteger la conexión con Google Calendar.");
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static Dictionary<string, object> ParseObject(string json)
        {
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> data, string key)
        {
            IList collection = ArrayValue(data, key);
            return collection == null ? Enumerable.Empty<Dictionary<string, object>>() :
                collection.OfType<Dictionary<string, object>>();
        }

        private static bool HasElements(Dictionary<string, object> data, string key)
        {
            IList collection = ArrayValue(data, key);
            return collection != null && collection.Count > 0;
        }

        private static IList ArrayValue(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) ? value as IList : null;
        }

        private static Dictionary<string, object> ObjectValue(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private static string StringValue(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) ? value as string : null;
        }

        private static bool IsTrue(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        private static string Timestamp(DateTimeOffset date)
        {
            return date.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }

        private static string Escape(string value)
        {
            return Uri.EscapeDataString(value);
        }

        private static string RandomValue()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private sealed class CalendarSession
        {
            public string ClientId { get; set; }
            public string ClientSecret { get; set; }
            public string RefreshToken { get; set; }
            public string AccountId { get; set; }
            public string Email { get; set; }
            [ScriptIgnore]
            public string AccessToken { get; set; }
            [ScriptIgnore]
            public DateTimeOffset ExpiresAt { get; set; }
        }

        private sealed class CalendarAccessExpiredException : InvalidOperationException
        {
            public CalendarAccessExpiredException() : base("El acceso de Google ha caducado. Vuelve a conectar Google Calendar.") { }
        }
    }
}
