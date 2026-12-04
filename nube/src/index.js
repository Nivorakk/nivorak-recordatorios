// Worker de nivorak: avisos de Telegram con la agenda de Outlook y los recordatorios del portátil.
//
// Secretos (wrangler secret put): TELEGRAM_TOKEN, TELEGRAM_CHAT_ID, CLAVE_SYNC.
// Variables (wrangler.toml): MS_CLIENT_ID, MS_SCOPE.
// KV (binding NIVORAK): ms:refresh, ms:info, estado, enviado:*.

import {
  horaMadrid, sumarDias, medianocheMadrid, mensajeDiario, mensajeSemanal, trocear, fusionarEstado,
  validarEnvio, escaparHtml,
} from './agenda.js';

const TOKEN_MS = 'https://login.microsoftonline.com/consumers/oauth2/v2.0/token';
const GRAPH = 'https://graph.microsoft.com/v1.0';
const RENOVAR_CADA_MS = 6 * 3600000; // mantiene vivo el token aunque no toque enviar nada
// Propiedad que la app escribe en los eventos que crea (OutlookCalendar.cs) con el id de su recordatorio.
const MARCA_NIVORAK = 'String {77681eeb-92ad-410d-bef0-af2d88ea5dca} Name NivorakReminderId';

class ReconectarOutlook extends Error {}

export default {
  async fetch(request, env) {
    try {
      return await atender(request, env);
    } catch (e) {
      return json({ ok: false, error: e.message || 'error interno' }, 500);
    }
  },

  async scheduled(event, env, ctx) {
    ctx.waitUntil(cadaHora(env, new Date(event.scheduledTime)));
  },
};

// ---------------------------------------------------------------- Cron (cada hora en punto, UTC)

async function cadaHora(env, ahora) {
  const m = horaMadrid(ahora);
  let envioHecho = false;

  // Diario: a las 8:00 de Madrid. Si algo falla, se reintenta cada hora hasta las 11:00.
  if (m.hora >= 8 && m.hora < 12 && !(await env.NIVORAK.get(`enviado:diario:${m.fecha}`))) {
    envioHecho = await intentar(env, `enviado:diario:${m.fecha}`, m.hora >= 10, (o) => enviarDiario(env, ahora, o));
  }

  // Semanal: domingos a las 19:00 de Madrid, con reintentos hasta las 22:00.
  if (m.diaSemana === 0 && m.hora >= 19 && m.hora < 23 && !(await env.NIVORAK.get(`enviado:semanal:${m.fecha}`))) {
    envioHecho = (await intentar(env, `enviado:semanal:${m.fecha}`, m.hora >= 21, (o) => enviarSemanal(env, ahora, o))) || envioHecho;
  }

  // Mantener el token de Microsoft en uso para que no caduque por inactividad.
  if (!envioHecho) {
    const info = await leerInfoMs(env);
    if (info.conectado && Date.now() - Date.parse(info.renovado || 0) > RENOVAR_CADA_MS) {
      try { await tokenGraph(env); } catch (e) { await avisarSiReconectar(env, e); }
    }
  }
}

// Ejecuta un envío. Si Outlook falla y aún quedan reintentos, no envía y espera a la hora siguiente.
async function intentar(env, marca, ultimaOportunidad, enviar) {
  try {
    const { outlookOk } = await enviar({ aceptarSinOutlook: ultimaOportunidad });
    if (!outlookOk && !ultimaOportunidad) return false;
    await env.NIVORAK.put(marca, '1', { expirationTtl: 3 * 86400 });
    return true;
  } catch (e) {
    console.log('Envío fallido:', e.message);
    return false;
  }
}

async function enviarDiario(env, ahora, { aceptarSinOutlook = true } = {}) {
  const { fecha } = horaMadrid(ahora);
  const estado = await leerEstado(env);
  const r = await eventos(env, fecha, sumarDias(fecha, 1));
  if (!r.ok && !aceptarSinOutlook) return { outlookOk: false };
  await telegram(env, mensajeDiario({ fecha, eventos: r.ok ? r.eventos : null, errorOutlook: r.error, estado, ahora }));
  return { outlookOk: r.ok };
}

async function enviarSemanal(env, ahora, { aceptarSinOutlook = true } = {}) {
  const { fecha } = horaMadrid(ahora);
  const estado = await leerEstado(env);
  const lunes = sumarDias(fecha, -6);
  const semana = await eventos(env, lunes, sumarDias(fecha, 1));
  const proxima = semana.ok ? await eventos(env, sumarDias(fecha, 1), sumarDias(fecha, 8)) : semana;
  if (!semana.ok && !aceptarSinOutlook) return { outlookOk: false };
  await telegram(env, mensajeSemanal({
    fecha, ahora, estado, errorOutlook: semana.error,
    eventosSemana: semana.ok ? semana.eventos : null,
    eventosProxima: proxima.ok ? proxima.eventos : [],
  }));
  return { outlookOk: semana.ok };
}

// ---------------------------------------------------------------- API protegida para la app

