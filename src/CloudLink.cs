using System;
using System.Collections.Generic;
using System.Collections.Specialized;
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
using System.Web;
using System.Web.Script.Serialization;

namespace Nivorak
{
    // Enlace con el Worker de Cloudflare que envía los avisos de Telegram aunque el portátil esté apagado.
    // La dirección y la clave del Worker se guardan protegidas con DPAPI. El acceso de Outlook para la nube
    // se pide aparte (solo lectura del calendario) y se entrega al Worker sin guardarlo en el portátil.
    internal sealed class CloudLink
    {
        internal const string DefaultUrl = "https://nivorak-agenda.nivorak.workers.dev";
        private const string MicrosoftClientId = "832ccb85-c553-470f-975b-2ec121debd36";
        private const string Authority = "https://login.microsoftonline.com/consumers/oauth2/v2.0/";
        private const string CloudScopes = "https://graph.microsoft.com/Calendars.Read offline_access";
        private const int CompletedDays = 60;
        private const int MaxTitle = 500;
        private static readonly byte[] ProtectionPurpose = Encoding.UTF8.GetBytes("Nivorak Cloud Link 1");

        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = TimeSpan.FromSeconds(25)
        };

        private readonly string settingsPath;
        private readonly string sentPath;
        private Settings settings;

        public CloudLink(string dataDirectory)
        {
            settingsPath = Path.Combine(dataDirectory, "nube.dat");
            sentPath = Path.Combine(dataDirectory, "nube-enviado.txt");
            if (ServicePointManager.SecurityProtocol != (SecurityProtocolType)0)
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            settings = ReadSettings();
        }

        public bool IsConfigured { get { return settings != null; } }
        public string Url { get { return settings == null ? null : settings.Url; } }

        // ------------------------------------------------------------------ Configuración

