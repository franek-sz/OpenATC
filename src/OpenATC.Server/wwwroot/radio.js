'use strict';

const $ = id => document.getElementById(id);
const seen = new Set();
const calls = [];
let callIndex = 0;
let state = null;
let draggingVolume = false;

// All text from the server goes through here, so nothing in it is ever read as HTML.
function make(tag, text, className) {
  const element = document.createElement(tag);
  if (text !== undefined && text !== null) element.textContent = text;
  if (className) element.className = className;
  return element;
}

async function post(path, body) {
  try {
    const response = await fetch(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body ?? {}),
    });
    if (response.ok) return { ok: true, data: response.status === 204 ? null : await response.json().catch(() => null) };
    const answer = await response.json().catch(() => null);
    return { ok: false, needsUsername: answer?.needsUsername, error: typeof answer === 'string' ? answer : `OpenATC refused this (${response.status}).` };
  } catch {
    return { ok: false, error: 'OpenATC is not running. Start it again with start-radio.bat.' };
  }
}

let toastTimer;
function toast(text) {
  $('toast').textContent = text;
  $('toast').hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { $('toast').hidden = true; }, 6000);
}

// Transcript

// The newest call stays in view, also when the window or the panel changes size, unless the pilot has scrolled back.
let atEnd = true;
let logSize = '';
const measureLog = () => `${$('log').clientWidth}x${$('log').clientHeight}`;
$('log').addEventListener('scroll', () => {
  // A new size makes the browser scroll as well, which is not the pilot's doing.
  if (measureLog() !== logSize) return;
  const log = $('log');
  atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 80;
});
new ResizeObserver(() => {
  logSize = measureLog();
  if (atEnd) $('log').scrollTop = $('log').scrollHeight;
}).observe($('log'));

function addEntry(entry) {
  if (seen.has(entry.id)) return;
  seen.add(entry.id);
  const log = $('log');
  const item = make('li', null, entry.kind);
  if (entry.role) item.dataset.role = entry.role;
  if (entry.kind !== 'Notice') {
    const meta = make('div', null, 'meta');
    const who = entry.kind === 'Pilot' ? 'You' : entry.kind === 'Atc' ? entry.station ?? 'ATC' : null;
    if (who) meta.append(make('b', who), ' ');
    meta.append(`${entry.frequency ?? ''}  ${new Date(entry.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })}`);
    item.append(meta);
  }
  item.append(make('p', entry.text, 'words'));
  log.append(item);
  if (atEnd || entry.kind === 'Pilot') log.scrollTop = log.scrollHeight;
}

// Status

const hints = {
  OK: 'You are on this frequency',
  WRONG_PREVIOUS: 'You are still on the previous frequency',
  NO_RESPONSE: 'Nobody answers on your frequency',
  SIM_DISCONNECTED: 'No flight',
};

const noRadios = [{ name: 'COM1', active: '---.---' }, { name: 'COM2', active: '---.---' }];

function showRadios() {
  $('radios').replaceChildren(...(state.radios ?? noRadios).map(radio => {
    const box = make('div', null, radio.transmit ? 'radio selected' : 'radio');
    box.dataset.status = radio.status ?? 'SIM_DISCONNECTED';
    const top = make('div', null, 'top');
    top.append(make('span', radio.name), make('span', 'TX', 'tx'));
    box.append(top, make('div', radio.active, 'active'), make('div', radio.standby ? `Standby ${radio.standby}` : '', 'standby'));
    box.title = `${radio.name}: ${hints[box.dataset.status]}`;
    return box;
  }));
  const selected = state.radios?.find(r => r.transmit);
  $('ptt-radio').textContent = selected ? `${selected.name} ${selected.active}` : 'No radio';
}

const phases = ['PREFLIGHT', 'CLEARANCE', 'PUSH_START', 'TAXI_OUT', 'HOLD_SHORT', 'TAKEOFF', 'DEPARTURE',
  'ENROUTE', 'DESCENT', 'APPROACH', 'FINAL', 'LANDED_TAXI_IN', 'PARKED'];
$('track').append(...phases.map(() => make('i')));