async function atender(request, env) {
  const url = new URL(request.url);
  if (url.pathname === '/' && request.method === 'GET') return new Response('nivorak ok\n');
  if (!url.pathname.startsWith('/api/')) return json({ ok: false, error: 'no encontrado' }, 404);
  if (!(await autorizado(request, env))) return json({ ok: false, error: 'no autorizado' }, 401);

  const ruta = `${request.method} ${url.pathname}`;
  switch (ruta) {
    case 'GET /api/estado': {
      const [info, estado] = await Promise.all([leerInfoMs(env), leerEstado(env)]);
      return json({
        ok: true,
        telegram: Boolean(env.TELEGRAM_TOKEN && env.TELEGRAM_CHAT_ID),
        outlook: { conectado: info.conectado, renovado: info.renovado || null, error: info.error || null },
        recordatorios: {
          actualizado: estado.actualizado || null,
          pendientes: (estado.pendientes || []).length,
          completados: Object.keys(estado.completados || {}).length,
        },
        horaMadrid: horaMadrid(new Date()),
      });
    }

    case 'POST /api/sincronizar': {
      let envio;
      try { envio = validarEnvio(await leerJson(request)); } catch (e) { return json({ ok: false, error: e.message }, 400); }
      const previo = await leerEstado(env);
      if (previo.actualizado && Date.parse(envio.generado) < Date.parse(previo.actualizado))
        return json({ ok: true, ignorado: 'hay datos más recientes' });
      const nuevo = fusionarEstado(previo, envio, new Date());
      await env.NIVORAK.put('estado', JSON.stringify(nuevo));
      return json({ ok: true, pendientes: nuevo.pendientes.length, completados: Object.keys(nuevo.completados).length });
    }

    case 'POST /api/outlook': {
      const { refresh_token: refresco } = await leerJson(request);
      if (typeof refresco !== 'string' || refresco.length < 20 || refresco.length > 8000)
        return json({ ok: false, error: 'falta refresh_token' }, 400);
      await env.NIVORAK.put('ms:refresh', refresco);
      await env.NIVORAK.put('ms:info', JSON.stringify({ conectado: true }));
      await env.NIVORAK.delete('avisado:reconectar');
      acceso = null;
      // Comprueba en el acto que la nube puede renovar el token y leer el calendario.
      const hoy = horaMadrid(new Date()).fecha;
      const r = await eventos(env, hoy, sumarDias(hoy, 1));
      if (!r.ok) return json({ ok: false, error: r.error }, 502);
      return json({ ok: true, eventosHoy: r.eventos.length });
    }

    case 'DELETE /api/outlook':
      await env.NIVORAK.delete('ms:refresh');
      await env.NIVORAK.put('ms:info', JSON.stringify({ conectado: false }));
      return json({ ok: true });

    case 'POST /api/prueba': {
      const { tipo = 'mensaje' } = await leerJson(request, true);
      const ahora = new Date();
      if (tipo === 'diario') await enviarDiario(env, ahora);
      else if (tipo === 'semanal') await enviarSemanal(env, ahora);
      else await telegram(env, `✅ <b>nivorak</b>: mensaje de prueba (${escaparHtml(ahora.toISOString())}).`);
      return json({ ok: true, tipo });
    }

    case 'GET /api/telegram/chats': {
      // Para averiguar tu chat_id: escribe /start al bot y llama aquí.
      const r = await fetch(`https://api.telegram.org/bot${env.TELEGRAM_TOKEN}/getUpdates`);
      const datos = await r.json();
      if (!datos.ok) return json({ ok: false, error: datos.description }, 502);
      const chats = new Map();
      for (const u of datos.result) {
        const c = (u.message || u.edited_message || u.my_chat_member)?.chat;
        if (c) chats.set(c.id, { chat_id: c.id, tipo: c.type, nombre: [c.first_name, c.last_name, c.title].filter(Boolean).join(' '), usuario: c.username || null });
      }
      return json({ ok: true, chats: [...chats.values()] });
    }

    default:
      return json({ ok: false, error: 'no encontrado' }, 404);
  }
}

async function autorizado(request, env) {
  const cabecera = request.headers.get('Authorization') || '';
  if (!env.CLAVE_SYNC || env.CLAVE_SYNC.length < 32 || !cabecera.startsWith('Bearer ')) return false;
  const a = new TextEncoder().encode(cabecera.slice(7));
  const b = new TextEncoder().encode(env.CLAVE_SYNC);
  return a.byteLength === b.byteLength && crypto.subtle.timingSafeEqual(a, b);
}

// ---------------------------------------------------------------- Microsoft Graph

async function leerInfoMs(env) {
  return JSON.parse((await env.NIVORAK.get('ms:info')) || '{"conectado":false}');
}

// Renueva el token con el refresh token guardado. Microsoft entrega uno nuevo en cada renovación
// y se guarda siempre el último. La petición sale del servidor sin cabecera Origin, así que
// Microsoft la trata igual que la de la app de escritorio (cliente público, sin secreto).
let acceso = null; // token de acceso en memoria mientras dure esta instancia

