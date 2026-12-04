<div align="center">

<img src="assets/nivorak.jpg" width="110" alt="Logo de nivorak">

# nivorak recordatorios

**Control de tareas, reuniones y entregas para profesionales y empresas, con una automatización en la nube: cada mañana te manda tu agenda de trabajo por Telegram y cada domingo, el resumen de la semana.**

![C#](https://img.shields.io/badge/C%23-.NET%20Framework%204.8-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/Interfaz-WPF-0C54C2)
![Microsoft Graph](https://img.shields.io/badge/Microsoft%20Graph-Outlook%20Calendar-0078D4?logo=microsoftoutlook&logoColor=white)
![Cloudflare Workers](https://img.shields.io/badge/Cloudflare-Workers%20%2B%20KV-F38020?logo=cloudflare&logoColor=white)
![Telegram](https://img.shields.io/badge/Telegram-Bot%20API-26A5E4?logo=telegram&logoColor=white)
![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-MSIX%20privado-0078D4)

</div>

![Pantalla principal de nivorak recordatorios con tres columnas de prioridad y el panel «Agenda de hoy»](docs/capturas/principal.png)

nivorak es una app de escritorio para llevar el control del trabajo: tareas por hacer, reuniones y entregas. Está pensada para profesionales y negocios: para quien quiere llevar su propio control de todo dentro de la empresa. Apuntas lo que tienes que hacer, lo ordenas en tres columnas según su urgencia y, si tiene fecha y hora (una reunión, una entrega), la app crea el evento en tu calendario de Outlook o de Google.

Lo que la convierte en una **app completa y automatizada** es la parte en la nube. Conectas la app a tu calendario y a Telegram, y a partir de ahí un servicio en Cloudflare trabaja solo: **cada mañana** te manda por Telegram tus reuniones del día y las tareas pendientes, y **cada domingo a las 19:00**, un resumen de todo lo que has completado durante la semana y de lo que viene. Funciona aunque el portátil esté apagado.

Es mi primer proyecto completo de principio a fin: interfaz de escritorio, inicio de sesión con OAuth, sincronización con APIs de calendario, un bot de Telegram propio, un servicio programado en la nube y la publicación en Microsoft Store (de forma privada, solo para mi cuenta).

## Qué hace

- **Tareas por prioridad:** tres columnas, No corre prisa (turquesa), Urgente (ámbar) y Muy urgente (rosa), para ver de un vistazo qué hay que atender primero. Cada tarea se puede editar, marcar como hecha o borrar.
- **Reuniones y entregas en el calendario:** si le pones fecha, hora y duración, crea el evento en **Outlook** (Microsoft Graph) o en **Google Calendar**, y lo actualiza o lo borra cuando cambias la tarea.
- **Agenda de hoy:** un panel con las reuniones del día y, cada mañana, un resumen automático con la agenda y lo pendiente, ordenado por urgencia.
- **Funciona sin conexión:** los cambios se guardan en el portátil y se sincronizan cuando vuelve la red.
- **Automatización en Telegram:** todas las mañanas, tu agenda de trabajo; los domingos a las 19:00, el resumen de la semana.
- **Se abre sola** al iniciar sesión en Windows, para que el resumen esté listo al empezar la jornada.

## La automatización: tu agenda en Telegram

Así funciona para quien usa la app:

1. **Conectas la app a tu calendario** de Outlook (o de Google).
2. **Conectas Telegram.** Los mensajes los envía un bot propio, *Nivorak agenda*, que creé con @BotFather. En la app pegas la clave secreta de la nube y autorizas a la nube a leer tu calendario de Outlook.
3. **Y ya está.** Un Worker de Cloudflare se despierta cada hora y, cuando toca, te escribe:
   - **Todas las mañanas a las 8:00:** las reuniones del día y las tareas pendientes, primero las más urgentes.
   - **Los domingos a las 19:00:** lo que has completado cada día de la semana, las reuniones que has tenido, lo que queda pendiente y las reuniones de la semana siguiente.

Cada vez que cambias algo, la app manda a la nube la lista de pendientes y completados (título, prioridad y fechas, **nunca las notas**, que pueden tener información interna). Por eso el mensaje llega aunque el portátil esté apagado. La nube lee los eventos de Outlook: si en la app usas Google Calendar, el mensaje lleva tus recordatorios, pero no los eventos.

<table>
<tr><th>Mensaje de cada mañana</th><th>Resumen del domingo</th></tr>
<tr>
<td valign="top">

☀️ **Buenos días. Agenda del viernes 4 de diciembre**<br><br>**📅 Eventos de hoy**<br>• 09:00–09:15 — Daily del equipo · Teams<br>• 13:00–13:30 — Entregar la propuesta comercial al cliente<br>• 16:00–17:00 — Comité de dirección · Sala 2<br><br>**📝 Recordatorios pendientes**<br>🔴 Cerrar el informe de ventas de noviembre<br>🟠 Reunión de seguimiento del proyecto *(lunes 7 de diciembre, 10:00)*<br>🟠 Revisar el contrato del proveedor<br>🟢 Actualizar el procedimiento de facturación

</td>
<td valign="top">

🗓️ **Resumen de la semana** (lunes 30 de noviembre – domingo 6 de diciembre)<br><br>**✅ Completados**<br><ins>Lunes 30 de noviembre</ins><br>• Planificar los objetivos de diciembre<br><ins>Miércoles 2 de diciembre</ins><br>• Firmar el acuerdo de confidencialidad<br><ins>Jueves 3 de diciembre</ins><br>• Enviar el presupuesto revisado<br><ins>Viernes 4 de diciembre</ins><br>• Entregar la propuesta comercial al cliente<br>• Cerrar el informe de ventas de noviembre<br><br>**📅 Eventos de la semana**<br>• martes 1 de diciembre, 09:30–10:30 — Reunión con el cliente · Teams<br>• jueves 3 de diciembre, 12:00–13:00 — Revisión del presupuesto con Finanzas<br>• viernes 4 de diciembre, 16:00–17:00 — Comité de dirección · Sala 2<br><br>**📝 Pendiente para la semana que viene**<br>🟠 Reunión de seguimiento del proyecto *(lunes 7 de diciembre, 10:00)*<br>🟠 Revisar el contrato del proveedor<br>🟢 Actualizar el procedimiento de facturación<br><br>**🔜 Eventos de la semana que viene**<br>• lunes 7 de diciembre, 10:00–11:00 — Reunión de seguimiento del proyecto<br>• miércoles 9 de diciembre, 09:30–10:30 — Presentación de resultados del trimestre

</td>
</tr>
</table>

*Ejemplos generados con las funciones reales del Worker (`mensajeDiario` y `mensajeSemanal`) y datos inventados. La propuesta comercial no se repite en pendientes porque ya está en la agenda como evento.*

### El Worker en Cloudflare

![Panel de Cloudflare del Worker nivorak-agenda con un trigger programado y el espacio de nombres KV NIVORAK enlazado](docs/capturas/cloudflare-worker.webp)

*El Worker `nivorak-agenda`: un trigger programado (cron cada hora) y el almacén KV `NIVORAK`, donde guarda los recordatorios que le manda la app y el acceso a Outlook.*

![Métricas del Worker: 43 invocaciones en 24 horas, 1 ms de CPU y 0 errores, con cinco despliegues hechos con Wrangler](docs/capturas/cloudflare-metricas.png)

*En marcha: 43 ejecuciones en las últimas 24 horas y 0 errores. Se despliega desde el terminal con Wrangler.*

### Pensado para no fallar

- **Reintentos:** si Outlook no responde a las 8:00, lo intenta de nuevo cada hora y a las 10:00 envía el mensaje igualmente, con un aviso. El del domingo reintenta hasta las 21:00.
- **Sin duplicados:** cada envío queda marcado en KV, así que cada mensaje sale una sola vez.
- **Hora de Madrid:** el cron va en hora UTC, pero el Worker calcula la hora de Madrid, así que el cambio de hora no le afecta.
- **Sesión siempre viva:** renueva el acceso a Outlook cada 6 horas y, si Microsoft lo retira (por ejemplo, al cambiar la contraseña), te avisa por Telegram.
- **Datos al día:** si el portátil lleva más de 36 horas sin enviar cambios, el mensaje lo indica.
- **Mensajes largos:** Telegram admite unos 4.000 caracteres por mensaje; si hace falta, el texto se reparte en varios.
- **Sin servidores propios:** todo corre en el plan gratuito de Cloudflare Workers.

## La app

<img src="docs/capturas/editor.png" width="420" alt="Ventana para añadir un recordatorio con título, notas, prioridad, fecha, hora y duración">

*Añadir una tarea: título, notas, prioridad y, si es una reunión o una entrega, fecha, hora y duración para crear el evento en el calendario. Capturas hechas con datos de ejemplo.*

## Cómo funciona

```mermaid
flowchart LR
    App["App de escritorio<br/>C# · WPF"] -- "tareas" --> Worker["Cloudflare Worker<br/>cron cada hora"]
    App -- "reuniones y entregas" --> Cal[("Outlook o<br/>Google Calendar")]
    Worker -- "lee Outlook" --> Cal
    Worker -- "8:00 y domingos 19:00" --> Telegram["Bot de Telegram"]
```

- **La app** guarda las tareas en el portátil y crea las reuniones y entregas en el calendario (Microsoft Graph o Google Calendar API, con OAuth 2.0 + PKCE).
- **El Worker** de Cloudflare recibe de la app la lista de tareas (por HTTPS y con clave secreta), se despierta cada hora, mira la hora de Madrid (así el cambio de hora no le afecta) y decide si toca el aviso diario o el semanal. Lee Outlook con su propio permiso de solo lectura.
- **Telegram** solo recibe el mensaje final. Las notas de las tareas nunca se envían a la nube ni a Telegram.

## Tecnologías

| Parte | Tecnología | Para qué |
| --- | --- | --- |
| App de escritorio | **C#** con **.NET Framework 4.8** y **WPF** | Interfaz construida en C#, sin archivos `.xaml` ni paquetes NuGet. Se compila con el `csc.exe` que ya trae Windows, sin Visual Studio. |
| Calendario | **Microsoft Graph** (Outlook) y **Google Calendar API** | Crear, actualizar y leer eventos. Inicio de sesión con **OAuth 2.0 + PKCE** y redirección a `localhost`. |
| Seguridad local | **DPAPI** de Windows | Cifra las sesiones y la clave de la nube para el usuario de Windows. |
| Nube | **Cloudflare Workers**, **KV** y **Cron Triggers** (JavaScript) | Avisos programados aunque el portátil esté apagado. Se despliega con `wrangler`. |
| Mensajes | **Telegram Bot API** | Bot propio (*Nivorak agenda*) creado con @BotFather que envía los resúmenes diario y semanal. |
| Publicación | **MSIX** y **Microsoft Store** (Partner Center) | Distribución privada con instalación, actualizaciones automáticas e inicio con Windows (`StartupTask`). |
| Pruebas | `node:test` y un programa de pruebas en C# | Lógica de los mensajes y del guardado de datos. |

### Detalles de los que estoy orgulloso

- **Guardado a prueba de apagones:** escribe en un archivo temporal, lo sustituye de golpe (`File.Replace`) y guarda una copia `.bak`.
- **Una sola ventana:** un *mutex* evita abrir dos copias de la app sobre los mismos datos.
- **Cola de cambios pendientes:** si no hay red, los cambios del calendario y de la nube esperan y se reintentan, también después de reiniciar.
- **API de la nube protegida:** todas las rutas `/api/` piden una clave secreta de al menos 32 caracteres, comparada en tiempo constante (`timingSafeEqual`).
- **Sin secretos en el código:** el token del bot, el chat y la clave viven como *secrets* de Cloudflare. El identificador de la app de Microsoft es público, porque es un cliente sin secreto.

## Estructura del repositorio

```text
src/        App de escritorio (C#, WPF)
tests/      Pruebas del guardado de recordatorios
assets/     Logo e icono de la app
paquete/    Manifiesto y logotipos del paquete MSIX
nube/       Cloudflare Worker (avisos de Telegram) y sus pruebas
docs/       Capturas del README
*.ps1       Scripts para compilar, empaquetar e instalar
```

## Compilar y probar

Necesitas Windows 10 u 11. .NET Framework 4.8 ya viene con Windows.

```powershell
.\Construir.ps1
```

Genera `dist\Nivorak.Recordatorios.exe` con la imagen y el icono dentro. Para elegir otra ruta, pasa `-OutputPath` con un nombre que termine en `.exe`.

Para pasar las pruebas del guardado:

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:dist\Pruebas.exe /r:System.Runtime.Serialization.dll tests\ReminderStoreTests.cs src\ReminderStore.cs
.\dist\Pruebas.exe
```

Para las pruebas de la nube (necesita Node.js):

```powershell
cd nube
npm install
npm test
```

Si quieres usar otra carpeta de datos (por ejemplo, para probar sin tocar tus recordatorios), define la variable `NIVORAK_DATA_DIR` antes de abrir la app.

## Guía de uso

### Primeros pasos

1. Compila la app como se explica arriba. La versión de Microsoft Store es privada, solo para mi cuenta.
2. Pulsa **Añadir recordatorio**, escribe el título y añade las notas que quieras.
3. Elige **No corre prisa**, **Urgente** o **Muy urgente**.
4. Activa la opción de calendario para indicar fecha, hora y duración. Si prefieres dejarlo como recordatorio, guárdalo sin activarla.
5. Desde la pantalla principal puedes editar los recordatorios, marcarlos como hechos o eliminarlos.

El panel **Agenda de hoy** muestra el calendario conectado. Usa la hora local de Windows y se actualiza al abrir la app y mientras está abierta. Si la cuenta está por conectar o falla la red, la app conserva los cambios pendientes para sincronizarlos después.

### Agenda de hoy automática

Cada mañana, la primera vez que la app actualiza la agenda, crea un recordatorio **Agenda de hoy** con la fecha del día en la columna **No corre prisa**. Sus notas incluyen:

- Los eventos de hoy del calendario conectado, con su horario.
- Los recordatorios pendientes, empezando por los más urgentes. Los que ya aparecen como evento de hoy no se repiten.

Se crea un solo resumen al día, aunque abras y cierres la app varias veces o lo borres. Al crear el de hoy, el del día anterior se marca como hecho. Si la app se queda abierta por la noche, el resumen se crea a partir de las 05:00. Al encender el portátil, la app espera hasta 15 minutos a que el calendario responda. Si no lo hace, crea el resumen sin los eventos y lo indica en las notas. La marca del último resumen se guarda en `resumen-diario.txt`, dentro de la carpeta de datos.

Desde la versión 1.0.2.0 la app se abre sola al iniciar sesión en Windows. Puedes desactivarlo en **Configuración > Aplicaciones > Inicio**.

### Conectar Outlook

Outlook se conecta mediante el identificador de un registro de aplicación de Microsoft Entra. Si solo tienes una cuenta personal de Outlook o Hotmail y todavía no tienes un directorio de Entra, Microsoft indica que el primer directorio se crea al darte de alta en Azure Free. El alta puede pedirte un teléfono y una tarjeta para verificar tu identidad. [Crear el primer directorio](https://learn.microsoft.com/es-es/troubleshoot/entra/entra-id/app-integration/error-code-aadsts50020-user-account-identity-provider-does-not-exist) · [Cuenta gratuita de Azure](https://azure.microsoft.com/es-es/pricing/purchase-options/azure-account)

1. En **Microsoft Entra**, abre **Registros de aplicaciones** y pulsa **Nuevo registro**. Ponle el nombre `nivorak recordatorios` y elige **Cualquier inquilino de Entra ID + cuentas personales de Microsoft**. [Registrar una aplicación](https://learn.microsoft.com/es-es/entra/identity-platform/quickstart-register-app)
2. En **Autenticación**, agrega la plataforma **Aplicaciones móviles y de escritorio** y registra exactamente `http://localhost` como URI de redirección. Copia el **Id. de aplicación (cliente)** de **Información general**. Es el único dato del registro que pide la app. [Configurar la plataforma de escritorio](https://learn.microsoft.com/es-es/graph/auth-register-app-v2#configuraci%C3%B3n-de-la-plataforma)
3. En **Permisos de API**, añade los permisos **delegados** de Microsoft Graph `User.Read` y `Calendars.ReadWrite`. La app solicita `offline_access` para poder renovar la sesión. Una cuenta de trabajo puede necesitar que su administrador apruebe el acceso. [Permisos de Microsoft Graph](https://learn.microsoft.com/es-es/graph/permissions-reference#calendarsreadwrite) · [Consentimiento en cuentas de trabajo](https://learn.microsoft.com/es-es/entra/identity/enterprise-apps/configure-user-consent)
4. En la app, pulsa **Conectar Outlook**, pega el **Id. de aplicación (cliente)** y pulsa **Conectar**. Autoriza el acceso en el navegador con la cuenta cuyo calendario principal quieras usar. Al volver, comprueba la cuenta y los eventos de hoy en la agenda.

### Usar Google Calendar

Para conectar Google Calendar, prepara un cliente OAuth de escritorio y elige **Usar Google Calendar** en la ventana de conexión.

1. Crea o selecciona un proyecto en Google Cloud y activa **Google Calendar API**. [Activar una API de Google Workspace](https://developers.google.com/workspace/guides/enable-apis)
2. En **Google Auth Platform**, configura **Branding** y **Audience**. Para una cuenta personal, elige público **External** y añade tu dirección de Google en **Test users** mientras el proyecto esté en **Testing**. En **Data Access**, configura los permisos `openid`, `https://www.googleapis.com/auth/userinfo.email` y `https://www.googleapis.com/auth/calendar.events.owned`. [Configurar la pantalla de consentimiento](https://developers.google.com/workspace/guides/configure-oauth-consent) y [permisos de Calendar](https://developers.google.com/workspace/calendar/api/auth)
3. En **Clients**, crea un cliente de tipo **Desktop app** y descarga su archivo JSON. Guárdalo en una carpeta privada, **fuera del repositorio**. [Crear credenciales](https://developers.google.com/workspace/guides/create-credentials#desktop-app)
4. En la app, selecciona el JSON. Autoriza el acceso en el navegador con la cuenta cuyo calendario principal quieras usar y vuelve a la app. [Autorización de apps de escritorio](https://developers.google.com/identity/protocols/oauth2/native-app)

Si el proyecto es externo y está en **Testing**, Google caduca el permiso de renovación a los siete días. Si la app te pide volver a conectar, selecciona el mismo JSON y autoriza de nuevo. [Caducidad de tokens de Google](https://developers.google.com/identity/protocols/oauth2#expiration)

### Conectar Telegram

Los avisos los envía el Worker de Cloudflare de la carpeta `nube` (ver [La automatización](#la-automatización-tu-agenda-en-telegram)). En la app, pulsa **Conectar Telegram**, deja la dirección del Worker, pega la clave secreta (`CLAVE_SYNC`) y pulsa **Conectar**. El navegador te pedirá autorizar a la nube a **leer** tu calendario de Outlook; usa la misma cuenta que en la app. Al terminar recibirás en Telegram un avance de la agenda de hoy.

- La app envía la lista de pendientes y los completados de los últimos 60 días (título, prioridad, fecha y fecha de completado; **nunca las notas**) cada vez que cambia algo. Sin conexión, el botón muestra **Telegram · pendiente** y se reintenta cada 2 minutos, también tras reiniciar.
- La dirección y la clave se guardan protegidas con DPAPI en `nube.dat`. El acceso de Outlook para la nube no se guarda en el portátil: lo conserva el Worker en su almacén KV y lo renueva solo.
- Si Microsoft retira el acceso (por ejemplo, al cambiar la contraseña), el Worker avisa por Telegram: abre **Telegram ✓ > Autorizar Outlook**.

Para montar tu propio Worker: crea un bot con @BotFather, crea el almacén KV con `npx wrangler kv namespace create NIVORAK` y pon su id en `nube/wrangler.toml`, guarda los secretos con `npx wrangler secret put TELEGRAM_TOKEN` (y lo mismo con `TELEGRAM_CHAT_ID` y `CLAVE_SYNC`) y despliega con `npx wrangler deploy`.

### Datos locales

Los recordatorios se guardan en `%LOCALAPPDATA%\NivorakRecordatorios`. Puedes hacer una copia de esa carpeta con la aplicación cerrada. Windows protege las sesiones guardadas para tu usuario con DPAPI. El calendario recibe el título, las notas y el horario de las tareas que decidas programar.

Al desconectar la cuenta desde la app se borra su sesión local. Puedes retirar la autorización desde las conexiones de tu cuenta. [Permisos de la cuenta Microsoft](https://account.live.com/consent/Manage) · [Conexiones de la cuenta de Google](https://myaccount.google.com/connections)

### Publicar una versión nueva

La app instalada es un paquete MSIX. Para generar la versión nueva:

```powershell
.\Empaquetar.ps1 -Version 1.0.5.0
```

El script compila el ejecutable, prepara el paquete en `dist\paquete` con el manifiesto y los logotipos de `paquete` y crea el `.msix` con `makeappx.exe` del SDK de Windows. Ese archivo se sube a Partner Center como nueva versión; Microsoft Store lo firma y actualiza la app sin tocar los datos.

Para probarla antes en el portátil, activa el **Modo de desarrollador** de Windows y ejecuta `.\Empaquetar.ps1 -InstalarEnEstePC`. No desinstales antes la versión anterior: al desinstalar una app empaquetada, Windows borra también sus datos.

---

Hecho por **Nivorakk** · [LinkedIn](https://www.linkedin.com/in/nivorak/) · [GitHub](https://github.com/Nivorakk)