function showFacts() {
  $('callsign').textContent = state.callsign ?? 'No callsign yet';
  $('progress').hidden = !state.radios;
  $('phase').textContent = state.phase.replaceAll('_', ' ').toLowerCase();
  const now = phases.indexOf(state.phase);
  [...$('track').children].forEach((step, i) => { step.className = i < now ? 'done' : i === now ? 'now' : ''; });

  const facts = [
    ['Airport', state.airport && [state.airport, state.stand && `stand ${state.stand}`].filter(Boolean).join(', ')],
    ['Runway', state.runway],
    ['Cleared', state.clearedAltitudeFt && `${state.clearedAltitudeFt.toLocaleString('en')} ft`],
    ['Assigned stand', state.assignedStand],
    [state.pressure?.endsWith('inHg') ? 'Altimeter' : 'QNH', state.pressure],
    ['Squawk', state.squawk && `${state.squawk} ${state.transponder}${state.assignedSquawk && state.assignedSquawk !== state.squawk ? `, assigned ${state.assignedSquawk}` : ''}`,
      state.assignedSquawk && state.assignedSquawk !== state.squawk],
    ['Aircraft', state.aircraftType && [state.aircraftType, state.wake?.toLowerCase()].filter(Boolean).join(', ')],
  ];
  $('facts').replaceChildren(...facts.filter(([, value]) => value).map(([name, value, mismatch]) => {
    const pair = make('div');
    pair.append(make('dt', name), make('dd', value, mismatch ? 'mismatch' : ''));
    return pair;
  }));
}

function table(rows) {
  const element = make('table');
  element.append(...rows);
  return element;
}

function row(cells, className, tag = 'td') {
  const element = make('tr', null, className);
  element.append(...cells.map(([content, name]) => {
    const cell = make(tag, typeof content === 'string' ? content : null, name);
    if (content instanceof Node) cell.append(content);
    return cell;
  }));
  return element;
}

const stationTypes = { Delivery: 'CLR', Ground: 'GND', Tower: 'TWR', Departure: 'DEP', Approach: 'APPR' };

function roleChip(role) {
  const chip = make('span', role, 'chip');
  chip.dataset.role = role;
  return chip;
}

/** Where to look for the traffic: an arrow pointing to its clock position, and the same in words. */
function positionCell(traffic) {
  const svg = 'http://www.w3.org/2000/svg';
  const arrow = document.createElementNS(svg, 'svg');
  arrow.setAttribute('viewBox', '0 0 14 14');
  arrow.setAttribute('class', 'bearing');
  arrow.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS(svg, 'path');
  path.setAttribute('d', 'M7 1l4.500 11L7 9.500 2.500 12z');
  path.setAttribute('fill', 'currentColor');
  arrow.append(path);
  arrow.style.rotate = `${traffic.clock * 30}deg`;
  const cell = make('div', null, 'position');
  cell.append(arrow, `${traffic.clock} o'clock, ${traffic.distanceNm} NM`);
  return cell;
}

function planTiles(plan) {
  const trip = make('div', null, 'trip');
  trip.append(make('b', plan.origin), make('i'), make('b', plan.destination),
    make('span', plan.originRunway && `Runway ${plan.originRunway}`),
    make('span', plan.destinationRunway && `Runway ${plan.destinationRunway}`));
  const legs = make('div', null, 'legs');
  legs.append(...[
    plan.cruiseAltitudeFt && `Cruise FL${Math.round(plan.cruiseAltitudeFt / 100)}`,
    plan.sid && `SID ${plan.sid}`, plan.star && `STAR ${plan.star}`,
    plan.topOfDescentNm !== undefined && `Top of descent in ${plan.topOfDescentNm} NM`,
  ].filter(Boolean).map(leg => make('span', leg)));
  return plan.route ? [trip, legs, make('p', plan.route, 'route')] : [trip, legs];
}

function frequencyCell(entry) {
  if (state.sim.mode !== 'Mock') return entry.frequency;
  // The mock has no cockpit to turn the knob in.
  const button = make('button', entry.frequency);
  button.type = 'button';
  button.dataset.tune = entry.frequency;
  button.dataset.type = stationTypes[entry.role] ?? '';
  button.title = 'Tune COM1 of the mock aircraft';
  return button;
}

// Rebuilt only when it changes, so that a button does not vanish under the mouse.
const shown = {};
function showIfChanged(id, data, build) {
  const key = JSON.stringify(data ?? null);
  if (shown[id] === key) return;
  shown[id] = key;
  $(id).replaceChildren(...build());
}

