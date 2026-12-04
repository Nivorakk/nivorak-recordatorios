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
    internal sealed class MicrosoftSession
    {
        // "common" admite cuentas de empresa y personales. Si el registro de Entra solo admite cuentas
        // personales, Microsoft exige "consumers" y la app cambia automáticamente.
        private const string CommonTenant = "common";
        private const string ConsumersTenant = "consumers";
        private const string Graph = "https://graph.microsoft.com/v1.0";
        private const string GraphScope = "https://graph.microsoft.com/";
        private const string Scopes = GraphScope + "User.Read " + GraphScope + "Calendars.ReadWrite offline_access";
        private const string AccountPrefix = "outlook:";
        private static readonly byte[] ProtectionPurpose = Encoding.UTF8.GetBytes("Nivorak Outlook Session 1");

        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseCookies = false
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private readonly string sessionPath;
        private readonly object sessionLock = new object();
        private readonly SemaphoreSlim refreshGate = new SemaphoreSlim(1);
        private volatile SavedSession session;
        private long connectVersion;

        public MicrosoftSession(string dataDirectory)
        {
            sessionPath = Path.Combine(dataDirectory, "outlook-session.dat");
            if (ServicePointManager.SecurityProtocol != (SecurityProtocolType)0)
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            session = ReadSavedSession();
        }

        public bool IsConnected { get { return session != null; } }
        public string AccountId
        {
            get { SavedSession current = session; return current == null ? null : current.AccountId; }
        }

        public string AccountEmail
        {
            get { SavedSession current = session; return current == null ? null : current.Email; }
        }

        public async Task ConnectAsync(string options, CancellationToken token)
        {
            Guid clientId;
            if (!Guid.TryParseExact((options ?? String.Empty).Trim(), "D", out clientId) || clientId == Guid.Empty)
                throw new InvalidOperationException("Introduce el ID de aplicación (cliente) de Microsoft Entra. Tiene 36 caracteres con guiones.");

            long version;
            lock (sessionLock) version = ++connectVersion;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(4));
                try
                {
                    SavedSession candidate = null;
                    bool consumersOnly = false;
                    try
                    {
                        candidate = await AuthorizeAsync(clientId.ToString("D"), CommonTenant, deadline.Token).ConfigureAwait(false);
                    }
                    catch (ConsumersOnlyException)
                    {
                        consumersOnly = true;
                    }
                    // El registro solo admite cuentas personales: se repite el acceso por la puerta de cuentas personales.
                    if (consumersOnly)
                        candidate = await AuthorizeAsync(clientId.ToString("D"), ConsumersTenant, deadline.Token).ConfigureAwait(false);
                    lock (sessionLock)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        if (connectVersion != version) throw new OperationCanceledException();
                        SaveSession(candidate);
                        session = candidate;
                    }
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested)
                        throw new InvalidOperationException("Se agotó el tiempo para conectar Outlook. Si el navegador mostró un error, revisa el ID de cliente, los tipos de cuenta y la dirección http://localhost en Entra.");
                    throw;
                }
            }
        }

        public void Disconnect()
        {
            lock (sessionLock)
            {
                RemoveSavedSession();
                ++connectVersion;
                session = null;
            }
        }

        public async Task<string> AccessTokenAsync(string rejectedAccessToken)
        {
            SavedSession current = session;
            if (current == null) throw new InvalidOperationException("Conecta Outlook para continuar.");
            await refreshGate.WaitAsync().ConfigureAwait(false);
            try
            {
                EnsureCurrent(current);
                if (!String.IsNullOrEmpty(current.AccessToken) && current.AccessToken != rejectedAccessToken &&
                    current.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                {
                    return current.AccessToken;
                }

                var form = TokenForm(current.ClientId, "refresh_token");
                form.Add("refresh_token", current.RefreshToken);
                Dictionary<string, object> response;
                try
                {
                    response = null;
                    bool consumersOnly = false;
                    try
                    {
                        response = await ExchangeTokenAsync(form, true, TenantOf(current), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (ConsumersOnlyException)
                    {
                        consumersOnly = true;
                    }
                    if (consumersOnly)
                    {
                        response = await ExchangeTokenAsync(form, true, ConsumersTenant, CancellationToken.None).ConfigureAwait(false);
                        lock (sessionLock)
                        {
                            EnsureCurrent(current);
                            current.Tenant = ConsumersTenant;
                            SaveSession(current);
                        }
                    }
                }
                catch (ReconnectException)
                {
                    lock (sessionLock)
                    {
                        if (current == session)
                        {
                            session = null;
                            RemoveSavedSession();
                        }
                    }
                    throw;
                }

                string updatedRefresh = GetString(response, "refresh_token");
                lock (sessionLock)
                {
                    EnsureCurrent(current);
                    if (!String.IsNullOrWhiteSpace(updatedRefresh) && updatedRefresh != current.RefreshToken)
                    {
                        current.RefreshToken = updatedRefresh;
                        SaveSession(current);
                    }

                    ApplyAccessToken(current, response);
                    return current.AccessToken;
                }
            }
            finally
            {
                refreshGate.Release();
            }
        }

        private static async Task<SavedSession> AuthorizeAsync(string clientId, string tenant, CancellationToken token)
        {
            string verifier = CreateNonce();
            string state = CreateNonce();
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
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                string host = "localhost:" + port.ToString(CultureInfo.InvariantCulture);
                redirect = "http://" + host + "/";
                string authorize = AuthorityFor(tenant) + "authorize?client_id=" + clientId +
                    "&response_type=code&response_mode=query&prompt=select_account&redirect_uri=" + Escape(redirect) +
                    "&scope=" + Escape(Scopes) + "&state=" + Escape(state) +
                    "&code_challenge_method=S256&code_challenge=" + Escape(challenge);

                using (token.Register(() => listener.Stop()))
                {
                    token.ThrowIfCancellationRequested();
                    using (Process.Start(new ProcessStartInfo(authorize) { UseShellExecute = true })) { }
                    code = await WaitForCodeAsync(listener, host, state, token).ConfigureAwait(false);
                }
            }
            catch (SocketException)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Windows no pudo abrir el canal local para conectar Outlook.");
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException("Windows no pudo abrir el navegador predeterminado.");
            }
            catch (InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                throw;
            }
            finally
            {
                listener.Stop();
            }

            var form = TokenForm(clientId, "authorization_code");
            form.Add("code", code);
            form.Add("redirect_uri", redirect);
            form.Add("code_verifier", verifier);
            Dictionary<string, object> response = await ExchangeTokenAsync(form, false, tenant, token).ConfigureAwait(false);
            var account = new SavedSession { ClientId = clientId, Tenant = tenant, RefreshToken = GetString(response, "refresh_token") };
            if (String.IsNullOrWhiteSpace(account.RefreshToken))
                throw new InvalidOperationException("Microsoft no concedió acceso duradero. Revisa el permiso offline_access y vuelve a conectar Outlook.");

            ApplyAccessToken(account, response);
            var profile = await ReadGraphAsync(Graph + "/me?$select=id,mail,userPrincipalName", account.AccessToken, false, token).ConfigureAwait(false);
            string objectId = GetString(profile, "id");
            if (String.IsNullOrWhiteSpace(objectId))
                throw new InvalidOperationException("Microsoft no pudo identificar tu cuenta. Vuelve a conectar Outlook.");

            account.AccountId = AccountPrefix + objectId;
            account.Email = GetString(profile, "mail") ?? GetString(profile, "userPrincipalName");

            // An Entra account can authenticate without having an Outlook mailbox.
            var calendar = await ReadGraphAsync(Graph + "/me/calendar?$select=id,canEdit", account.AccessToken, true, token).ConfigureAwait(false);
            object canEdit;
            if (String.IsNullOrWhiteSpace(GetString(calendar, "id")) ||
                (calendar.TryGetValue("canEdit", out canEdit) && canEdit is bool && !(bool)canEdit))
                throw new InvalidOperationException("La cuenta no tiene un calendario principal editable en Outlook.");

            return account;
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
                        try
                        {
                            NetworkStream stream = browser.GetStream();
                            NameValueCollection query = await ReadCallbackAsync(stream, host, deadline.Token).ConfigureAwait(false);
                            bool validated = query != null && query["state"] == state;
                            string code = validated ? query["code"] : null;
                            string error = validated ? query["error"] : null;
                            string browserText = !String.IsNullOrWhiteSpace(code) && String.IsNullOrEmpty(error) ?
                                "Microsoft ha enviado la autorización. Vuelve a Nivorak Recordatorios." :
                                "Vuelve a Nivorak Recordatorios para continuar.";
                            try { await ReplyToBrowserAsync(stream, browserText, deadline.Token).ConfigureAwait(false); }
                            catch (IOException) { }
                            catch (OperationCanceledException) { }
                            catch (ObjectDisposedException) { }

                            token.ThrowIfCancellationRequested();
                            if (!validated) continue;
                            if (!String.IsNullOrWhiteSpace(error)) throw OAuthError(error, query["error_description"], false);
                            if (!String.IsNullOrWhiteSpace(code)) return code;
                        }
                        catch (IOException) { token.ThrowIfCancellationRequested(); }
                        catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                        catch (ObjectDisposedException) { token.ThrowIfCancellationRequested(); }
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
                int headerEnd = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd < 0) continue;

                string[] headers = request.Substring(0, headerEnd).Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] firstLine = headers[0].Split(' ');
                string expectedHost = "Host: " + host;
                if (firstLine.Length != 3 || firstLine[0] != "GET" ||
                    !firstLine[1].StartsWith("/?", StringComparison.Ordinal) ||
                    !headers.Any(line => line.TrimEnd().Equals(expectedHost, StringComparison.OrdinalIgnoreCase)))
                    return null;

                return HttpUtility.ParseQueryString(firstLine[1].Substring(2));
            }
            return null;
        }

        private static Task ReplyToBrowserAsync(NetworkStream stream, string message, CancellationToken token)
        {
            byte[] body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"es\"><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Nivorak Recordatorios</title>" +
                "<main style=\"max-width:42rem;margin:12vh auto;padding:1.5rem;font:1.2rem system-ui,sans-serif\">" +
                "<h1>Nivorak Recordatorios</h1><p>" + message + "</p></main></html>");
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\nConnection: close\r\n" +
                "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");

            byte[] payload = new byte[head.Length + body.Length];
            Buffer.BlockCopy(head, 0, payload, 0, head.Length);
            Buffer.BlockCopy(body, 0, payload, head.Length, body.Length);
            return stream.WriteAsync(payload, 0, payload.Length, token);
        }

        private static Dictionary<string, string> TokenForm(string clientId, string grant)
        {
            return new Dictionary<string, string> { { "client_id", clientId }, { "grant_type", grant }, { "scope", Scopes } };
        }

        private static string AuthorityFor(string tenant)
        {
            return "https://login.microsoftonline.com/" + (tenant == ConsumersTenant ? ConsumersTenant : CommonTenant) + "/oauth2/v2.0/";
        }

        private static string TenantOf(SavedSession saved)
        {
            return saved.Tenant == ConsumersTenant ? ConsumersTenant : CommonTenant;
        }

        private static async Task<Dictionary<string, object>> ExchangeTokenAsync(Dictionary<string, string> form,
            bool refreshing, string tenant, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, AuthorityFor(tenant) + "token"))
            {
                request.Content = new FormUrlEncodedContent(form);
                using (HttpResponseMessage response = await SendAsync(request, token).ConfigureAwait(false))
                {
                    var data = await ReadJsonAsync(response).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw OAuthError(GetString(data, "error"), GetString(data, "error_description"), refreshing);
                    if (data == null) throw new InvalidOperationException("Microsoft devolvió una respuesta inesperada al iniciar sesión.");
                    return data;
                }
            }
        }

        private static async Task<Dictionary<string, object>> ReadGraphAsync(string url, string accessToken,
            bool calendar, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using (HttpResponseMessage response = await SendAsync(request, token).ConfigureAwait(false))
                {
                    var data = await ReadJsonAsync(response).ConfigureAwait(false);
                    string errorCode = GetString(GetObject(data, "error"), "code");
                    if (calendar && (response.StatusCode == HttpStatusCode.NotFound ||
                        String.Equals(errorCode, "MailboxNotEnabledForRESTAPI", StringComparison.OrdinalIgnoreCase) ||
                        String.Equals(errorCode, "ErrorMailboxNotEnabledForRESTAPI", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("La cuenta no tiene un buzón compatible con Outlook. Usa una cuenta con un calendario activo en Outlook.com o Exchange Online.");
                    if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.Unauthorized)
                        throw new InvalidOperationException("Microsoft no permite acceder a tu perfil o calendario. Revisa los permisos delegados de Entra. Tu organización puede exigir aprobación.");
                    if (!response.IsSuccessStatusCode || data == null)
                        throw new InvalidOperationException("Microsoft no pudo comprobar tu cuenta de Outlook. Inténtalo de nuevo.");
                    return data;
                }
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            try
            {
                return await Client.SendAsync(request, token).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("No se pudo contactar con Microsoft. Comprueba tu conexión a Internet.");
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Microsoft tardó demasiado en responder. Inténtalo de nuevo.");
            }
        }

        private static InvalidOperationException OAuthError(string error, string description, bool refreshing)
        {
            if (HasCode(description, "AADSTS9002331") || HasCode(description, "AADSTS9002332") ||
                (description != null && description.IndexOf("userAudience", StringComparison.OrdinalIgnoreCase) >= 0))
                return new ConsumersOnlyException();
            if (HasCode(description, "AADSTS50011"))
                return new InvalidOperationException("Registra http://localhost en «Aplicaciones móviles y de escritorio» dentro de la configuración de autenticación de Entra.");
            if (HasCode(description, "AADSTS7000218"))
                return new InvalidOperationException("Configura la aplicación de Entra como cliente de escritorio público con http://localhost. La app funciona con el ID de cliente.");
            if (HasCode(description, "AADSTS700016"))
                return new InvalidOperationException("Microsoft no encuentra la aplicación. Comprueba el ID de aplicación (cliente) y los tipos de cuenta admitidos en Entra.");
            if (HasCode(description, "AADSTS50194") || HasCode(description, "AADSTS50020"))
                return new InvalidOperationException("Comprueba que el registro de Entra admita cuentas de cualquier organización y cuentas Microsoft personales.");
            if (HasCode(description, "AADSTS65001") || HasCode(description, "AADSTS65004") ||
                HasCode(description, "AADSTS650052") || HasCode(description, "AADSTS90094") || HasCode(description, "AADSTS53003"))
            {
                const string needsConsent = "La cuenta necesita consentimiento para los permisos de Outlook. Consulta con el administrador si es una cuenta de organización.";
                return refreshing ? (InvalidOperationException)new ReconnectException(needsConsent) : new InvalidOperationException(needsConsent);
            }

            switch (error)
            {
                case "invalid_grant":
                case "interaction_required":
                case "login_required":
                case "consent_required":
                    return refreshing ? (InvalidOperationException)new ReconnectException() :
                        new InvalidOperationException("Microsoft no completó el inicio de sesión. Vuelve a conectar Outlook y acepta los permisos.");
                case "access_denied":
                    return new InvalidOperationException("Se denegó el acceso a Outlook. Vuelve a conectar si quieres conceder los permisos.");
                case "unauthorized_client":
                case "invalid_client":
                    return new InvalidOperationException("Microsoft no reconoce este cliente. Comprueba el ID de aplicación y la configuración de cliente de escritorio en Entra.");
                case "invalid_scope":
                    return new InvalidOperationException("Comprueba los permisos delegados User.Read y Calendars.ReadWrite en Microsoft Graph dentro del registro de Entra.");
                default:
                    return new InvalidOperationException("Microsoft no pudo completar el inicio de sesión. Inténtalo de nuevo." +
                        ErrorDetail(error, description));
            }
        }

        private static string ErrorDetail(string error, string description)
        {
            string detail = String.IsNullOrWhiteSpace(error) ? "" : error.Trim();
            if (!String.IsNullOrWhiteSpace(description))
            {
                string firstLine = description.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
                if (firstLine.Length > 240) firstLine = firstLine.Substring(0, 240) + "…";
                detail += (detail.Length > 0 ? ": " : "") + firstLine;
            }
            return detail.Length == 0 ? " (Microsoft no indicó el motivo.)" : " Detalle: " + detail;
        }

        private static bool HasCode(string description, string code)
        {
            return description != null && description.IndexOf(code + ":", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void ApplyAccessToken(SavedSession account, Dictionary<string, object> response)
        {
            string accessToken = GetString(response, "access_token");
            if (String.IsNullOrWhiteSpace(accessToken))
                throw new InvalidOperationException("Microsoft no devolvió acceso a Outlook.");

            string approved = GetString(response, "scope");
            if (!String.IsNullOrWhiteSpace(approved))
            {
                string[] permissions = approved.Split(' ');
                if (!HasScope(permissions, "User.Read") || !HasScope(permissions, "Calendars.ReadWrite"))
                    throw new InvalidOperationException("Microsoft no concedió los permisos de perfil y calendario. Vuelve a conectar Outlook y acepta ambos.");
            }

            object expiry;
            int seconds;
            if (!response.TryGetValue("expires_in", out expiry) || !Int32.TryParse(
                Convert.ToString(expiry, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out seconds) || seconds <= 0)
                seconds = 3600;

            account.AccessToken = accessToken;
            account.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(seconds);
        }

        private static bool HasScope(string[] list, string scope)
        {
            return list.Contains(scope, StringComparer.OrdinalIgnoreCase) ||
                list.Contains(GraphScope + scope, StringComparer.OrdinalIgnoreCase);
        }

        private void EnsureCurrent(SavedSession current)
        {
            if (session != current)
                throw new InvalidOperationException("La cuenta de Outlook ha cambiado. Vuelve a intentar la acción.");
        }

        private SavedSession ReadSavedSession()
        {
            try
            {
                if (File.Exists(sessionPath))
                {
                    byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(sessionPath), ProtectionPurpose, DataProtectionScope.CurrentUser);
                    var saved = new JavaScriptSerializer().Deserialize<SavedSession>(Encoding.UTF8.GetString(clear));
                    if (saved != null && !String.IsNullOrWhiteSpace(saved.RefreshToken) && !String.IsNullOrWhiteSpace(saved.ClientId) &&
                        !String.IsNullOrWhiteSpace(saved.AccountId) && saved.AccountId.StartsWith(AccountPrefix, StringComparison.Ordinal))
                        return saved;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (CryptographicException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return null;
        }

        private void SaveSession(SavedSession current)
        {
            string temporary = sessionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(sessionPath));
                byte[] clear = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(current));
                byte[] protectedBytes = ProtectedData.Protect(clear, ProtectionPurpose, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temporary, protectedBytes);
                if (File.Exists(sessionPath)) File.Replace(temporary, sessionPath, null);
                else File.Move(temporary, sessionPath);
            }
            catch (IOException) { throw new InvalidOperationException("Windows no pudo guardar la conexión con Outlook."); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows no pudo guardar la conexión con Outlook."); }
            catch (CryptographicException) { throw new InvalidOperationException("Windows no pudo proteger la conexión con Outlook."); }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private void RemoveSavedSession()
        {
            try
            {
                if (File.Exists(sessionPath)) File.Delete(sessionPath);
            }
            catch (IOException) { throw new InvalidOperationException("Windows no pudo quitar la conexión guardada."); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows no pudo quitar la conexión guardada."); }
        }

        private static async Task<Dictionary<string, object>> ReadJsonAsync(HttpResponseMessage response)
        {
            string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static Dictionary<string, object> GetObject(Dictionary<string, object> source, string property)
        {
            object value;
            return source != null && source.TryGetValue(property, out value) ? value as Dictionary<string, object> : null;
        }

        private static string GetString(Dictionary<string, object> source, string property)
        {
            object value;
            return source != null && source.TryGetValue(property, out value) ? value as string : null;
        }

        private static string CreateNonce()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Escape(string value)
        {
            return Uri.EscapeDataString(value);
        }

        private sealed class SavedSession
        {
            public string ClientId { get; set; }
            public string RefreshToken { get; set; }
            public string AccountId { get; set; }
            public string Email { get; set; }
            public string Tenant { get; set; }
            [ScriptIgnore]
            public string AccessToken { get; set; }
            [ScriptIgnore]
            public DateTimeOffset ExpiresAt { get; set; }
        }

        private sealed class ConsumersOnlyException : InvalidOperationException
        {
            public ConsumersOnlyException() : base("El registro de Entra solo admite cuentas Microsoft personales.") { }
        }

        private sealed class ReconnectException : InvalidOperationException
        {
            public ReconnectException(string message = "El acceso a Outlook ha caducado. Vuelve a conectar la cuenta.") : base(message) { }
        }
    }
}
