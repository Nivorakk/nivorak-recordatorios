// Lógica pura (sin red ni KV) para poder probarla con Node: horas de Madrid y textos de los mensajes.

export const ZONA = 'Europe/Madrid';

const PRIORIDAD = {
  Critical: { orden: 0, icono: '🔴', nombre: 'Muy urgente' },
  Urgent: { orden: 1, icono: '🟠', nombre: 'Urgente' },
  Normal: { orden: 2, icono: '🟢', nombre: 'No corre prisa' },
};

const DIAS = ['domingo', 'lunes', 'martes', 'miércoles', 'jueves', 'viernes', 'sábado'];
const MESES = ['enero', 'febrero', 'marzo', 'abril', 'mayo', 'junio', 'julio', 'agosto', 'septiembre',
  'octubre', 'noviembre', 'diciembre'];

// Fecha y hora de pared en Madrid para un instante dado.
export function horaMadrid(instante) {
  const partes = new Intl.DateTimeFormat('en-GB', {
    timeZone: ZONA, year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23', weekday: 'short',
  }).formatToParts(instante);
  const v = Object.fromEntries(partes.map((p) => [p.type, p.value]));
  const semana = { Sun: 0, Mon: 1, Tue: 2, Wed: 3, Thu: 4, Fri: 5, Sat: 6 };
  return {
    fecha: `${v.year}-${v.month}-${v.day}`,
    anio: Number(v.year), mes: Number(v.month), dia: Number(v.day),
    hora: Number(v.hour), minuto: Number(v.minute), diaSemana: semana[v.weekday],
  };
}

// Desfase de Madrid respecto a UTC (minutos) en un instante: 60 en invierno, 120 en verano.
export function desfaseMadrid(instante) {
  const m = horaMadrid(instante);
  const comoUtc = Date.UTC(m.anio, m.mes - 1, m.dia, m.hora, m.minuto);
  return Math.round((comoUtc - Math.floor(instante.getTime() / 60000) * 60000) / 60000);
}

// "AAAA-MM-DD" desplazada n días (aritmética de calendario, sin zonas horarias).
export function sumarDias(fecha, n) {
  const [a, m, d] = fecha.split('-').map(Number);
  return new Date(Date.UTC(a, m - 1, d + n)).toISOString().slice(0, 10);
}

// Medianoche de Madrid de esa fecha como texto ISO con desfase, p. ej. 2026-12-03T00:00:00+01:00.
// Los cambios de hora en España son de madrugada (01:00 UTC), así que a las 00:00 UTC aún rige el
// desfase de la medianoche local.
export function medianocheMadrid(fecha) {
  const [a, m, d] = fecha.split('-').map(Number);
  const min = desfaseMadrid(new Date(Date.UTC(a, m - 1, d, 0, 0)));
  const signo = min >= 0 ? '+' : '-';
  const abs = Math.abs(min);
  const hh = String(Math.floor(abs / 60)).padStart(2, '0');
  const mm = String(abs % 60).padStart(2, '0');
  return `${fecha}T00:00:00${signo}${hh}:${mm}`;
}

export function fechaLarga(fecha) {
  const [a, m, d] = fecha.split('-').map(Number);
  const dia = new Date(Date.UTC(a, m - 1, d)).getUTCDay();
  return `${DIAS[dia]} ${d} de ${MESES[m - 1]}`;
}