function showPanel() {
  $('frequencies-title').textContent = state.airport ? `${state.airport} frequencies` : 'Frequencies';
  showIfChanged('frequencies', [state.frequencies, state.expectedFrequency, state.sim.mode], () => state.frequencies?.length
    ? [table(state.frequencies.map(f => row([[roleChip(f.role)], [f.name], [frequencyCell(f), 'number']], f.frequency === state.expectedFrequency ? 'expected' : '')))]
    : [make('p', 'Shown once the airport has been read from the simulator.', 'none')]);

  const plan = state.plan;
  showIfChanged('plan', plan, () => plan ? planTiles(plan) : [make('p', 'Not loaded. ATC goes by what you say.', 'none')]);

  showIfChanged('traffic', state.traffic, () => state.traffic?.length ? [table([
    row([['Aircraft'], ['Position'], ['Altitude']], '', 'th'),
    ...state.traffic.map(t => row([[t.label], [positionCell(t)], [t.onGround ? 'ground' : `${t.altitudeFt.toLocaleString('en')} ft`]])),
  ])] : [make('p', 'None within 40 NM.', 'none')]);
}

function showActivity() {
  const microphone = document.body.dataset.microphone;
  $('activity').textContent = microphone === 'Recording' ? 'You are transmitting' : microphone === 'Transcribing' ? 'Working out what you said'
    : state?.thinking ? 'ATC is about to answer' : state?.speaking ? 'ATC is transmitting' : '';
}

function showState(next) {
  state = next;
  showRadios();
  showFacts();
  showPanel();

  // Before first contact the page wears the colour of the station the pilot is tuned to.
  const tuned = state.radios?.find(r => r.transmit)?.active;
  document.body.dataset.role = state.controllerRole ?? state.frequencies?.find(f => f.frequency === tuned)?.role ?? '';
  $('controller').textContent = state.controller ?? 'No controller yet';
  $('expected').textContent = state.expectedFrequency ?? '';
  $('contact').dataset.activity = state.speaking ? 'speaking' : state.thinking ? 'thinking' : '';
  $('hint').textContent = state.controller ? hints[state.gate] : state.gate === 'OK' ? 'Call the station you are tuned to' : hints[state.gate];
  $('hint').dataset.status = state.gate;

  $('sim').dataset.state = !state.sim.connected ? 'off' : state.sim.mode === 'Mock' ? 'mock' : 'live';
  $('sim-text').textContent = !state.sim.connected ? 'Simulator disconnected' : state.sim.mode === 'Mock' ? 'Mock aircraft' : 'Live MSFS 2024';
  $('sim').title = state.sim.detail;

  $('problem').hidden = !state.problem;
  $('problem').textContent = state.problem ?? '';
  $('call').disabled = $('send').disabled = !state.active;
  $('talk').hidden = !state.microphone;
  $('talk').title = state.microphone?.button ? `Hold this, or ${state.microphone.button}, to talk` : 'Hold to talk. Bind a button of your throttle or yoke under Mic & PTT.';
  document.body.dataset.microphone = state.microphone?.phase ?? 'Idle';
  showActivity();
  if (state.brain) $('activity').title = `Answered by ${state.brain}`;

  $('voice').hidden = !state.voice;
  if (state.voice) {
    $('mute').setAttribute('aria-pressed', state.voice.muted);
    $('mute').textContent = state.voice.muted ? 'Muted' : 'Mute';
    if (!draggingVolume) $('volume').value = Math.round(state.voice.volume * 100);
  }
}

// Controls

$('ptt').addEventListener('submit', async event => {
  event.preventDefault();
  const text = $('call').value.trim();
  if (!text) return;
  $('call').value = '';
  const result = await post('/radio/transmit', { text });
  if (result.ok) {
    calls.push(text);
    callIndex = calls.length;
  } else {
    if (!$('call').value) $('call').value = text;
    toast(result.error);
  }
});

$('call').addEventListener('keydown', event => {
  const step = { ArrowUp: -1, ArrowDown: 1 }[event.key];
  if (!step || callIndex + step < 0 || callIndex + step > calls.length) return;
  event.preventDefault();
  callIndex += step;
  $('call').value = calls[callIndex] ?? '';
});