        public void Configure(string url, string key)
        {
            Uri parsed;
            url = (url ?? "").Trim().TrimEnd('/');
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) || parsed.Scheme != Uri.UriSchemeHttps ||
                parsed.AbsolutePath != "/" || !String.IsNullOrEmpty(parsed.Query))
                throw new InvalidOperationException("Escribe la dirección del Worker, por ejemplo " + DefaultUrl + ".");
            key = (key ?? "").Trim();
            if (key.Length < 32)
                throw new InvalidOperationException("Pega la clave secreta completa (CLAVE_SYNC) que guardaste en Cloudflare.");

            var next = new Settings { Url = url, Key = key };
            WriteSettings(next);
            settings = next;
            ForgetSent();
        }

        // Olvida la conexión solo en este equipo (por ejemplo, si la clave resultó incorrecta).
        public void ForgetLocal()
        {
            settings = null;
            DeleteFile(settingsPath);
            ForgetSent();
        }

        public async Task DisconnectAsync()
        {
            Settings current = settings;
            if (current != null)
            {
                // Se intenta que la nube olvide también el acceso a Outlook; si no hay conexión, se sigue.
                try { await SendAsync(current, HttpMethod.Delete, "/api/outlook", null, CancellationToken.None).ConfigureAwait(false); }
                catch (InvalidOperationException) { }
            }
            settings = null;
            DeleteFile(settingsPath);
            ForgetSent();
        }

        // ------------------------------------------------------------------ Llamadas al Worker

        public Task<Dictionary<string, object>> StatusAsync(CancellationToken token)
        {
            return SendAsync(Required(), HttpMethod.Get, "/api/estado", null, token);
        }

        public Task<Dictionary<string, object>> SendTestAsync(string kind, CancellationToken token)
        {
            return SendAsync(Required(), HttpMethod.Post, "/api/prueba", new Dictionary<string, object> { { "tipo", kind } }, token);
        }

        // Pide a Microsoft un acceso de solo lectura al calendario para la nube y se lo entrega al Worker.
        // Devuelve el número de eventos de hoy que el Worker ha podido leer.
        public async Task<int> ConnectOutlookAsync(string loginHint, CancellationToken token)
        {
            Settings current = Required();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(4));
                string refreshToken;
                try
                {
                    refreshToken = await AuthorizeAsync(loginHint, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Se agotó el tiempo para autorizar Outlook en el navegador.");
                }
                var answer = await SendAsync(current, HttpMethod.Post, "/api/outlook",
                    new Dictionary<string, object> { { "refresh_token", refreshToken } }, token).ConfigureAwait(false);
                object count;
                return answer.TryGetValue("eventosHoy", out count) && count is int ? (int)count : 0;
            }
        }

        // ------------------------------------------------------------------ Sincronización

        // True si la nube ya tiene la versión actual de los recordatorios.
        public bool IsUpToDate(IList<Reminder> reminders)
        {
            if (settings == null) return true;
            string sent;
            try { sent = File.ReadAllText(sentPath, Encoding.ASCII).Trim(); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            return sent == Fingerprint(BuildSnapshot(reminders, DateTimeOffset.Now));
        }

        // Envía la lista completa si ha cambiado desde el último envío correcto. Sin conexión devuelve false
        // y la huella no se actualiza, así que se reintentará más tarde (también tras reiniciar la app).
        public async Task<bool> SyncAsync(IList<Reminder> reminders, CancellationToken token)
        {
            Settings current = settings;
            if (current == null) return true;
            Dictionary<string, object> snapshot = BuildSnapshot(reminders, DateTimeOffset.Now);
            string fingerprint = Fingerprint(snapshot);
            if (IsUpToDate(reminders)) return true;

            snapshot["generado"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            try
            {
                await SendAsync(current, HttpMethod.Post, "/api/sincronizar", snapshot, token).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            if (settings != current) return false;
            try { File.WriteAllText(sentPath, fingerprint, Encoding.ASCII); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            return true;
        }

        internal static Dictionary<string, object> BuildSnapshot(IList<Reminder> reminders, DateTimeOffset now)
        {
            var pending = new List<object>();
            var completed = new List<object>();
            DateTimeOffset oldest = now.AddDays(-CompletedDays);
            foreach (Reminder item in reminders)
            {
                // El recordatorio automático «Agenda de hoy» no se envía: el Worker ya manda su propia agenda.
                if (MainWindow.IsSummary(item)) continue;
                string title = item.Title.Trim();
                if (title.Length > MaxTitle) title = title.Substring(0, MaxTitle - 1) + "…";
                if (!item.IsDone && !item.DeleteAfterSync)
                {
                    pending.Add(new Dictionary<string, object>
                    {
                        { "id", item.Id },
                        { "titulo", title },
                        { "prioridad", item.Priority.ToString() },
                        { "inicio", item.StartsAt.HasValue ? item.StartsAt.Value.ToString("o", CultureInfo.InvariantCulture) : null },
                        // Identificador que la app guarda en el evento de Outlook, para no repetirlo en el aviso.
                        { "eventoId", item.CalendarAccountId.StartsWith("outlook:", StringComparison.Ordinal) &&
                            !String.IsNullOrEmpty(item.CalendarEventId) ? item.CalendarEventId : null }
                    });
                }
                else if (item.IsDone && item.CompletedAt.HasValue && item.CompletedAt.Value >= oldest)
                {
                    completed.Add(new Dictionary<string, object>
                    {
                        { "id", item.Id },
                        { "titulo", title },
                        { "prioridad", item.Priority.ToString() },
                        { "completado", item.CompletedAt.Value.ToString("o", CultureInfo.InvariantCulture) }
                    });
                }
            }
            return new Dictionary<string, object> { { "pendientes", pending }, { "completados", completed } };
        }

        private static string Fingerprint(Dictionary<string, object> snapshot)
        {
            byte[] json = Encoding.UTF8.GetBytes(new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(snapshot));
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(json)).Replace("-", "");
        }

        private void ForgetSent()
        {
            DeleteFile(sentPath);
        }

        // ------------------------------------------------------------------ HTTP

        private Settings Required()
        {
            Settings current = settings;
            if (current == null) throw new InvalidOperationException("Conecta primero los avisos de Telegram.");
            return current;
        }

        private static async Task<Dictionary<string, object>> SendAsync(Settings target, HttpMethod method, string path,
            Dictionary<string, object> body, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(method, target.Url + path))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Key);
                if (body != null)
                    request.Content = new StringContent(new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(body),
                        Encoding.UTF8, "application/json");
                HttpResponseMessage response;
                try
                {
                    response = await Client.SendAsync(request, token).ConfigureAwait(false);
                }
                catch (HttpRequestException)
                {
                    throw new InvalidOperationException("No se pudo contactar con la nube de nivorak. Comprueba tu conexión a Internet.");
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("La nube de nivorak tardó demasiado en responder.");
                }
                using (response)
                {
                    Dictionary<string, object> data = await ReadJsonAsync(response).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                        throw new InvalidOperationException("La clave no coincide con la CLAVE_SYNC guardada en Cloudflare.");
                    if (!response.IsSuccessStatusCode || data == null)
                    {
                        string error = GetString(data, "error");
                        throw new InvalidOperationException("La nube de nivorak respondió con un error" +
                            (String.IsNullOrWhiteSpace(error) ? " (" + (int)response.StatusCode + ")." : ": " + error));
                    }
                    return data;
                }
            }
        }

        // ------------------------------------------------------------------ Autorización de Outlook para la nube

        private static async Task<string> AuthorizeAsync(string loginHint, CancellationToken token)
        {
            string verifier = Nonce();
            string state = Nonce();
            string challenge;
            using (SHA256 hash = SHA256.Create())
                challenge = Base64Url(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            string redirect;
            string code;
            try
            {
                listener.Server.ExclusiveAddressUse = true;
                listener.Start();
                string host = "localhost:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
                redirect = "http://" + host + "/";
                string url = Authority + "authorize?client_id=" + MicrosoftClientId +
                    "&response_type=code&response_mode=query&prompt=select_account" +
                    "&redirect_uri=" + Uri.EscapeDataString(redirect) + "&scope=" + Uri.EscapeDataString(CloudScopes) +
                    "&state=" + Uri.EscapeDataString(state) + "&code_challenge_method=S256&code_challenge=" + Uri.EscapeDataString(challenge);
                if (!String.IsNullOrWhiteSpace(loginHint)) url += "&login_hint=" + Uri.EscapeDataString(loginHint);

                using (token.Register(() => listener.Stop()))
                {
                    token.ThrowIfCancellationRequested();
                    using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }
                    code = await WaitForCodeAsync(listener, host, state, token).ConfigureAwait(false);
                }
            }
            catch (SocketException)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Windows no pudo abrir el canal local para autorizar Outlook.");
            }
            catch (ObjectDisposedException)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Se interrumpió la autorización de Outlook.");
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException("Windows no pudo abrir el navegador predeterminado.");
            }
            finally
            {
                listener.Stop();
            }

            var form = new Dictionary<string, string>
            {
                { "client_id", MicrosoftClientId },
                { "grant_type", "authorization_code" },
                { "scope", CloudScopes },
                { "code", code },
                { "redirect_uri", redirect },
                { "code_verifier", verifier }
            };
            using (var request = new HttpRequestMessage(HttpMethod.Post, Authority + "token"))
            {
                request.Content = new FormUrlEncodedContent(form);
                HttpResponseMessage response;
                try { response = await Client.SendAsync(request, token).ConfigureAwait(false); }
                catch (HttpRequestException) { throw new InvalidOperationException("No se pudo contactar con Microsoft."); }
                using (response)
                {
                    Dictionary<string, object> data = await ReadJsonAsync(response).ConfigureAwait(false);
                    string refresh = GetString(data, "refresh_token");
                    if (!response.IsSuccessStatusCode || String.IsNullOrWhiteSpace(refresh))
                    {
                        string detail = (GetString(data, "error") ?? ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)) +
                            ": " + FirstLine(GetString(data, "error_description"));
                        throw new InvalidOperationException("Microsoft no concedió el acceso para la nube (" + detail.TrimEnd(':', ' ') + ").");
                    }
                    return refresh;
                }
            }
        }

        private static async Task<string> WaitForCodeAsync(TcpListener listener, string host, string state, CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using (TcpClient browser = await listener.AcceptTcpClientAsync().ConfigureAwait(false))
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(8));
                    using (deadline.Token.Register(() => browser.Close()))
                    {
                        NameValueCollection query;
                        NetworkStream stream;
                        try
                        {
                            stream = browser.GetStream();
                            query = await ReadCallbackAsync(stream, host, deadline.Token).ConfigureAwait(false);
                        }
                        catch (IOException) { continue; }
                        catch (ObjectDisposedException) { token.ThrowIfCancellationRequested(); continue; }
                        catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); continue; }

                        bool valid = query != null && query["state"] == state;
                        string code = valid ? query["code"] : null;
                        string error = valid ? query["error"] : null;
                        try
                        {
                            await ReplyAsync(stream, !String.IsNullOrWhiteSpace(code) ?
                                "Listo: la nube ya puede leer tu calendario. Vuelve a nivorak." :
                                "Vuelve a nivorak para continuar.", deadline.Token).ConfigureAwait(false);
                        }
                        catch (IOException) { }
                        catch (ObjectDisposedException) { }
                        catch (OperationCanceledException) { }

                        if (!valid) continue;
                        if (!String.IsNullOrWhiteSpace(error))
                            throw new InvalidOperationException(error == "access_denied" ?
                                "Se denegó el acceso a Outlook para la nube." :
                                "Microsoft no completó la autorización (" + error + ": " + FirstLine(query["error_description"]) + ").");
                        if (!String.IsNullOrWhiteSpace(code)) return code;
                    }
                }
            }
        }

        private static async Task<NameValueCollection> ReadCallbackAsync(NetworkStream stream, string host, CancellationToken token)
        {
            var buffered = new StringBuilder();
            byte[] bytes = new byte[1024];
            while (buffered.Length < 16384)
            {
                int read = await stream.ReadAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false);
                if (read == 0) return null;
                buffered.Append(Encoding.ASCII.GetString(bytes, 0, read));
                string request = buffered.ToString();
                int end = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) continue;
                string[] headers = request.Substring(0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] first = headers[0].Split(' ');
                if (first.Length != 3 || first[0] != "GET" || !first[1].StartsWith("/?", StringComparison.Ordinal) ||
                    !headers.Any(line => line.TrimEnd().Equals("Host: " + host, StringComparison.OrdinalIgnoreCase)))
                    return null;
                return HttpUtility.ParseQueryString(first[1].Substring(2));
            }
            return null;
        }

        private static Task ReplyAsync(NetworkStream stream, string message, CancellationToken token)
        {
            byte[] body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"es\"><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>nivorak</title>" +
                "<main style=\"max-width:42rem;margin:12vh auto;padding:1.5rem;font:1.2rem system-ui,sans-serif\">" +
                "<h1>nivorak · avisos en Telegram</h1><p>" + HttpUtility.HtmlEncode(message) + "</p></main></html>");
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\nConnection: close\r\n" +
                "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            byte[] payload = new byte[head.Length + body.Length];
            Buffer.BlockCopy(head, 0, payload, 0, head.Length);
            Buffer.BlockCopy(body, 0, payload, head.Length, body.Length);
            return stream.WriteAsync(payload, 0, payload.Length, token);
        }

        // ------------------------------------------------------------------ Utilidades

        private Settings ReadSettings()
        {
            try
            {
                if (!File.Exists(settingsPath)) return null;
                byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(settingsPath), ProtectionPurpose, DataProtectionScope.CurrentUser);
                var saved = new JavaScriptSerializer().Deserialize<Settings>(Encoding.UTF8.GetString(clear));
                if (saved != null && !String.IsNullOrWhiteSpace(saved.Url) && !String.IsNullOrWhiteSpace(saved.Key)) return saved;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (CryptographicException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return null;
        }

        private void WriteSettings(Settings value)
        {
            string temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                byte[] clear = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value));
                File.WriteAllBytes(temporary, ProtectedData.Protect(clear, ProtectionPurpose, DataProtectionScope.CurrentUser));
                if (File.Exists(settingsPath)) File.Replace(temporary, settingsPath, null);
                else File.Move(temporary, settingsPath);
            }
            catch (IOException) { throw new InvalidOperationException("Windows no pudo guardar la conexión con la nube."); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows no pudo guardar la conexión con la nube."); }
            catch (CryptographicException) { throw new InvalidOperationException("Windows no pudo proteger la conexión con la nube."); }
            finally { DeleteFile(temporary); }
        }

        private static void DeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static async Task<Dictionary<string, object>> ReadJsonAsync(HttpResponseMessage response)
        {
            string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal static string GetString(Dictionary<string, object> source, string property)
        {
            object value;
            return source != null && source.TryGetValue(property, out value) ? value as string : null;
        }

        private static string FirstLine(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return "";
            string first = text.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            return first.Length > 200 ? first.Substring(0, 200) + "…" : first;
        }

        private static string Nonce()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private sealed class Settings
        {
            public string Url { get; set; }
            public string Key { get; set; }
        }
    }
}
