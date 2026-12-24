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
    if (response.ok) return { ok: true };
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

function addEntry(entry) {
  if (seen.has(entry.id)) return;
  seen.add(entry.id);
  const log = $('log');
  const atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 80;
  const item = make('li', null, entry.kind);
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

function showRadios() {
  $('radios').replaceChildren(...(state.radios ?? []).map(radio => {
    const box = make('div', null, radio.transmit ? 'radio selected' : 'radio');
    box.dataset.status = radio.status;
    const top = make('div', null, 'top');
    top.append(make('span', radio.name), make('span', 'TX', 'tx'));
    box.append(top, make('div', radio.active, 'active'), make('div', radio.standby ?? '', 'standby'));
    box.title = `${radio.name}: ${hints[radio.status]}`;
    return box;
  }));
  const selected = state.radios?.find(r => r.transmit);
  $('ptt-radio').textContent = selected ? `${selected.name} ${selected.active}` : 'No radio';
}

function showFacts() {
  const facts = [
    ['Callsign', state.callsign],
    ['Phase', state.radios && state.phase.replaceAll('_', ' ').toLowerCase()],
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
    ? [table(state.frequencies.map(f => row([[f.role], [f.name], [frequencyCell(f), 'number']], f.frequency === state.expectedFrequency ? 'expected' : '')))]
    : [make('p', 'Shown once the airport has been read from the simulator.', 'none')]);

  const plan = state.plan;
  showIfChanged('plan', plan, () => plan ? [
    make('p', `${plan.origin}${plan.originRunway ? ` runway ${plan.originRunway}` : ''} to ${plan.destination}${plan.destinationRunway ? ` runway ${plan.destinationRunway}` : ''}`),
    ...[
      plan.cruiseAltitudeFt && `Cruise FL${Math.round(plan.cruiseAltitudeFt / 100)}`,
      plan.sid && `SID ${plan.sid}`, plan.star && `STAR ${plan.star}`,
      plan.topOfDescentNm !== undefined && `Top of descent in ${plan.topOfDescentNm} NM`,
      plan.route,
    ].filter(Boolean).map(line => make('p', line)),
  ] : [make('p', 'Not loaded. ATC goes by what you say.', 'none')]);

  showIfChanged('traffic', state.traffic, () => state.traffic?.length ? [table([
    row([['Aircraft'], ['Position'], ['Altitude']], '', 'th'),
    ...state.traffic.map(t => row([[t.label], [`${t.clock} o'clock, ${t.distanceNm} NM`], [t.onGround ? 'ground' : `${t.altitudeFt.toLocaleString('en')} ft`]])),
  ])] : [make('p', 'None within 40 NM.', 'none')]);
}

function showState(next) {
  state = next;
  showRadios();
  showFacts();
  showPanel();

  $('controller').textContent = state.controller ? `${state.controller} ${state.expectedFrequency}` : 'No controller yet';
  $('hint').textContent = state.controller ? hints[state.gate] : state.gate === 'OK' ? 'Call the station you are tuned to' : hints[state.gate];
  $('hint').dataset.status = state.gate;

  $('sim').dataset.state = !state.sim.connected ? 'off' : state.sim.mode === 'Mock' ? 'mock' : 'live';
  $('sim-text').textContent = !state.sim.connected ? 'Simulator disconnected' : state.sim.mode === 'Mock' ? 'Mock aircraft' : 'Live MSFS 2024';
  $('sim').title = state.sim.detail;

  $('problem').hidden = !state.problem;
  $('problem').textContent = state.problem ?? '';
  $('call').disabled = $('send').disabled = !state.active;
  $('activity').textContent = state.thinking ? 'ATC is about to answer' : state.speaking ? 'ATC is transmitting' : '';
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
stream.addEventListener('state', event => showState(JSON.parse(event.data)));
stream.addEventListener('error', () => {
  $('sim').dataset.state = 'off';
  $('sim-text').textContent = 'OpenATC is not running';
  $('activity').textContent = '';
});