async function loadSimBrief(username) {
  $('simbrief').disabled = true;
  const result = await post('/radio/simbrief', { username });
  $('simbrief').disabled = false;
  if (result.ok) {
    if (username) localStorage.setItem('simbrief', username);
  } else if (result.needsUsername) {
    $('username').value = localStorage.getItem('simbrief') ?? '';
    $('simbrief-dialog').showModal();
  } else {
    toast(result.error);
  }
}

$('simbrief').addEventListener('click', () => loadSimBrief());
$('simbrief-dialog').addEventListener('close', event => {
  const username = $('username').value.trim();
  if (event.target.returnValue === 'load' && username) loadSimBrief(username);
});

$('new-flight').addEventListener('click', () => $('reset-dialog').showModal());
$('reset-dialog').addEventListener('close', async event => {
  if (event.target.returnValue !== 'reset') return;
  const result = await post('/radio/reset');
  if (!result.ok) toast(result.error);
  $('call').focus();
});
for (const dialog of document.querySelectorAll('dialog'))
  dialog.addEventListener('cancel', () => { dialog.returnValue = 'cancel'; });

async function changeVoice(change) {
  const result = await post('/radio/voice', change);
  if (!result.ok) toast(result.error);
}
$('mute').addEventListener('click', () => changeVoice({ muted: !state?.voice?.muted }));
$('volume').addEventListener('input', () => { draggingVolume = true; });
$('volume').addEventListener('change', async () => {
  await changeVoice({ volume: $('volume').value / 100 });
  draggingVolume = false;
});
$('test-voice').addEventListener('click', async () => {
  const result = await post('/radio/voice/test');
  if (!result.ok) toast(result.error);
});

$('theme').addEventListener('click', toggleTheme);

// Talking

let holding = null;

function startTalking() {
  holding ??= post('/radio/ptt/start').then(result => {
    if (!result.ok) toast(result.error);
    return result.ok;
  });
}

async function stopTalking() {
  if (!holding) return;
  // A short press can be over before the server has answered the first request.
  const started = await holding;
  holding = null;
  if (started) post('/radio/ptt/stop');
}

$('talk').addEventListener('pointerdown', event => {
  if (event.button !== 0) return;
  $('talk').setPointerCapture(event.pointerId);
  startTalking();
});
for (const end of ['pointerup', 'pointercancel', 'lostpointercapture', 'blur']) $('talk').addEventListener(end, stopTalking);
$('talk').addEventListener('contextmenu', event => event.preventDefault());
$('talk').addEventListener('keydown', event => {
  if (event.key !== ' ' && event.key !== 'Enter') return;
  event.preventDefault();
  if (!event.repeat) startTalking();
});
$('talk').addEventListener('keyup', event => { if (event.key === ' ' || event.key === 'Enter') stopTalking(); });

function showMicrophone({ phase, level }) {
  document.body.dataset.microphone = phase;
  // Loudness is felt in steps, not in amplitude: quiet speech should move the meter too.
  document.body.style.setProperty('--level', phase === 'Recording' && level > 0 ? Math.min(1, Math.max(0, 1 + Math.log10(level) / 2.5)) : 0);
  showActivity();
}

function showDraft(text) {
  const call = $('call');
  call.value = call.value.trim() ? `${call.value.trim()} ${text}` : text;
  call.focus();
}

// Mic & PTT settings

let binding = false;

function showChoices(select, names, chosen, none) {
  // The setting can be a part of the name, and what it names can be missing at the moment.
  const match = chosen && (names.find(n => n.toLowerCase().includes(chosen.toLowerCase())) ?? chosen);
  select.replaceChildren(...[none, ...names, ...(match && !names.includes(match) ? [match] : [])].map((name, i) => {
    const option = make('option', i > names.length ? `${name} (not found)` : name);
    option.value = i ? name : '';
    option.selected = option.value === (match || '');
    return option;
  }));
}

