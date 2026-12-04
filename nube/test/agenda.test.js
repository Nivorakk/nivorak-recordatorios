import test from 'node:test';
import assert from 'node:assert/strict';
import {
  horaMadrid, medianocheMadrid, sumarDias, mensajeDiario, mensajeSemanal, fusionarEstado, validarEnvio, trocear,
} from '../src/agenda.js';

test('hora de Madrid en invierno y verano', () => {
  assert.equal(horaMadrid(new Date('2026-12-03T07:00:00Z')).hora, 8); // CET, UTC+1
  assert.equal(horaMadrid(new Date('2026-07-03T06:00:00Z')).hora, 8); // CEST, UTC+2
  assert.equal(horaMadrid(new Date('2026-12-06T18:00:00Z')).diaSemana, 0); // domingo 19:00
});

test('medianoche de Madrid con cambio de hora', () => {
  assert.equal(medianocheMadrid('2026-12-03'), '2026-12-03T00:00:00+01:00');
  assert.equal(medianocheMadrid('2026-07-03'), '2026-07-03T00:00:00+02:00');
  assert.equal(medianocheMadrid('2026-03-29'), '2026-03-29T00:00:00+01:00'); // día del cambio a verano
  assert.equal(medianocheMadrid('2026-10-25'), '2026-10-25T00:00:00+02:00'); // día del cambio a invierno
  assert.equal(sumarDias('2026-12-31', 1), '2027-01-01');
});

const id = (n) => String(n).padStart(32, 'a');

test('mensaje diario ordena por urgencia y omite los que ya son evento', () => {
  const estado = {
    actualizado: '2026-12-03T06:00:00Z',
    pendientes: [
      { id: id(1), titulo: 'Normal', prioridad: 'Normal' },
      { id: id(2), titulo: 'Crítico <x>', prioridad: 'Critical' },
      { id: id(3), titulo: 'Urgente', prioridad: 'Urgent' },
      { id: id(4), titulo: 'Ya en agenda', prioridad: 'Critical', eventoId: 'marca-local' },
    ],
  };
  const eventos = [{ id: 'AAMkGraph', nivorakId: 'marca-local', subject: 'Reunión', start: { dateTime: '2026-12-03T09:30:00.0000000' }, end: { dateTime: '2026-12-03T10:00:00.0000000' } }];
  const m = mensajeDiario({ fecha: '2026-12-03', eventos, estado, ahora: new Date('2026-12-03T07:00:00Z') });
  assert.match(m, /jueves 3 de diciembre/);
  assert.match(m, /09:30–10:00 — Reunión/);
  assert.ok(m.indexOf('Crítico &lt;x&gt;') < m.indexOf('Urgente') && m.indexOf('Urgente') < m.indexOf('Normal'));
  assert.ok(!m.includes('Ya en agenda'));
  assert.ok(!m.includes('⚠️'));
});

test('semanal agrupa completados por día y conserva los borrados en la app', () => {
  let estado = fusionarEstado({}, validarEnvio({
    generado: '2026-12-02T10:00:00Z', pendientes: [],
    completados: [{ id: id(5), titulo: 'Hecho lunes', prioridad: 'Normal', completado: '2026-11-30T10:00:00Z' }],
  }), new Date('2026-12-02T10:00:00Z'));
  estado = fusionarEstado(estado, validarEnvio({
    generado: '2026-12-05T10:00:00Z', pendientes: [{ id: id(6), titulo: 'Queda', prioridad: 'Urgent' }],
    completados: [{ id: id(7), titulo: 'Hecho viernes', prioridad: 'Critical', completado: '2026-12-04T17:00:00Z' }],
  }), new Date('2026-12-05T10:00:00Z'));
  assert.equal(Object.keys(estado.completados).length, 2);
  const m = mensajeSemanal({ fecha: '2026-12-06', eventosSemana: [], eventosProxima: [], estado, ahora: new Date('2026-12-06T18:00:00Z') });
  assert.ok(m.indexOf('Lunes 30 de noviembre') < m.indexOf('Viernes 4 de diciembre'));
  assert.match(m, /Hecho lunes/);
  assert.match(m, /Queda/);
});

test('validación rechaza datos raros y trocea mensajes largos', () => {
  assert.throws(() => validarEnvio({ generado: 'x', pendientes: [], completados: [] }));
  assert.throws(() => validarEnvio({ generado: '2026-12-01T00:00:00Z', pendientes: [{ id: 'nope', titulo: 'a', prioridad: 'Normal' }], completados: [] }));
  const trozos = trocear(Array.from({ length: 500 }, (_, i) => `línea ${i} ${'x'.repeat(20)}`).join('\n'));
  assert.ok(trozos.length > 1 && trozos.every((t) => t.length <= 3900));
});
