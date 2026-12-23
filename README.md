# OpenATC

**AI-powered Air Traffic Control for Microsoft Flight Simulator 2024**, exposed as a local **MCP (Model Context Protocol)** server with live SimConnect telemetry, cockpit COM frequency gating, FSLTL traffic awareness, real in-sim taxiway routing, SimBrief integration, and free local VHF-filtered voice synthesis.

Bring your own AI subscription and model — OpenATC connects to **OpenCode**, **OpenBot**, **Claude Code**, **Codex CLI**, **Gemini CLI**, **Cursor**, or any Streamable HTTP MCP client.

---

## Features

- **Live MSFS 2024 Integration (SimConnect):** Reads position, altitude, heading, speeds, transponder code & mode, ambient wind/QNH, live aircraft wingspan, and COM1/COM2 active/standby radios. Tested with **FlyByWire A32NX / A380X**, **iniBuilds A350**, **PMDG**, and default aircraft.
- **Cockpit Radio Frequency Gating:** Checks your active transmitting radio (`COM1` or `COM2`) on every call:
  - **Correct frequency:** Active controller answers normally.
  - **Still on previous frequency:** Previous controller reminds you of the handoff.
  - **Any other frequency:** `[static - no response]` (with a real VHF static burst in audio).
- **Live Scenery Taxiway Routing & Size-Aware Empty Gates:** Queries the loaded MSFS 2024 airport layout directly via the SimConnect Facility Data API (including streamed default airports and payware sceneries).
  - Computes shortest-path taxiway clearances with runway-crossing hold-short awareness (falling back gracefully to *"via preferred route"* if a scenery's taxiway graph is broken).
  - Allocates empty gates/stands checked against your aircraft's live wingspan and parked FSLTL aircraft, so an A380 or A350 is never routed to an undersized or occupied stand.
- **FSLTL & AI Traffic Awareness:** Scans live AI aircraft within 50 NM for clock-position traffic advisories, occupied stands, and runway/short-final/crossing-runway conflict checks. Pilot runway requests (e.g., scenic departure on `05L`) are approved whenever clear and sequenced realistically when traffic is on final.
- **SimBrief Flight Plans & Live Weather:** Fetches your latest SimBrief OFP (callsign, aircraft type, `Super`/`Heavy` wake category, origin/destination, SID/STAR, route, cruise FL, planned runways, and Top of Descent) and pulls real-world METARs from `aviationweather.gov` compared against live sim QNH.
- **Auto-Switching ICAO & FAA Phraseology:** Switches phraseology, altimeter units (`hPa` vs `inHg`), transition altitudes, and `Heavy`/`Super` callsign rules automatically by airport region — all customizable in plain Markdown under `prompts/`.
- **Proactive ATC *(with OpenCode)*:** Background event watcher detects holding short, airborne handoffs, step-climbs, Center boundaries, Top of Descent, Approach/Tower handoffs, runway vacate, traffic conflicts, and missed handoffs without polling the LLM.
- **Free Local VHF Radio Voice (TTS):** Runs CPU-only **Piper** neural voices (`sherpa-onnx`, with Windows SAPI fallback) through an aviation speech normalizer and a VHF AM radio DSP chain (300 Hz–3 kHz bandpass, compression, subtle static floor, PTT click & squelch tail). Different voice per controller position and optional regional accents (US, GB, PL, DE) — **$0/month extra**, **0 MB GPU VRAM**.

---

## Example Exchange

```text
Pilot (COM1 121.400): Honolulu Clearance, LOT 123 at gate E10, requesting IFR to KLAX
ATC   (Delivery):     LOT 123 Heavy, Honolulu Clearance Delivery, cleared to Los Angeles airport,
                      as filed, maintain 5000, expect flight level 350 one zero minutes after
                      departure, departure frequency 118.300, squawk 4251.

Pilot (COM1 121.400): Cleared to KLAX as filed, maintain 5000, expect FL350, dep 118.300, squawk 4251, LOT 123
ATC   (Delivery):     LOT 123 Heavy, readback correct, contact Honolulu Ground 121.800.

Pilot (COM1 121.900): Honolulu Ground, LOT 123 ready to taxi runway 08R
ATC   (Wrong freq):   [static - no response on 121.900]

Pilot (COM1 121.800): Honolulu Ground, LOT 123 Heavy at gate E10, request taxi runway 08R
ATC   (Ground):       LOT 123 Heavy, Honolulu Ground, runway 08R, taxi via Z, A, RB,
                      hold short of runway 08R, altimeter 29.92.
```

---

## Architecture

```text
MSFS 2024 + FSLTL (SimConnect)          SimBrief OFP + aviationweather.gov
             │                                          │
             └───────────────────┬──────────────────────┘
                                 ▼
              OpenATC.Server (.NET 9 / C# — port 5210)
              • Live telemetry, COM1/2 gate & FSLTL radar
              • SimConnect Facility API → A* taxi router & gate allocator
              • Proactive Event Watcher (OpenCode)
              • Local Piper/SAPI TTS + NAudio VHF radio filter → Headset
                                 │
                   Streamable HTTP MCP (/mcp)
                                 ▼
         OpenCode | OpenBot | Claude Code | Codex | Gemini CLI | etc.
              + prompts/ (AGENTS.md, atc-core.md, ICAO/FAA .md)
```

---

## Requirements

- **Windows** with **.NET 9 SDK**
- **MSFS 2024 SDK** (`SimConnect.dll`, 64-bit) — inside MSFS 2024, enable **Developer Mode**, then click **Help > SDK Installer** (just SDK Core is needed; you can turn Developer Mode back off afterward).
  - OpenATC auto-detects `SimConnect.dll` via `MSFS2024_SDK` or `C:\MSFS 2024 SDK` (or set `SimConnectDllPath` in `config/openatc.json`).
  - *The SDK is not needed to build or to run Mock mode.*
- **An MCP-capable AI harness** (see below).

---

## Supported AI Harnesses

OpenATC is a standard **Streamable HTTP MCP server** (`http://127.0.0.1:5210/mcp`), so it works with any MCP-compatible client:

| Harness | Mode | Proactive ATC | Local VHF Voice | How to Launch |
|---|---|---|---|---|
| **OpenCode** *(2.x)* | Full | Yes (`opencode serve`) | Automatic (zero extra tokens) | `.\scripts\start-openatc.ps1` |
| **OpenBot** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` |
| **Claude Code** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + `claude mcp add` |
| **Codex CLI** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + `config.toml` |
| **Gemini CLI** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + `settings.json` |
| **Cursor / VS Code / Any HTTP MCP client** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + MCP URL |

> **Why the difference?** When launched via `scripts/start-openatc.ps1`, OpenATC connects to OpenCode's local server API to push proactive controller callouts and listen to finished replies for TTS automatically. When run standalone (`start-openbot.bat`), OpenATC adds a `say` parameter to `update_atc_state` (records the clearance and speaks it in one call) and a `speak_transmission` tool for replies that change nothing, so any client can play replies through the VHF voice pipeline.

---

## Quick Start

### 1. *(Optional)* Download Neural Voices
Without this step, OpenATC falls back to built-in Windows voices. To install free local **Piper** neural voices (~360 MB total, or pick specific regions like `-Region GB,PL`):

```powershell
.\scripts\install-voices.ps1
.\scripts\start-openatc.ps1 -TestVoice                # hear all 6 controllers + list audio devices
.\scripts\start-openatc.ps1 -TestVoice -Airport KJFK  # preview US accent & FAA phrasing
```

### 2. *(Optional)* Configure SimBrief & Audio
Copy `config/openatc.example.json` to `config/openatc.json` (gitignored):

```jsonc
{
  "OpenAtc": {
    "SimBriefUsername": "your_simbrief_username",
    "MissedHandoffReminderSeconds": 120,
    "Voice": {
      "Enabled": true,
      "OutputDevice": "",        // e.g. "Headset" (blank = Windows default)
      "Volume": 0.8,
      "SpeechRate": 1.0,
      "Threads": 0,              // speech synthesis threads (0 = automatic, 2-4)
      "RegionalAccents": true
    }
  }
}
```

### 3. Fly

#### Option A: With OpenCode *(Full Proactive ATC + Auto Voice)*
```powershell
.\scripts\start-openatc.ps1
```
This builds OpenATC, starts a private `opencode serve` on port `5211` and OpenATC on `5210`, and opens the ATC chat with `prompts/opencode.jsonc` (sandboxed so the `atc` agent can only call OpenATC tools). Closing the chat stops both.

#### Option B: With OpenBot, Claude Code, Codex, Gemini CLI, or Any HTTP MCP Client
Double-click **`start-openbot.bat`** (or run `.\start-openbot.bat` in PowerShell). It builds and runs OpenATC standalone at `http://127.0.0.1:5210/mcp` with voice enabled (`say` / `speak_transmission`).

Then connect your harness:
- **OpenBot:** Add a **Streamable HTTP** MCP server pointing to `http://127.0.0.1:5210/mcp`, and paste the instructions from `prompts/AGENTS.md`, `prompts/atc-core.md`, `prompts/phraseology-icao.md`, and `prompts/phraseology-faa.md` into your agent prompt (they also tell the model how to pass its replies on to the voice).
- **Claude Code:**
  ```powershell
  claude mcp add --transport http openatc http://127.0.0.1:5210/mcp
  ```
- **Codex CLI (`~/.codex/config.toml`):**
  ```toml
  [mcp_servers.openatc]
  url = "http://127.0.0.1:5210/mcp"
  ```
- **Gemini CLI (`.gemini/settings.json`):**
  ```json
  {
    "mcpServers": {
      "openatc": { "httpUrl": "http://127.0.0.1:5210/mcp" }
    }
  }
  ```

### Loading Your SimBrief Plan
Generate your flight on SimBrief as usual, then tell ATC once in chat:
- `Load my SimBrief plan` *(if `SimBriefUsername` is set in `config/openatc.json`)*, or
- `Load my SimBrief plan, username <your_username>`

---

## Try It Without MSFS 2024 (Mock Mode)

Test the entire ATC + frequency-gating + voice loop without opening the simulator:

```powershell
.\scripts\start-openatc.ps1 -Mock    # with OpenCode
.\start-openbot.bat --mock           # standalone for OpenBot / other MCP clients
```

This spawns a virtual A320 parked at Warsaw (`EPWA`) with COM1 on `121.600`. Control the virtual cockpit or inject traffic from a second PowerShell window:

```powershell
# Tune COM1 to Ground (121.905)
Invoke-RestMethod http://127.0.0.1:5210/mock/aircraft -Method Post -ContentType application/json -Body '{"com1": 121.905}'

# Preview any custom ATC line live through the VHF voice pipeline
Invoke-RestMethod http://127.0.0.1:5210/voice/say -Method Post -ContentType application/json `
  -Body '{"text": "LOT 123, runway 29, cleared for take-off", "role": "Tower", "airport": "EPWA"}'
```

`POST /mock/aircraft` also supports `com2`, `com1Transmit`, `com2Transmit`, `squawk`, `onGround`, `altitudeFt`, `altitudeAglFt`, `airspeedKt`, `groundSpeedKt`, `verticalSpeedFpm`, `headingDeg`, `latitude`, `longitude`, `stationIdent`, and `stationType`. `POST /mock/traffic` replaces nearby mock traffic.

---

## MCP Tools

| Tool | Purpose |
|---|---|
| `get_atc_context` | Live cockpit snapshot: radio frequency gate (`OK` / `WRONG_PREVIOUS` / `NO_RESPONSE` / `SIM_DISCONNECTED`), aircraft state, `current_stand`, weather at aircraft, airport frequencies, runways, traffic on the assigned runway, closest traffic, recent METAR, nearest center, wake category, phraseology region, and active ATC state. |
| `update_atc_state` | Records clearances, phase transitions, runways, gates, altitudes, squawks, and frequency handoffs (validated against real in-sim airport frequencies). In standalone mode, `say` also speaks the transmission. |
| `start_new_flight` | Resets all ATC state for a fresh flight. |
| `load_simbrief_plan` | Fetches your latest SimBrief OFP (callsign, aircraft, SID/STAR, route, cruise FL, planned runways, TOD). |
| `get_airport_info` | Runways, headings/lengths, elevation, transition altitude, and COM frequencies from MSFS 2024. |
| `get_weather` | Real-world METAR (`aviationweather.gov`, cached 5 min) compared against live sim QNH. |
| `get_nearby_traffic` | Live FSLTL/AI aircraft within up to 50 NM with clock position, distance, and relative altitude. |
| `check_runway_clear` | Checks runway occupancy, 5 NM final, and crossing-runway finals (`CLEAR` / `IMMEDIATE_DEPARTURE_ONLY` / `HOLD_SHORT`). |
| `get_taxi_route` | Shortest-path taxiway routing to a runway holding point or stand, with runway crossings and `FALLBACK_PREFERRED_ROUTE` handling. |
| `find_available_gates` | Finds free stands large enough for your live wingspan (skipping FSLTL-occupied stands), or validates a requested gate. |
| `speak_transmission` | *(Standalone mode only)* Plays an ATC reply that changes no state through the local VHF voice pipeline. |

---

## Faster Replies

Most of the wait is the model thinking and making rounds of tool calls. A routine call should take two or three rounds: the context, the state update (which also speaks), and the written reply.

- **Pick a fast model and turn its reasoning down.** ATC needs quick, rule-following replies rather than deep thought.
- **OpenCode:** Reasoning levels are model *variants*, written after a `#`. Set one on the `atc` agent in `prompts/opencode.jsonc`, e.g. `"model": "provider/model#low"`. The top-level `"model"` setting ignores variants, variant names differ per model, and an unknown one is an error.
- **OpenBot and other clients:** Choose a fast model and the lowest reasoning/thinking level offered. If you pasted the prompts into your agent, paste the current `prompts/AGENTS.md` and `prompts/atc-core.md` again after updating OpenATC.
- **Voice:** Speech starts after the first phrase, while the rest is still being made. The server log shows the delay (`on the radio after ... ms`). If it is long, raise `Voice.Threads`; if the simulator stutters when ATC talks, lower it.

---

## Customization

- **ATC rules & phraseology:** Edit `prompts/atc-core.md`, `prompts/phraseology-icao.md`, and `prompts/phraseology-faa.md`.
- **Model (OpenCode):** Set `"model"` in `prompts/opencode.jsonc` (or pick a model inside OpenCode).
- **Voices & regional accents:** Edit `data/voices.json` to map ICAO prefixes, speakers, or pitch offsets. Set `RegionalAccents: false` in `config/openatc.json` to use British/American voices everywhere.
- **Enroute Center frequencies:** Edit `data/enroute-centers.json` to customize FIR/Center names and frequencies for your region.

---

## Known Limits

- Enroute center frequencies in `data/enroute-centers.json` are approximate and matched by nearest center; edit the file for exact local sectors.
- Taxiway names reflect your **loaded MSFS 2024 scenery** (which on some default airports can differ from the latest Navigraph charts). Broken scenery graphs fall back to *"via preferred route"*.
- SIDs and STARs are assigned from your SimBrief plan; ATC does not enforce lateral waypoint tracking or give radar separation vectors around AI traffic (it issues advisories and runway conflict holds).
- Accented Polish/German Piper voices can be harder to understand over the VHF filter than native GB/US voices (`RegionalAccents: false` switches them to GB; text is always in chat).

---

## Development

```powershell
dotnet build
dotnet test
```

- Live connection status: `http://127.0.0.1:5210/status`
- Loaded voices & audio devices: `http://127.0.0.1:5210/voice`
- See [PLAN.md](PLAN.md) for the full architecture and roadmap.

---

## Voice Credits & Licensing

Downloaded neural voices are [Piper](https://github.com/OHF-Voice/piper1-gpl) models run locally via [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (not bundled in this repository):

- **British (`en_GB-vctk`):** [VCTK](https://datashare.ed.ac.uk/handle/10283/3443) — CC BY 4.0
- **American (`en_US-libritts_r`):** [LibriTTS-R](http://www.openslr.org/141/) — CC BY 4.0
- **Polish (`darkman`) & German ([Thorsten](https://github.com/thorstenMueller/Thorsten-Voice)):** CC0

> **Note on redistribution:** `sherpa-onnx` 1.x includes `espeak-ng` (GPL-3.0). That only affects distributing pre-compiled binaries; sharing or cloning the OpenATC source code is unaffected.