async function showSpeech() {
  const response = await fetch('/radio/stt').catch(() => null);
  if (!response?.ok) return toast('OpenATC is not running. Start it again with start-radio.bat.');
  const speech = await response.json();
  $('speech-problem').hidden = !speech.problem;
  $('speech-problem').textContent = speech.problem ?? '';
  $('speech-enabled').checked = speech.enabled;
  $('speech-settings').disabled = !speech.enabled;
  showChoices($('input-device'), speech.microphones, speech.inputDevice, 'Windows default');
  showChoices($('speech-model'), speech.models, speech.model, 'Best installed');
  $('model-choice').hidden = speech.models.length < 2;
  $('test-mic').disabled = !!speech.problem;
  $('sent-to').hidden = !speech.sentTo;
  $('sent-to').textContent = `Your speech is sent to ${speech.sentTo} to be written down.`;
  $('keep-warm').checked = speech.keepMicWarm;
  $('auto-transmit').checked = speech.autoTransmit;
  if (!binding) $('binding').textContent = speech.ptt ?? 'None yet';
  $('unbind').hidden = !speech.ptt;
  $('controllers').textContent = speech.controllers.length ? `Connected: ${speech.controllers.join(', ')}` : 'No flight controller is connected. A key or a mouse button works too.';
}

async function changeSpeech(change) {
  const result = await post('/radio/stt', change);
  if (!result.ok) toast(result.error);
  await showSpeech();
}

$('speech').addEventListener('click', async () => {
  $('test-result').textContent = 'Speak for four seconds. ATC does not hear it.';
  await showSpeech();
  $('speech-dialog').showModal();
});
$('speech-enabled').addEventListener('change', event => changeSpeech({ enabled: event.target.checked }));
$('input-device').addEventListener('change', event => changeSpeech({ inputDevice: event.target.value }));
$('speech-model').addEventListener('change', event => changeSpeech({ model: event.target.value }));
$('keep-warm').addEventListener('change', event => changeSpeech({ keepMicWarm: event.target.checked }));
$('auto-transmit').addEventListener('change', event => changeSpeech({ autoTransmit: event.target.checked }));
$('unbind').addEventListener('click', async () => {
  const result = await post('/radio/ptt/unbind');
  if (!result.ok) toast(result.error);
  await showSpeech();
});
$('bind').addEventListener('click', async () => {
  binding = true;
  $('bind').disabled = true;
  $('binding').textContent = 'Press the button on your throttle, yoke, keyboard or mouse. Esc cancels.';
  const result = await post('/radio/ptt/bind');
  binding = false;
  $('bind').disabled = false;
  if (!result.ok) toast(result.error);
  else if (result.data.problem) toast(result.data.problem);
  await showSpeech();
});
// Escape is for the binding then, not for the dialog.
$('speech-dialog').addEventListener('cancel', event => { if (binding) event.preventDefault(); });
$('test-mic').addEventListener('click', async () => {
  $('test-mic').disabled = true;
  $('test-result').textContent = 'Listening. Say a call.';
  const result = await post('/radio/stt/test');
  $('test-mic').disabled = false;
  $('test-result').textContent = !result.ok ? result.error : result.data.problem ?? `Understood: ${result.data.text}`;
});

function showPanelSetting(open) {
  $('panel').hidden = !open;
  $('toggle-panel').setAttribute('aria-expanded', open);
  $('toggle-panel').textContent = open ? 'Hide airport & traffic' : 'Show airport & traffic';
}
$('toggle-panel').addEventListener('click', () => {
  const open = $('panel').hidden;
  localStorage.setItem('panel', open ? 'open' : 'closed');
  showPanelSetting(open);
});
// On a small screen the transcript needs the room.
showPanelSetting((localStorage.getItem('panel') ?? (innerWidth > 860 ? 'open' : 'closed')) === 'open');

$('frequencies').addEventListener('click', event => {
  const { tune, type } = event.target.dataset;
  if (tune) post('/mock/aircraft', { com1: Number(tune), stationType: type, stationIdent: state.airport });
});

// The browser reconnects by itself, and every connection starts with the whole transcript.
const stream = new EventSource('/radio/stream');
stream.addEventListener('transcript', event => {
  seen.clear();
  $('log').replaceChildren();
  JSON.parse(event.data).forEach(addEntry);
});
stream.addEventListener('entry', event => addEntry(JSON.parse(event.data)));
stream.addEventListener('microphone', event => showMicrophone(JSON.parse(event.data)));
stream.addEventListener('draft', event => showDraft(JSON.parse(event.data)));
stream.addEventListener('hint', event => toast(JSON.parse(event.data)));
stream.addEventListener('state', event => showState(JSON.parse(event.data)));
stream.addEventListener('error', () => {
  $('sim').dataset.state = 'off';
  $('sim-text').textContent = 'OpenATC is not running';
  $('activity').textContent = '';
});