export function escaparHtml(texto) {
  return String(texto ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function hhmm(textoGraph) {
  // Graph devuelve "2026-12-03T09:30:00.0000000" en la zona pedida (Prefer: outlook.timezone).
  return String(textoGraph || '').slice(11, 16);
}

function diaDe(textoGraph) {
  return String(textoGraph || '').slice(0, 10);
}

export function lineaEvento(ev, conDia = false) {
  const titulo = escaparHtml(ev.subject || '(Sin título)');
  const lugar = ev.location?.displayName ? ` · ${escaparHtml(ev.location.displayName)}` : '';
  const dia = conDia ? `${fechaLarga(diaDe(ev.start?.dateTime))}, ` : '';
  if (ev.isAllDay) return `• ${dia}todo el día — ${titulo}${lugar}`;
  return `• ${dia}${hhmm(ev.start?.dateTime)}–${hhmm(ev.end?.dateTime)} — ${titulo}${lugar}`;
}

export function ordenarPendientes(pendientes) {
  return [...pendientes].sort((x, y) => {
    const px = (PRIORIDAD[x.prioridad] || PRIORIDAD.Normal).orden;
    const py = (PRIORIDAD[y.prioridad] || PRIORIDAD.Normal).orden;
    if (px !== py) return px - py;
    const ix = x.inicio ? Date.parse(x.inicio) : Infinity;
    const iy = y.inicio ? Date.parse(y.inicio) : Infinity;
    if (ix !== iy) return ix - iy;
    return String(x.titulo).localeCompare(String(y.titulo), 'es');
  });
}

export function lineaRecordatorio(r) {
  const p = PRIORIDAD[r.prioridad] || PRIORIDAD.Normal;
  let cuando = '';
  if (r.inicio) {
    const m = horaMadrid(new Date(r.inicio));
    cuando = ` <i>(${fechaLarga(m.fecha)}, ${String(m.hora).padStart(2, '0')}:${String(m.minuto).padStart(2, '0')})</i>`;
  }
  return `${p.icono} ${escaparHtml(r.titulo)}${cuando}`;
}

function avisoDatos(estado, ahora) {
  if (!estado.actualizado) return '\n\n<i>⚠️ El portátil aún no ha enviado recordatorios.</i>';
  const horas = (ahora.getTime() - Date.parse(estado.actualizado)) / 3600000;
  if (horas < 36) return '';
  const m = horaMadrid(new Date(estado.actualizado));
  return `\n\n<i>⚠️ Recordatorios según el portátil el ${fechaLarga(m.fecha)}; los cambios posteriores llegarán al encenderlo.</i>`;
}

// Mensaje de las 8:00. eventos = null si Outlook no respondió.
export function mensajeDiario({ fecha, eventos, errorOutlook, estado, ahora }) {
  const partes = [`☀️ <b>Buenos días. Agenda del ${fechaLarga(fecha)}</b>`];

  partes.push('\n<b>📅 Eventos de hoy</b>');
  if (eventos === null) partes.push(`<i>No se pudo leer Outlook: ${escaparHtml(errorOutlook || 'error desconocido')}</i>`);
  else if (eventos.length === 0) partes.push('Sin eventos.');
  else partes.push(...eventos.map((e) => lineaEvento(e)));

  const idsEventos = new Set((eventos || []).map((e) => e.nivorakId || e.id));
  const pendientes = ordenarPendientes((estado.pendientes || []).filter((r) => !r.eventoId || !idsEventos.has(r.eventoId)));
  partes.push('\n<b>📝 Recordatorios pendientes</b>');
  if (pendientes.length === 0) partes.push('Nada pendiente. 🎉');
  else partes.push(...pendientes.map(lineaRecordatorio));

  return partes.join('\n') + avisoDatos(estado, ahora);
}

// Mensaje del domingo a las 19:00. Semana = lunes a domingo (hoy).
export function mensajeSemanal({ fecha, eventosSemana, eventosProxima, errorOutlook, estado, ahora }) {
  const lunes = sumarDias(fecha, -6);
  const partes = [`🗓️ <b>Resumen de la semana</b> (${fechaLarga(lunes)} – ${fechaLarga(fecha)})`];

  partes.push('\n<b>✅ Completados</b>');
  const completados = Object.values(estado.completados || {})
    .filter((c) => {
      const d = horaMadrid(new Date(c.completado)).fecha;
      return d >= lunes && d <= fecha;
    })
    .sort((x, y) => Date.parse(x.completado) - Date.parse(y.completado));
  if (completados.length === 0) {
    partes.push('Ninguno registrado esta semana.');
  } else {
    let diaActual = '';
    for (const c of completados) {
      const d = horaMadrid(new Date(c.completado)).fecha;
      if (d !== diaActual) {
        diaActual = d;
        const t = fechaLarga(d);
        partes.push(`<u>${t.charAt(0).toUpperCase()}${t.slice(1)}</u>`);
      }
      partes.push(`  • ${escaparHtml(c.titulo)}`);
    }
  }

  partes.push('\n<b>📅 Eventos de la semana</b>');
  if (eventosSemana === null) partes.push(`<i>No se pudo leer Outlook: ${escaparHtml(errorOutlook || 'error desconocido')}</i>`);
  else if (eventosSemana.length === 0) partes.push('Sin eventos.');
  else partes.push(...eventosSemana.map((e) => lineaEvento(e, true)));

  partes.push('\n<b>📝 Pendiente para la semana que viene</b>');
  const pendientes = ordenarPendientes(estado.pendientes || []);
  if (pendientes.length === 0) partes.push('Nada pendiente. 🎉');
  else partes.push(...pendientes.map(lineaRecordatorio));

  if (eventosProxima && eventosProxima.length > 0) {
    partes.push('\n<b>🔜 Eventos de la semana que viene</b>');
    partes.push(...eventosProxima.map((e) => lineaEvento(e, true)));
  }

  return partes.join('\n') + avisoDatos(estado, ahora);
}

// Telegram admite 4096 caracteres por mensaje: se parte por líneas.
export function trocear(texto, limite = 3900) {
  const trozos = [];
  let actual = '';
  for (const linea of texto.split('\n')) {
    const l = linea.length > limite ? linea.slice(0, limite - 1) + '…' : linea;
    if (actual.length + l.length + 1 > limite) { trozos.push(actual); actual = ''; }
    actual += (actual ? '\n' : '') + l;
  }
  if (actual) trozos.push(actual);
  return trozos;
}

// Fusiona un envío de la app con lo guardado. Los completados no se borran aunque desaparezcan
// de la app (para que el resumen semanal los conserve); se olvidan a los 60 días.
export function fusionarEstado(previo, envio, ahora) {
  const completados = { ...(previo.completados || {}) };
  for (const c of envio.completados) completados[c.id] = { titulo: c.titulo, prioridad: c.prioridad, completado: c.completado };
  for (const p of envio.pendientes) delete completados[p.id]; // se desmarcó como hecho
  const limite = ahora.getTime() - 60 * 86400000;
  for (const [id, c] of Object.entries(completados)) if (Date.parse(c.completado) < limite) delete completados[id];
  return { pendientes: envio.pendientes, completados, actualizado: envio.generado };
}

const PRIORIDADES = new Set(Object.keys(PRIORIDAD));
const esFecha = (v) => typeof v === 'string' && v.length <= 40 && !Number.isNaN(Date.parse(v));
const esTexto = (v, max) => typeof v === 'string' && v.trim().length > 0 && v.length <= max;

// Valida el JSON que manda la app. Devuelve el envío limpio o lanza un Error con el motivo.
export function validarEnvio(cuerpo) {
  if (!cuerpo || typeof cuerpo !== 'object') throw new Error('cuerpo no válido');
  const { pendientes, completados, generado } = cuerpo;
  if (!Array.isArray(pendientes) || !Array.isArray(completados) || !esFecha(generado)) throw new Error('faltan campos');
  if (pendientes.length + completados.length > 2000) throw new Error('demasiados recordatorios');
  const id = (v) => typeof v === 'string' && /^[0-9a-f]{32}$/.test(v);
  return {
    generado,
    pendientes: pendientes.map((r) => {
      if (!id(r.id) || !esTexto(r.titulo, 500) || !PRIORIDADES.has(r.prioridad) ||
        (r.inicio != null && !esFecha(r.inicio)) || (r.eventoId != null && typeof r.eventoId !== 'string'))
        throw new Error('recordatorio pendiente no válido');
      return { id: r.id, titulo: r.titulo, prioridad: r.prioridad, inicio: r.inicio || null, eventoId: r.eventoId || null };
    }),
    completados: completados.map((r) => {
      if (!id(r.id) || !esTexto(r.titulo, 500) || !PRIORIDADES.has(r.prioridad) || !esFecha(r.completado))
        throw new Error('recordatorio completado no válido');
      return { id: r.id, titulo: r.titulo, prioridad: r.prioridad, completado: r.completado };
    }),
  };
}
