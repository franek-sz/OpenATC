# OpenATC — Architecture & Implementation Plan

## 1. Vision & Goals

**OpenATC** is a text-based, AI-powered Air Traffic Control system for **Microsoft Flight Simulator 2024**, powered by **OpenCode** (using **OpenCode Go** tokens and **DeepSeek Flash v4.1 1214**) connected to a custom **C# (.NET 9) MCP Server & Proactive Event Service**.

### Core Design Principles
- **Text-first ATC with Optional Local VHF Voice (TTS):** OpenCode's TUI (or any MCP harness) acts as the radio/comm terminal, with optional $0-cost local TTS + VHF radio audio filtering so ATC speaks into your headset without extra paid voice APIs.
- **Obedient by Default, Safety-Aware:** Pilot preferences are honored whenever safe (e.g., requesting RWY `05L` for a scenic departure or requesting a specific gate), unless live **FSLTL** traffic creates an actual conflict or a gate is too small/occupied.
- **Cockpit Frequency Gating:** ATC tracks the active controller frequency and checks the jet's live SimConnect COM radio (`COM ACTIVE FREQUENCY:1/2`). You must dial the assigned frequency in the cockpit to talk to the next controller.
- **Proactive Controller Callouts:** ATC initiates handoffs, step-climbs, Top of Descent (TOD) clearances, approach vectors/clearances, and traffic advisories automatically via OpenCode's server API when real flight milestones occur—without burning tokens on constant polling.
- **Airport-Aware Phraseology:** Automatically switches between **ICAO** (hPa, Transition Altitude/Level, ICAO wording) and **FAA** (inHg, FL180, FAA wording) based on the airport's ICAO region, controlled via clean, editable `.md` instruction files.
- **Heavy & Widebody Aware:** Designed around **FlyByWire A32NX**, **FlyByWire A380X** (`Super`), **iniBuilds A350** (`Heavy`), and **PMDG** airliners, including gate-radius compatibility checks so an A380 is never routed to a small/medium gate.

---

## 2. High-Level Architecture

```
┌───────────────────────────┐       ┌──────────────────────────────┐
│   MSFS 2024 + FSLTL       │       │  SimBrief OFP + METAR API    │
│  • SimConnect Telemetry   │       │  • Route, SID/STAR, Navlog   │
│  • COM1/COM2 & Squawk     │       │  • TOD, Callsign, Wake Cat   │
│  • AI Traffic (FSLTL)     │       │  • Live Airport METAR/TAF    │
│  • Facility API (Runways, │       └──────────────┬───────────────┘
│    Freqs, Taxiways, Gates)│                      │
└─────────────┬─────────────┘                      │
              │                                    │
              ▼                                    ▼
┌──────────────────────────────────────────────────────────────────┐
│                 OpenATC Service (C# / .NET 9)                    │
│  ┌─────────────────────┐  ┌────────────────────────────────────┐ │
│  │ SimConnect Bridge   │  │ Airport Graph & Gate Allocator     │ │
│  │ • Telemetry (1-2Hz) │  │ • Taxiway A* / Dijkstra Pathfinder │ │
│  │ • Frequency Watcher │  │ • Wingspan/Radius + FSLTL Gate Map │ │
│  │ • FSLTL Radar       │  │ • Fallback Flag for Broken Scenery │ │
│  └─────────────────────┘  └────────────────────────────────────┘ │
│  ┌─────────────────────┐  ┌────────────────────────────────────┐ │
│  │ ATC State Machine   │  │ Proactive Event Watcher            │ │
│  │ • Phase & Controller│  │ • Detects Flight Milestones        │ │
│  │ • Cleared Alt/Rwy   │  │ • Pushes [ATC_EVENT] via HTTP API  │ │
│  │ • Expected COM Freq │  │ • Low-Token Event-Driven Triggers  │ │
│  └─────────────────────┘  └────────────────────────────────────┘ │
└──────────────┬───────────────────────────────────┬───────────────┘
               │ MCP (stdio / HTTP)                │ HTTP POST
               ▼                                   ▼
┌──────────────────────────────────────────────────────────────────┐
│           OpenCode (`opencode serve` + `opencode attach`)        │
│  • Provider/Model: OpenCode Go → DeepSeek Flash v4.1 1214        │
│  • Rules: prompts/atc-core.md + phraseology-icao.md / faa.md     │
└──────────────────────────────────────────────────────────────────┘
```

---

## 3. Environment & Prerequisites

- **OS:** Windows (MSFS 2024 host)
- **.NET SDK:** `.NET 9.0` (verified installed: `9.0.303`)
- **OpenCode CLI:** Installed (`opencode serve` + `opencode attach`)
- **MSFS 2024 SimConnect SDK:** `Microsoft.FlightSimulator.SimConnect.dll` + native `SimConnect.dll` (from the MSFS 2024 SDK; required for live connection and the Facility Data API).
  - *Note:* We will design a clean `ISimConnectClient` interface with a **Mock/Replay simulator provider** so logic, taxi routing, gate sizing, and OpenCode prompts can be developed and tested even when MSFS 2024 isn't running.