async function tokenGraph(env) {
  if (acceso && acceso.caduca > Date.now() + 120000) return acceso.token;
  const refresco = await env.NIVORAK.get('ms:refresh');
  if (!refresco) throw new ReconectarOutlook('Outlook no está conectado a la nube.');
  const r = await fetch(TOKEN_MS, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({
      client_id: env.MS_CLIENT_ID, grant_type: 'refresh_token', refresh_token: refresco, scope: env.MS_SCOPE,
    }),
  });
  const datos = await r.json().catch(() => ({}));
  if (!r.ok || !datos.access_token) {
    const detalle = `${datos.error || r.status}: ${(datos.error_description || '').split('\n')[0].slice(0, 200)}`;
    if (['invalid_grant', 'interaction_required', 'consent_required'].includes(datos.error)) {
      await env.NIVORAK.put('ms:info', JSON.stringify({ conectado: false, error: detalle }));
      throw new ReconectarOutlook(`Hay que volver a conectar Outlook desde la app (${detalle}).`);
    }
    throw new Error(`Microsoft no renovó el acceso (${detalle}).`);
  }
  if (datos.refresh_token && datos.refresh_token !== refresco) await env.NIVORAK.put('ms:refresh', datos.refresh_token);
  await env.NIVORAK.put('ms:info', JSON.stringify({ conectado: true, renovado: new Date().toISOString() }));
  acceso = { token: datos.access_token, caduca: Date.now() + (Number(datos.expires_in) || 3600) * 1000 };
  return acceso.token;
}

// Eventos entre la medianoche de dos fechas de Madrid. Devuelve {ok, eventos} o {ok:false, error}.
async function eventos(env, desde, hasta) {
  try {
    const token = await tokenGraph(env);
    const q = new URLSearchParams({
      startDateTime: medianocheMadrid(desde), endDateTime: medianocheMadrid(hasta),
      $select: 'id,subject,start,end,isAllDay,location,isCancelled', $orderby: 'start/dateTime', $top: '100',
      $expand: `singleValueExtendedProperties($filter=id eq '${MARCA_NIVORAK}')`,
    });
    let url = `${GRAPH}/me/calendarView?${q}`;
    const lista = [];
    for (let paginas = 0; url && paginas < 10; paginas++) {
      const r = await fetch(url, { headers: { Authorization: `Bearer ${token}`, Prefer: 'outlook.timezone="Europe/Madrid"' } });
      const datos = await r.json().catch(() => ({}));
      if (!r.ok) throw new Error(`Graph ${r.status}: ${datos.error?.code || ''} ${datos.error?.message || ''}`.trim());
      lista.push(...(datos.value || []));
      url = datos['@odata.nextLink'];
    }
    return {
      ok: true,
      eventos: lista.filter((e) => !e.isCancelled)
        .map((e) => ({ ...e, nivorakId: e.singleValueExtendedProperties?.[0]?.value || null })),
    };
  } catch (e) {
    await avisarSiReconectar(env, e);
    return { ok: false, error: e.message };
  }
}

// Si Microsoft retira el acceso, avisa una vez por Telegram para que vuelvas a conectar desde la app.
async function avisarSiReconectar(env, error) {
  if (!(error instanceof ReconectarOutlook) || !(await env.NIVORAK.get('ms:info'))?.includes('"error"')) return;
  if (await env.NIVORAK.get('avisado:reconectar')) return;
  await env.NIVORAK.put('avisado:reconectar', '1', { expirationTtl: 7 * 86400 });
  try {
    await telegram(env, `⚠️ <b>nivorak</b>: ${escaparHtml(error.message)}\nAbre la app en el portátil y pulsa «Conectar Telegram».`);
  } catch { /* el aviso es opcional */ }
}

// ---------------------------------------------------------------- Telegram, KV y utilidades

async function telegram(env, html) {
  if (!env.TELEGRAM_TOKEN || !env.TELEGRAM_CHAT_ID) throw new Error('Faltan los secretos de Telegram.');
  for (const trozo of trocear(html)) {
    const r = await fetch(`https://api.telegram.org/bot${env.TELEGRAM_TOKEN}/sendMessage`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ chat_id: env.TELEGRAM_CHAT_ID, text: trozo, parse_mode: 'HTML', disable_web_page_preview: true }),
    });
    const datos = await r.json().catch(() => ({}));
    if (!datos.ok) throw new Error(`Telegram: ${datos.description || r.status}`);
  }
}

async function leerEstado(env) {
  return JSON.parse((await env.NIVORAK.get('estado')) || '{"pendientes":[],"completados":{}}');
}

async function leerJson(request, opcional = false) {
  const texto = await request.text();
  if (texto.length > 1_000_000) throw new Error('cuerpo demasiado grande');
  if (!texto && opcional) return {};
  try { return JSON.parse(texto); } catch { throw new Error('JSON no válido'); }
}

function json(datos, estado = 200) {
  return new Response(JSON.stringify(datos), {
    status: estado, headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' },
  });
}