- **NuGet Packages:**
  - `ModelContextProtocol` (Official C# MCP SDK)
  - `Microsoft.Extensions.Hosting`
- **External Data (No paid keys required):**
  - **SimBrief API:** `https://www.simbrief.com/api/xml.fetcher.php?username=<user>&json=1`
  - **AviationWeather.gov API:** `https://aviationweather.gov/api/data/metar?ids=<ICAO>&format=json`
  - **Bundled Static Data:** Lightweight FIR/ARTCC enroute center frequency table (for cruise handoffs where MSFS airport facilities don't apply) and aircraft wingspan/parking-radius lookup table.

---

## 4. Core Subsystems

### 4.1 SimConnect Telemetry & COM Frequency Gating
Polls user aircraft state at ~1–2 Hz:
- Position (`PLANE LATITUDE`, `PLANE LONGITUDE`), altitudes (`INDICATED ALTITUDE`, `PLANE ALT ABOVE GROUND`), `AIRSPEED INDICATED`, `GROUND VELOCITY`, `VERTICAL SPEED`, `PLANE HEADING DEGREES MAGNETIC`, `SIM ON GROUND`.
- Radio & Transponder: `COM ACTIVE FREQUENCY:1/2`, `COM STANDBY FREQUENCY:1/2`, `COM TRANSMIT:1/2`, `COM RECEIVE:1/2`, `TRANSPONDER CODE:1`, `TRANSPONDER STATE:1`.
- Ambient sim weather: `AMBIENT WIND VELOCITY`, `AMBIENT WIND DIRECTION`, `SEA LEVEL PRESSURE`, `AMBIENT TEMPERATURE`.

**Frequency Gating Behavior:**
- OpenATC maintains `expected_controller` and `expected_frequency` (e.g., `Tower`, `118.700`).
- Every pilot transmission checks the active transmitting COM radio (`COM1` or `COM2`) with a `±0.005 MHz` tolerance (handles 8.33 kHz / 25 kHz rounding):
  - **Matches active controller:** Normal ATC response.
  - **Matches previous controller:** Previous controller replies briefly (e.g., *"Still on Ground, monitor/contact Tower 118.700"*).
  - **Unassigned frequency:** Tool returns `radio_status: "NO_RESPONSE"`, and ATC rules instruct the model to output only a brief static/no-response indicator until the pilot tunes the correct frequency in the jet.
- Works identically across **FBW A32NX**, **FBW A380X**, **iniBuilds A350**, and **PMDG** since all sync cockpit COM radios to standard SimConnect variables.

### 4.2 FSLTL Live Traffic Radar & Conflict Checker
Uses `SimConnect_RequestDataOnSimObjectType` (`SIMCONNECT_SIMOBJECT_TYPE_AIRCRAFT`) on demand and periodically in the background watcher:
- Captures all active AI/FSLTL aircraft within configurable radius (e.g., 25 NM around airports, 50 NM enroute): callsign/ATC ID, model/title, lat/lon, altitude, heading, groundspeed, `SIM ON GROUND`.
- **Runway Conflict Check (for obedient runway requests like RWY `05L`):**
  - Checks if any FSLTL aircraft is currently **on the runway polygon/corridor** or **on short final** (e.g., within 5 NM of threshold, aligned within ±15° of runway heading, descending below 2,500 ft AGL).
  - If clear → recommends approving the pilot's requested runway.
  - If traffic is on short final → provides exact distance & aircraft type so ATC can either hold short (*"Traffic A320 on 2-mile final, hold short Runway 05L"*) or advise a brief delay.
- **Traffic Advisories:** Computes relative clock position (e.g., *"2 o'clock, 3 miles, 800 feet above, opposite direction"*).

### 4.3 Airport Facility Data, Taxiway Routing & Size-Aware Gate Assignment
Uses the **MSFS 2024 SimConnect Facility Data API** (`AddToFacilityDefinition` + `RequestFacilityData`) to inspect the *actual loaded scenery* (including streamed MSFS 2024 airports and third-party payware):
- `OPEN AIRPORT` → `RUNWAY`, `FREQUENCY`, `TAXI_POINT`, `TAXI_PARKING`, `TAXI_PATH`, `TAXI_NAME` → `CLOSE AIRPORT`.
- Caches parsed airport layouts in memory per flight (departure + arrival ICAO).

**Taxiway Pathfinder:**
- Builds a weighted graph from `TAXI_POINT` nodes and `TAXI_PATH` edges labeled via `TAXI_NAME` (excluding closed paths, preferring taxiways over runways, avoiding sharp reversals when possible).
- Runs **A*** from the aircraft's nearest taxi node (or current stand) to the requested runway's hold-short node (departure) or from the vacated runway exit to the assigned gate (arrival).
- Collapses consecutive segments with the same designator into clean clearances: e.g., `["A", "A4", "B", "Hold Short RWY 05L"]`.
- **Graceful Fallback:** If an airport has missing/corrupted taxiway names, disconnected graph components, or no valid path, the tool returns `routing_status: "FALLBACK_PREFERRED_ROUTE"`. The `.md` rules then instruct ATC to issue a plausible clearance (e.g., *"Cleared to taxi to Runway 05L via preferable route, hold short Runway 05L"* or *"Taxi to Gate B14 at pilot's discretion"*).

**Size-Aware, Empty Gate Allocation:**
- Uses `TAXI_PARKING` properties (`LATITUDE`, `LONGITUDE`, `RADIUS`, `TYPE`, `NAME`, `NUMBER`).
- **Minimum Required Parking Radius by Aircraft (with sensible buffer):**
  | Aircraft | ICAO | Wake Category | Min Gate Radius | Preferred Parking Types |
  |---|---|---|---|---|
  | FBW A380X | `A388` | `SUPER` | ≥ 40 m | `GATE_HEAVY` (prefer ≥ 40 m) |
  | iniBuilds A350-900/1000 | `A359` / `A35K` | `HEAVY` | ≥ 33 m | `GATE_HEAVY` |
  | PMDG 777 / 747 | `B77W` / `B744` | `HEAVY` | ≥ 33–36 m | `GATE_HEAVY` |
  | FBW A32NX / PMDG 737 | `A20N` / `B738` | `MEDIUM` | ≥ 18 m | `GATE_MEDIUM`, `GATE_HEAVY`, `GATE_SMALL` (≥ 18 m) |
- **Occupancy Check:** Cross-references every candidate gate's coordinates against live FSLTL aircraft (`SIM ON GROUND == true`) within ~40 m. Any occupied gate is marked unavailable.
- **Selection Logic:**
  1. If the pilot requests a specific gate: approve if empty and `radius >= required_radius`; otherwise report why (e.g., *"Gate B4 is occupied by Lufthansa A320"* or *"Gate C12 is too small for A380 Super"*) and offer the closest compatible empty gate.
  2. Otherwise, pick the best empty gate meeting `radius >= required_radius` (preferring matching gate size tier so an A320 doesn't unnecessarily steal an A380 stand when medium gates exist, and preferring proximity to the vacated runway exit).

### 4.4 SimBrief OFP & Weather
- **SimBrief:** Fetches latest OFP JSON, extracting callsign, ICAO aircraft type, wake category (`SUPER` / `HEAVY` / `MEDIUM`), origin, destination, route, SID, STAR, cruise FL, planned runways, and full navlog fix list (with lat/lon and TOD coordinates).
- **Weather:** Fetches live METAR from `aviationweather.gov` for origin/destination/requested airports, paired with live SimConnect ambient wind and QNH at the aircraft (noting if sim weather differs from real-world METAR—e.g., when using custom weather presets).

### 4.5 Regional Phraseology & Modular `.md` Instructions
- Region auto-detection from ICAO prefix:
  - `K*`, `PA*`, `PH*`, `TJ*`, `TI*`, `PG*` → `FAA` (`inHg`, FL180 transition)
  - `C*` → `ICAO_CA` (`inHg`, FL180 transition, Canadian/ICAO phrasing)
  - All other prefixes (`E*`, `L*`, `O*`, `V*`, `W*`, `R*`, `Y*`, `S*`, `F*`, etc.) → `ICAO` (`hPa`, local transition altitude)
- Prompt files loaded by OpenCode:
  - `prompts/atc-core.md` — Controller persona, brevity, obedience rules (scenic runways, preferred gates), frequency-gating enforcement, fallback taxiway phrasing, state update obligations.
  - `prompts/phraseology-icao.md` — ICAO standard calls, QNH, Transition Level, "Line up and wait", "Decimal", climb/descent FL wording.
  - `prompts/phraseology-faa.md` — FAA standard calls, Altimeter inHg, "Point", "Heavy/Super" callsigns, "Climb and maintain".

### 4.6 ATC State Machine & Proactive Event Watcher
**Flight Phases:**
`PREFLIGHT` → `CLEARANCE` → `PUSH_START` → `TAXI_OUT` → `HOLD_SHORT` → `TAKEOFF` → `DEPARTURE` → `ENROUTE` → `DESCENT` → `APPROACH` → `FINAL` → `LANDED_TAXI_IN` → `PARKED`

**Proactive Event Triggers (pushed to `opencode serve` via HTTP `POST /session/{id}/message`):**
- Only fires on meaningful state transitions with debounce/cooldowns (never spams the LLM):
  1. **Hold-short reached:** Aircraft slows near assigned runway hold-short → Tower checks FSLTL final & issues lineup/takeoff or hold-short instruction.
  2. **Airborne handoff:** Airborne + > 1,200–1,500 ft AGL → Tower hands off to Departure (`Contact Departure <freq>`).
  3. **Step-climb:** Within 1,500 ft of cleared altitude while below cruise FL → Departure/Center issues next climb clearance or handoff to Center.
  4. **FIR/Center handoff:** Crossing major enroute distance/FIR boundary → Handoff to next Center frequency.
  5. **Approaching TOD:** Within 15–20 NM of SimBrief TOD → Center issues descent clearance + expected STAR/runway.
  6. **Approach boundary:** Within ~35–40 NM of destination → Handoff to Approach → vectors/STAR/approach clearance → handoff to Tower at ~10–12 NM final.
  7. **Runway vacated:** Groundspeed drops below ~25 kt and aircraft leaves runway centerline after landing → Tower hands off to Ground with size-checked empty gate + taxi route.
  8. **Traffic alert:** FSLTL traffic comes within 3 NM laterally and 1,000 ft vertically (with 60 s per-target cooldown).

---

## 5. MCP Tool Surface

The C# MCP Server exposes a focused, well-typed toolset to OpenCode:

| Tool | Purpose |
|---|---|
| `load_simbrief_plan` | Fetches latest SimBrief OFP and initializes flight plan, wake category, navlog, and TOD. |
| `get_atc_context` | One-stop snapshot: aircraft state, active COM1/COM2 frequencies, frequency-gate validation (`OK` / `WRONG_PREVIOUS` / `NO_RESPONSE`), current flight phase, active controller, cleared alt/rwy/gate, and ICAO/FAA region info. |
| `get_airport_info` | Returns runways, headings/lengths, COM frequencies (ATIS/Del/Gnd/Twr/App), transition altitude, and region style from SimConnect Facility API. |
| `get_weather` | Live METAR/ATIS summary for an ICAO + live sim ambient wind/QNH comparison. |
| `get_nearby_traffic` | Live FSLTL traffic within radius with clock position, distance, relative altitude, and on-ground/airborne state. |
| `check_runway_clear` | Checks runway occupancy and short-final corridor for a requested runway (e.g., `05L`) against FSLTL traffic. |
| `get_taxi_route` | Computes real A* taxiway path from current position to runway hold-short or from runway exit to gate (or returns `FALLBACK_PREFERRED_ROUTE` if scenery graph is incomplete). |
| `find_available_gates` | Lists compatible empty gates (filtered by aircraft wingspan/radius + FSLTL occupancy) or validates a pilot-requested gate. |
| `update_atc_state` | **State write-back tool:** Called by the LLM whenever it issues a clearance, runway assignment, gate assignment, cleared altitude, squawk, or frequency handoff—keeping the Frequency Gate and Proactive Event Watcher in sync with what ATC actually said. |

---

## 6. Planned Repository Structure

```text
OpenATC/
├── PLAN.md
├── .gitignore
├── config/
│   ├── openatc.example.json       # SimBrief username, OpenCode URL/port, watcher thresholds
│   └── aircraft-profiles.json     # Wingspan / min parking radius / wake category overrides
├── data/
│   └── enroute-centers.json       # Lightweight FIR/Center callsigns & frequencies
├── prompts/
│   ├── AGENTS.md                  # OpenCode entrypoint linking ATC rules & tool usage
│   ├── atc-core.md                # Core persona, obedience rules, freq-gating, fallbacks
│   ├── phraseology-icao.md        # ICAO phraseology & procedures
│   └── phraseology-faa.md         # FAA phraseology & procedures
├── scripts/
│   └── start-openatc.ps1          # One-command launcher: opencode serve + OpenATC + attach TUI
└── src/
    ├── OpenATC.Server/            # .NET 9 C# MCP Server + SimConnect + Event Watcher
    │   ├── SimConnect/            # Real & Mock ISimConnectClient, Telemetry, Traffic, Facility API
    │   ├── Navigation/            # Airport graph, A* taxi router, Gate allocator, Geometry helpers
    │   ├── Services/              # SimBrief client, METAR client, State Machine, Proactive Watcher
    │   ├── Tools/                 # [McpServerToolType] tool definitions
    │   └── Program.cs
    └── OpenATC.Tests/             # Unit tests (taxi router, gate sizing, freq gating, state machine)
```

---

## 7. Phased Implementation Roadmap

### Phase 0 — Scaffold & Tooling *(Done)*
- Create `.gitignore`, `.NET 9` solution (`OpenATC.Server` + `OpenATC.Tests`), `config/openatc.example.json`, and `prompts/` skeleton.
- Wire up `ModelContextProtocol` stdio/HTTP server + `ISimConnectClient` abstraction (with Mock mode for offline dev).
- Verify MSFS 2024 `SimConnect.dll` reference path on this machine.
- **Done when:** `dotnet build` and `dotnet test` pass, and OpenCode connects to the MCP server and lists tools.

### Phase 1 — Live Telemetry, Frequency Gating & Basic ATC (First Flightable MVP) *(Done & Live-Verified)*
- Implement live SimConnect connection & telemetry polling (aircraft position, altitude, heading, speeds, COM1/COM2, squawk).
- Implement `get_atc_context` and `update_atc_state` with strict COM frequency gating.
- Write initial `prompts/AGENTS.md`, `atc-core.md`, `phraseology-icao.md`, and `phraseology-faa.md`.
- **Done when:** You can sit at a gate in the FBW A32NX/A380X in MSFS 2024, talk to OpenATC in OpenCode, get handed off to a new frequency, get silence when on the wrong frequency, and hear the new controller as soon as you swap COM1 in the cockpit.

### Phase 2 — SimBrief OFP, Live Weather & Auto ICAO/FAA Switching *(Done & Live-Verified)*
- Implement `load_simbrief_plan` (callsign, route, SID/STAR, cruise FL, navlog, TOD, wake category `SUPER`/`HEAVY`/`MEDIUM`).
- Implement `get_weather` (`aviationweather.gov` METAR + live SimConnect ambient wind/QNH).
- Implement automatic ICAO vs. FAA region detection and test both a European airport (e.g., `EPWA` / `EDDF`) and a US airport (e.g., `KJFK` / `KLAX`).
- **Done when:** ATC automatically knows your filed SimBrief flight, uses `Super` in the A380, gives accurate weather, and auto-switches ICAO/FAA phraseology.

### Phase 3 — FSLTL Traffic Radar & Obedient Runway Conflict Checking *(Done & Live-Verified)*
- Implement SimConnect AI aircraft scanning (`get_nearby_traffic`).
- Implement runway corridor & short-final conflict checker (`check_runway_clear`).
- Tune `atc-core.md` obedience rules so pilot runway requests (e.g., RWY `05L`) are granted immediately when clear and held/sequenced realistically when FSLTL traffic is on final or occupying the runway.
- **Done when:** Requesting a non-standard runway succeeds when empty and accurately warns/holds short when an FSLTL jet is on approach.

### Phase 4 — MSFS 2024 Facility API, Taxiway Router & Size-Aware Gate Allocator *(Done & Live-Verified)*
- Implement MSFS 2024 Facility Data parser (`RUNWAY`, `FREQUENCY`, `TAXI_POINT`, `TAXI_PARKING`, `TAXI_PATH`, `TAXI_NAME`).
- Build A* taxiway router (`get_taxi_route`) with clean segment collapsing and `FALLBACK_PREFERRED_ROUTE` handling.
- Build size-aware empty gate allocator (`find_available_gates`) checking `TAXI_PARKING.RADIUS` against aircraft profiles + FSLTL ground occupancy.
- Unit-test graph pathfinding, fallback detection, and A380/A350/A320 gate filtering in `OpenATC.Tests`.
- **Done when:** Ground issues real in-sim taxiway clearances (falling back gracefully on broken scenery) and assigns only empty gates large enough for the A380/A350/A320.

### Phase 5 — Proactive Event Watcher & Full-Flight Handoffs *(Done & Live-Verified)*
- Implement background **Proactive Event Watcher** connected to `opencode serve` HTTP API (`POST /api/session/{id}/synthetic`).
- Add bundled `data/enroute-centers.json` for realistic cruise Center callsigns/frequencies.
- Implement debounced triggers for hold-short, airborne Departure handoff, step-climb, TOD descent, Approach/Tower handoffs, runway vacate, missed-handoff reminder, and FSLTL traffic alerts.
- **Done when:** A full gate-to-gate IFR flight runs with ATC proactively handing you off, stepping you up, clearing TOD descent, and assigning a taxi-in route after landing.

### Phase 6 — Polish, Departure Frequency UX & Launcher *(Done)*
- Create `scripts/start-openatc.ps1` to launch `opencode serve`, OpenATC, and attach the OpenCode TUI in one command *(Done)*.
- Create `start-openbot.bat` standalone launcher for OpenBot and other HTTP MCP harnesses *(Done)*.
- Document setup, harnesses, and customization of `.md` rules in `README.md` *(Done)*.
- Clean up FSLTL traffic labels (`$$:` prefix, duplicate flight numbers), add `current_stand` to `get_atc_context`, and deduplicate airport frequencies *(Done)*.
- Expand `prompts/` (`atc-core.md`, `phraseology-icao.md`, `phraseology-faa.md`) with departure frequency on takeoff/clearance, readback rules, go-around/RTO, and full `MAYDAY`/`PAN-PAN` emergency playbooks *(Done)*.

### Phase 7 — Local Text-to-Speech (TTS) & VHF Aviation Radio Overlay ($0 Extra Cost) *(Done & Live-Verified)*
Add realistic ATC voice output with a VHF radio filter while keeping existing ~$20 AI subscriptions (zero paid TTS APIs, 0 MB GPU VRAM impact on MSFS 2024).

- **Local Neural TTS Engine (`ITtsProvider`):**
  - Support **Piper TTS** (local ONNX via `sherpa-onnx`, CPU-only, regional accents for US, GB, PL, DE) with Windows built-in SAPI fallback.
- **Aviation Speech Normalizer (`RadioSpeechNormalizer`):**
  - Normalizes raw ATC text before synthesis (frequencies, runways, FLs, QNH/altimeter, squawks, phonetic taxiways, `9` → *"niner"*).
- **VHF AM Radio DSP Filter (`VhfRadioFilter` via `NAudio`):**
  - 300 Hz–3,000 Hz narrowband bandpass, dynamic compression/soft-clipping, subtle VHF static floor (+ static burst on `NO_RESPONSE`), PTT key-up click + squelch tail, and configurable Windows output device/volume/speech rate.
- **Per-Position & Regional Voice Assignment (`data/voices.json`):**
  - Distinct voice/pitch per controller position and regional accents by airport ICAO prefix.
- **Subscription-Friendly Harness Integration:**
  - **OpenCode SSE listener (`OpenCodeListener`):** Automatically speaks finished assistant replies from `opencode serve` (zero extra tokens).
  - **Universal MCP hook (`speak_transmission`):** Automatically exposed in standalone mode for OpenBot / Claude Code / Codex / Antigravity CLI (`agy`).

### Phase 8 — Response Latency & Roundtrip Optimization *(Done & Live-Verified)*
Cut typical ATC response latency from 10–45 s (5–6 sequential MCP turns) down to **~2–6 s (2–3 turns)** across all harnesses (verified: Mayday benchmark dropped 40% from `18 steps · 45s` to `13 steps · 27s` on Gemini Helium), and minimize time-to-first-audio without sacrificing accuracy.

- **1. Bundle Voice Into `update_atc_state` (`say` parameter):**
  - Added optional `say` parameter to `update_atc_state` so standalone MCP harnesses record clearances/handoffs and trigger local VHF voice playback in a single tool call, with deduplication (`HandedOverReplies`) so calling both never double-speaks.
- **2. Richer `get_atc_context` Snapshot:**
  - Embedded airport `runways`, active-runway traffic status, closest moving traffic, and cached METAR directly into `get_atc_context` to eliminate routine lookup roundtrips.
- **3. Phrase-Streaming Local TTS (`PiperTts` + `RadioVoice`):**
  - Plays the first synthesized phrase immediately (with PTT key-up click) while synthesizing subsequent phrases in parallel, with configurable `Voice.Threads`.
- **4. Parallel Tool-Calling Prompt Hygiene:**
  - Updated `prompts/AGENTS.md` and `README.md` with parallel tool-calling guidance and low-latency reasoning settings.

### Phase 9 — Built-In Radio Web UI & Universal Proactive ATC *(Done & Live-Verified)*
Bring full proactive ATC (with **100% hidden `[ATC_EVENT]` triggers**), automatic VHF voice, and low-latency replies outside OpenCode via a dedicated Radio Web UI served directly by `OpenATC.Server` at `http://127.0.0.1:5210/` — while keeping `/mcp` working unchanged for external harnesses.

- **1. Pluggable AI Brain Layer (`IAtcBrain`):**
  - Abstracts how a pilot message or proactive `[ATC_EVENT]` becomes an ATC reply, configured under `OpenAtc:Brain` in `config/openatc.json` (no secrets committed):
    - **`OpenAiCompatibleBrain` (Direct API — fastest, ~1–3 s):** Connects to any OpenAI-compatible tool-calling endpoint (DeepSeek, OpenRouter, OpenAI, Gemini OpenAI-compat, local Ollama/LM Studio) using an in-process C# tool loop (zero MCP/HTTP roundtrip overhead) and **pre-injects** live `get_atc_context` on every turn so most calls finish in 1–2 turns.
    - **`OpenCodeBrain` (Uses existing OpenCode / OpenCode Go $20 sub):** Talks to local `opencode serve` over HTTP + SSE while keeping synthetic triggers hidden in the Radio UI.
    - **`CliBrain` (Uses existing $20 CLI subs — Claude Code / Codex / Antigravity CLI `agy`):** Runs headless/resumed single-turn CLI calls (`claude -p --resume`, `codex exec resume`, `agy -p --resume`) with OpenATC's `/radio/mcp` attached so users can keep their existing subscription with full proactive ATC.
- **2. Universal Proactive Orchestrator (`RadioSession` + `WatcherService`):**
  - Decouples `WatcherService` from OpenCode: whenever `EventWatcher` fires a milestone (hold-short, lineup, airborne Departure handoff, step-climb, Center boundary, TOD descent, Approach/Tower handoffs, landing, vacate, traffic alert, missed handoff), it routes straight into `RadioSession` (serialized with pilot transmissions so controller and pilot turns never collide).
  - **100% hidden triggers:** `[ATC_EVENT]` prompts run under the hood and are **never shown** in the Radio Web UI — only the controller's finished radio call appears (and plays immediately via `RadioVoice.Transmit`, with zero extra `speak_transmission` tool calls).
- **3. Built-In Radio Web UI (`http://127.0.0.1:5210/` + SSE `/radio/stream`):**
  - Served directly from `OpenATC.Server` (`wwwroot/` — lightweight vanilla HTML/CSS/JS, zero Node/npm build step; works cleanly on a second monitor or tablet).
  - **Live Flight & Radio Top Bar (1 Hz SSE):**
    - Sim status badge (`Live MSFS 2024` / `Mock` / `Disconnected`).
    - Live **COM1 & COM2** active/standby frequencies + TX indicator, color-coded against the active controller (`OK` green, `WRONG_PREVIOUS` amber, `NO_RESPONSE` red/muted).
    - Active controller & expected frequency, flight phase, airport ICAO + `current_stand`, live QNH/altimeter, assigned vs. live squawk & transponder mode, and wake category.
    - One-click controls: **Load/Refresh SimBrief**, **New Flight**, **Voice Mute / Volume**, and **Test Voice**.
  - **Clean Radio Transcript & Pilot Input:**
    - Displays only pilot calls, ATC replies (with `[freq · station]` badge & timestamp), and `[static]` indicators — zero tool dumps, zero `[ATC_EVENT]` clutter.
    - Optional collapsible **Airport & Traffic Panel** (in-sim frequencies list for quick COM tuning, SimBrief route/SID/STAR/TOD summary, and nearby FSLTL traffic table).
  - **Localhost-Only API Endpoints:**
    - `GET /` — Radio Web UI
    - `GET /radio/stream` — SSE stream for live top-bar telemetry, incoming messages, and controller-speaking/thinking status
    - `POST /radio/transmit` — Send a pilot radio call
    - `POST /radio/simbrief` — Load or refresh SimBrief OFP
    - `POST /radio/reset` — Reset ATC state & session for a new flight
- **4. Launcher & Backward Compatibility:**
  - Add a one-click launcher (`start-radio.bat` and `scripts/start-openatc.ps1 -Web`) that starts `OpenATC.Server` and opens `http://127.0.0.1:5210/` in the browser.
  - Keep `/mcp` fully functional alongside the Web UI so OpenCode, OpenBot, Claude Code, Codex, and Antigravity CLI (`agy`) continue working without breaking changes.
- **Done when:** You can launch OpenATC in browser Radio UI mode (Live MSFS 2024 or Mock), fly with your chosen brain (`Direct API`, `OpenCode`, or `Claude/Codex/Agy CLI`), receive proactive ATC handoffs/climbs/TOD/traffic calls with **zero `[ATC_EVENT]` messages shown in chat**, hear every transmission automatically through Piper + VHF, and all unit + HTTP/SSE integration tests pass.

### Phase 10 — Local Speech-to-Text (STT) & Throttle/HOTAS Push-to-Talk ($0 Extra Cost) *(Done — Live-Tested)*
Enable 100% hands-free voice ATC inside the Radio Web UI by letting pilots bind a physical throttle, yoke, or HOTAS button (or keyboard/mouse hotkey) and speak directly to ATC while MSFS 2024 stays fullscreen/focused — running locally on CPU at $0/month and 0 MB GPU VRAM.

- **1. Local Speech-to-Text Engine (`ISpeechRecognizer` via `sherpa-onnx`):**
  - Reuses the already-installed `org.k2fsa.sherpa.onnx` package (`OfflineRecognizer`) — no new AI/ML runtimes needed, CPU-only so MSFS 2024 keeps 100% of GPU VRAM.
  - Uses **NVIDIA Parakeet TDT 0.6B v2** int8 by default (460 MB download): the most accurate with numbers in a comparison on synthetic pilot calls with British, American, Polish and German accents, at ~0.3–0.7 s for a 3–6 s call on 4 threads. **Whisper `base.en`** is the smaller choice. Whisper `small.en` (~1.9 s) was too slow, and Parakeet 110M dropped digits.
  - Add `scripts/install-stt.ps1` (matching `scripts/install-voices.ps1` with SHA-256 verification and atomic unpack) to download the model into `%LOCALAPPDATA%\OpenATC\stt\`.
  - Clean transcript filtering: ignore accidental short taps (< 250 ms) and silence below energy threshold, strip model artifacts (`[BLANK_AUDIO]`, `(music)`, etc.), and rely on live `[ATC_CONTEXT]` (callsign, airport, runways, SimBrief plan) so minor phonetic variations are understood accurately by the ATC brain.
- **2. Windows Microphone Capture (`IMicrophoneCapture` via `NAudio.Wasapi`):**
  - Reuses `NAudio.Wasapi` (`WasapiCapture`) to record from the configured headset microphone (`Stt:InputDevice`, substring match like `"Headset"`, blank = Windows default communications device) and resample in memory to 16 kHz mono float32.
  - Safety max recording length (default 30 s) so a stuck switch cannot grow memory unbounded.
  - Optional subtle PTT key-up / key-down sidetone click through `IAudioOutput` for instant headset feedback without looking away from the cockpit.
- **3. Background Throttle / Yoke / HOTAS & Hotkey PTT (`IPttWatcher`):**
  - **Runs natively inside `OpenATC.Server` on Windows** (not relying on the browser Gamepad API, which pauses when MSFS 2024 has window focus).
  - **Flight Controller Input (Windows Raw Input HID, no extra package):** Reads up to **128 buttons** (not POV hat directions) on any USB flight peripheral (Thrustmaster TCA Airbus Quadrant/Sidestick, Honeycomb Alpha/Bravo, WinWing, Virpil, VKB, Logitech, Xbox) even while MSFS 2024 is fullscreen/focused.
  - **Keyboard & Mouse Hotkeys:** Also supports binding a global key or mouse side button (e.g., `Right Ctrl`, `Caps Lock`, `Mouse4`/`Mouse5`).
  - **One-Click Interactive Binding:** `POST /radio/ptt/bind` listens across all connected controllers and keyboard/mouse for ~10 s; the first button pressed is captured and saved cleanly to `config/openatc.json` (device name/GUID + button index, or key code).
  - **Web UI Hold-to-Talk Fallback:** Click-and-hold mic button in the Radio Web UI for pilots without a hardware binding.
- **4. Configuration (`OpenAtc:Stt` in `config/openatc.example.json`):**
  - `Enabled` (default `true`; stays gracefully idle when no STT model is installed)
  - `Model`, `ModelsPath` (default `%LOCALAPPDATA%\OpenATC\stt`), `Threads` (`0` = auto 2–4 CPU threads)
  - `InputDevice` (microphone name substring; empty = Windows default communications mic)
  - `Ptt` (`Kind`: `None` | `Joystick` | `Key`, `DeviceId`, `DeviceName`, `Button`, `Key`)
  - `AutoTransmit` (`true` = transcribe and immediately call `RadioSession.Transmit(text)` for hands-free flying; `false` = put recognized text into the Web UI input box to review/edit before sending)
  - `SidetoneClick` (`true`), `MinimumDurationMs` (`250`), `MaxDurationSeconds` (`30`)
- **5. Radio Web UI & Endpoints (`wwwroot/` + SSE `/radio/stream`):**
  - Live **`TX`** / **`TRANSCRIBING`** status lamp and input mic level indicator in the Radio Web UI while PTT is held.
  - Toolbar controls: **Hold-to-Talk** mic button + **Mic & PTT** dialog (pick input device, click **"Bind throttle button or key..."**, toggle **Auto-transmit**, run **Test Mic**, view installed STT model).
  - Localhost + `Origin` CSRF-protected endpoints:
    - `GET /radio/stt` — installed STT models, input audio devices, connected flight controllers, and active PTT binding
    - `POST /radio/stt` — update mic device, auto-transmit, or enabled state (saving user choices to `config/openatc.json`)
    - `POST /radio/ptt/bind` & `POST /radio/ptt/unbind` — capture the next throttle/joystick/key press and save it as the PTT binding, or remove it
    - `POST /radio/ptt/start` & `POST /radio/ptt/stop` — Web UI hold-to-talk start/stop triggers
    - `POST /radio/stt/test` — record & transcribe a test phrase without transmitting to ATC
- **6. Testing & Verification (`SttTests.cs`):**
  - Unit tests with fake `IMicrophoneCapture`, fake `ISpeechRecognizer`, and fake `IPttWatcher`: PTT press/release lifecycle, short-tap & silence rejection, max-duration cutoff, auto-transmit vs. draft-to-input mode, interactive bind capture, and SSE `tx`/`transcribing`/`draft` updates.
  - **Done when:** You can bind a button on your throttle/HOTAS from the Radio Web UI, stay fullscreen in MSFS 2024, hold the button and speak a clearance/taxi/takeoff call, see it transcribe locally in < 1 s into the Web UI transcript, and hear ATC reply in your headset via Piper + VHF — with all unit and integration tests passing.

### Phase 11 — Speech Recognition Accuracy, Accent Resilience & Audio Polish *(Implemented — Awaiting Live Test)*
Eliminate clunky STT feel, clipped opening syllables, and misheard aviation/accented phrases while keeping $0 local CPU execution as the default.

Measured on 126 synthetic pilot calls (9 voices: Polish, German, British and American accents), as errors in spoken digits:

| Condition | Parakeet v2 before | With this phase |
|---|---|---|
| Clean | 7.8% | 4.3% |
| First and last syllable clipped | 11.7% | 5.3% |
| Fan noise | 14.0% | 5.9% |
| Quiet microphone | 8.4% | 5.6% |

- **1. Audio Preprocessing & Zero-Cutoff Recording (`Microphone.cs` + `SpeechAudioFilter`):**
  - **80 Hz high-pass filter:** Strips PC fan noise, desk bumps, breath pops, and MSFS engine/subwoofer rumble before recognition.
  - **RMS / peak gain normalization + soft limiter:** Brings quiet headset mics up to an optimal level so accented consonants (`t`/`d`/`th`/`r`) stay crisp instead of being starved.
  - **200 ms leading & trailing silence padding:** Prevents Parakeet TDT and Whisper from dropping the first or last syllable on tight PTT releases.
  - **Optional rolling pre-roll buffer (`Stt:KeepMicWarm`):** Keeps a tiny ~250 ms rolling capture buffer for wired/USB microphones so speaking the instant you press your throttle button never chops off the first word *(kept off by default for Bluetooth headsets that drop audio quality into HFP mode when a mic stays open; toggleable in the Mic & PTT dialog)*.
- **2. Accent-Resilient Local Models (`scripts/install-stt.ps1` + `SpeechRecognizer.cs`):**
  - Add **NVIDIA Parakeet TDT 0.6B v3 (`int8`)** (trained across 25 European languages including Polish) as an option. It was expected to beat v2 on accented English but did worse on the synthetic calls (11.2% wrong digits), so **v2 stays the default** until a real voice says otherwise.
  - Add multilingual **Whisper `large-v3-turbo` (`int8`)** / multilingual `small` as selectable options in `install-stt.ps1` (verified SHA-256 hashes) and selectable in the Mic & PTT dialog. Turbo gets 6.5% of digits wrong without hotwords, but takes about 3.4 s per call.
- **3. Dynamic Aviation Hotwords & Context Biasing (`SpeechRecognizer.cs`):**
  - Enable `sherpa-onnx` `modified_beam_search` + dynamic hotwords on transducer models (with configurable `Stt:HotwordsScore` and clean greedy fallback when unsupported). The default of `1.0` got the most right; from `1.5` on, words appeared that nobody had said. The beam search of sherpa-onnx 1.13.8 sometimes returns nothing, so such a call is decoded again with the silence around it shifted.
  - Build hotwords automatically from the live flight (`AtcState` + `FlightPlan` + cached `AirportLayout`): airline, origin/destination airport names, SID/STAR & waypoint names, station names, plus core aviation vocabulary (`QNH`, `altimeter`, `squawk`, `flight level`, `line up`, `hold short`, `wilco`, `roger`, `mayday`, `pan-pan`, `niner`, `decimal`, `taxi`, `pushback`). **No runways, squawks or other numbers:** a model that expects the assigned value hears it even when the pilot reads back another one, which is the mistake ATC has to catch. The NATO alphabet made results slightly worse, so it is left out as well.
- **4. STT-Tolerant ATC Prompting (`prompts/AGENTS.md` / `prompts/atc-core.md`):**
  - Add concise guidance instructing the ATC brain that pilot transmissions may arrive from speech-to-text with phonetic/spelling quirks (e.g., *"Q and H"*, *"locked 123"*, *"minor"* for *"niner"*, *"runway to nine"*), and to interpret them generously using `[ATC_CONTEXT]` without commenting on transcription artifacts.
- **5. Optional Cloud / Local-Server Transcription API (`Stt:Provider = "Local" | "Api"`):**
  - Keep free local `sherpa-onnx` as default, and optionally allow pointing `Stt:Api` at any OpenAI-compatible `/audio/transcriptions` endpoint (e.g., Groq `whisper-large-v3-turbo`, OpenAI `gpt-4o-mini-transcribe`, or a local `whisper.cpp` server), passing active callsign/airport/runways in the `prompt` hint for near-perfect accented recognition in ~200 ms.
- **6. Testing & Verification (`SpeechTests.cs`):**
  - Unit tests covering high-pass/normalization/silence-padding DSP, rolling pre-roll capture, dynamic aviation hotword generation, and mocked `/audio/transcriptions` HTTP client.
  - **Done when:** Accented aviation calls (clearances, readbacks, runway requests, Maydays) transcribe cleanly without clipped opening words, recognize live callsigns/runways/QNH reliably, and all unit + integration tests pass.

---

## 8. Resolved Decisions (Reference)

1. **MSFS 2024 SDK:** Installed at `C:\MSFS 2024 SDK\`; `OpenATC.Server` loads `SimConnect.dll` dynamically at runtime (no compile-time SDK dependency).
2. **Missed Frequency Switch:** Configurable via `MissedHandoffReminderSeconds` (default `120` s — old controller reminds once; `0` disables for strict silence).
3. **Proactive & Harness Flexibility:** `opencode serve` powers proactive `[ATC_EVENT]` calls in OpenCode; standalone `OpenATC.Server.exe` works with any Streamable HTTP MCP harness (e.g., OpenBot / Gemini Helium, Claude Code, Codex) at `http://127.0.0.1:5210/mcp`.
