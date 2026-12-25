# OpenATC

**AI-powered Air Traffic Control for Microsoft Flight Simulator 2024**, exposed as a local **MCP (Model Context Protocol)** server with live SimConnect telemetry, cockpit COM frequency gating, FSLTL traffic awareness, real in-sim taxiway routing, SimBrief integration, and free local VHF-filtered voice synthesis.

Fly with the built-in **Radio Web UI** in your browser, answered by the AI you already have, or bring your own chat client — OpenATC connects to **OpenCode**, **OpenBot**, **Claude Code**, **Codex CLI**, **Antigravity CLI (`agy`)**, **Cursor**, or any Streamable HTTP MCP client.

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
- **Radio Web UI:** A radio panel at `http://127.0.0.1:5210/` with your live COM radios, the active controller, a clean transcript, airport frequencies, your flight plan and nearby traffic. Light and dark themes, with a colour for each controller position. Works with an API key, Claude Code, Codex CLI, OpenCode or Antigravity CLI (`agy`).
- **Push-to-Talk *(with the Radio Web UI)*:** Hold a button on your throttle, yoke or stick, a key or a mouse button, and speak to ATC while the simulator stays in front. Your speech is turned into text on your own computer (CPU only, **$0/month**, **0 MB GPU VRAM**), helped by the names in your flight plan; only the text goes to the AI. A transcription service can be used instead.
- **Proactive ATC *(with the Radio Web UI or OpenCode)*:** Background event watcher detects holding short, airborne handoffs, step-climbs, Center boundaries, Top of Descent, Approach/Tower handoffs, runway vacate, traffic conflicts, and missed handoffs without polling the LLM.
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
              • Radio Web UI (/) with its own AI connection
              • Proactive Event Watcher (Radio Web UI, OpenCode)
              • Local Piper/SAPI TTS + NAudio VHF radio filter → Headset
                                 │
                   Streamable HTTP MCP (/mcp)
                                 ▼
         OpenCode | OpenBot | Claude Code | Codex | Antigravity (agy) | etc.
              + prompts/ (AGENTS.md, atc-core.md, ICAO/FAA .md)
```

---

## Requirements

- **Windows** with **.NET 9 SDK**
- **MSFS 2024 SDK** (`SimConnect.dll`, 64-bit) — inside MSFS 2024, enable **Developer Mode**, then click **Help > SDK Installer** (just SDK Core is needed; you can turn Developer Mode back off afterward).
  - OpenATC auto-detects `SimConnect.dll` via `MSFS2024_SDK` or `C:\MSFS 2024 SDK` (or set `SimConnectDllPath` in `config/openatc.json`).
  - *The SDK is not needed to build or to run Mock mode.*
- **An AI to answer:** an API key, or one of the programs below, installed and signed in.

---

## Supported AI Harnesses

OpenATC is a standard **Streamable HTTP MCP server** (`http://127.0.0.1:5210/mcp`), so it works with any MCP-compatible client:

| Harness | Mode | Proactive ATC | Local VHF Voice | How to Launch |
|---|---|---|---|---|
| **Radio Web UI** *(built in)* | Full | Yes, triggers never shown | Automatic (zero extra tokens) | `.\start-radio.bat` |
| **OpenCode** *(2.x)* | Full | Yes (`opencode serve`) | Automatic (zero extra tokens) | `.\scripts\start-openatc.ps1` |
| **OpenBot** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` |
| **Claude Code** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + `claude mcp add` |
| **Codex CLI** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + `config.toml` |
| **Antigravity CLI (`agy`)** | Standalone MCP | Reactive | Yes (`speak_transmission`) | `.\start-openbot.bat` + `agy mcp add` |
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

#### *(Optional)* Talk Instead of Typing
Install the speech model once (460 MB download), then start the Radio Web UI:

```powershell
.\scripts\install-stt.ps1                       # Parakeet: fast and good with accents, about 0.8 GB of memory
.\scripts\install-stt.ps1 -Model WhisperTurbo   # accurate too, but several seconds per call
.\scripts\install-stt.ps1 -Model Whisper        # smaller and less accurate, about 0.5 GB of memory
```

Open **Mic & PTT** in the Radio Web UI, pick your microphone, press **Test microphone** and say a call, then press **Bind button or key** and press the button you want to hold while talking. The choices are saved to `config/openatc.json`. Without a bound button, hold **Hold to talk** in the browser.

Turn off **Send as soon as you let go** to check the recognized words before they are sent.

If you are often misunderstood:

- **Turn on "Keep the microphone open"** if your first word gets lost. Many microphones take a moment to open; an open one also catches the quarter second before you press. Leave it off for Bluetooth headsets.
- **Load your SimBrief plan.** Parakeet then expects the names of your airline, airports, stations and waypoints. It is never told to expect runways, squawks or other numbers, so a wrong readback is not heard as the right one.
- **Try another model.** Install one with `-Model ParakeetV3` or `-Model WhisperTurbo` and choose it under **Mic & PTT**.
- **Use a transcription service.** Set `Stt:Provider` to `Api` and fill in `Stt:Api` in `config/openatc.json`, for OpenAI, Groq or any service with an OpenAI-compatible `/audio/transcriptions`. Your recordings are then sent to that service.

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

#### Option A: Radio Web UI *(Full Proactive ATC + Auto Voice, Any AI)*
Double-click **`start-radio.bat`**. It builds and starts OpenATC and opens `http://127.0.0.1:5210/` in your browser. Type your calls at the bottom and tune the radios in the cockpit as usual. Closing the window stops everything.

Out of the box it uses the first of these it finds: a configured API, Claude Code, Codex CLI, OpenCode, Antigravity CLI (`agy`). To choose, set `Brain:Type` in `config/openatc.json`, or name it for one session:

```powershell
.\start-radio.bat Agy             # Api, Claude, Codex, OpenCode or Agy
.\start-radio.bat --mock Claude   # without the simulator
```

| `Brain:Type` | Uses | Notes |
|---|---|---|
| `Api` | An API key, or a local model | Normally the fastest. Works with DeepSeek, OpenRouter, OpenAI, Gemini, LM Studio, Ollama and other OpenAI-compatible services. The model must support tool calling. |
| `Claude` | Locally installed `claude` CLI | `claude` must be installed and signed in. Defaults to Sonnet with low effort. |
| `Codex` | Locally installed `codex` CLI | `codex` must be installed and signed in. Defaults to low effort. |
| `OpenCode` | Locally installed `opencode` CLI | Uses `opencode serve` with the model set in OpenCode, or `Brain:OpenCode:Model`. |
| `Agy` | Locally installed `agy` CLI | `agy` must be installed and signed in. Defaults to `gemini-4-hydrogen-low` with low effort (or set any model from `agy models`). |

For `Api`, put this in `config/openatc.json` (ignored by git, so the key stays on your computer):

```jsonc
"Brain": {
  "Type": "Api",
  "Api": {
    "BaseUrl": "https://api.deepseek.com",
    "Model": "deepseek-flash",
    "ApiKey": "your key",            // or "ApiKeyVariable": "NAME_OF_AN_ENVIRONMENT_VARIABLE"
    "ExtraBody": { "thinking": { "type": "disabled" } }   // DeepSeek only: answers without thinking first
  }
}
```

The AI can use the ATC tools only: the command line programs run with their file and shell access switched off. The page has no password, so it is reachable from this computer only.

#### Option B: With OpenCode *(Full Proactive ATC + Auto Voice)*
```powershell
.\scripts\start-openatc.ps1
```
This builds OpenATC, starts a private `opencode serve` on port `5211` and OpenATC on `5210`, and opens the ATC chat with `prompts/opencode.jsonc` (sandboxed so the `atc` agent can only call OpenATC tools). Closing the chat stops both.

#### Option C: With OpenBot, Claude Code, Codex, Antigravity CLI (`agy`), or Any HTTP MCP Client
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
- **Antigravity CLI (`agy`):**
  ```powershell
  agy mcp add openatc http://127.0.0.1:5210/mcp
  ```

### Loading Your SimBrief Plan
Generate your flight on SimBrief as usual, then press **Load SimBrief** in the Radio Web UI, or tell ATC once in chat:
- `Load my SimBrief plan` *(if `SimBriefUsername` is set in `config/openatc.json`)*, or
- `Load my SimBrief plan, username <your_username>`

---

## Try It Without MSFS 2024 (Mock Mode)

Test the entire ATC + frequency-gating + voice loop without opening the simulator:

```powershell
.\start-radio.bat --mock            # Radio Web UI; click a frequency there to tune COM1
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
- **Radio Web UI:** Set `ReasoningEffort` (`Api`) or `Effort` (`Claude`, `Codex`) under `Brain` in `config/openatc.json`. The window shows how long each answer took (`answered after ... ms`).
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
- Push-to-talk works with buttons, not with the directions of a hat switch. Speech recognition understands English only, and can mishear fix and procedure names.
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

## Provider Terms & Usage

OpenATC is designed for **personal, local, single-user** flight simulation and uses only official, documented interfaces:

- **No credential scraping or private APIs:** OpenATC never reads, extracts, spoofs, or proxies OAuth tokens, session cookies, or undocumented backend endpoints.
- **Standard MCP (`/mcp`):** Connects directly as a local Streamable HTTP MCP server inside your client's own UI or CLI.
- **Direct API (`Brain:Type = "Api"`):** Calls standard OpenAI-compatible `/chat/completions` endpoints with your own API key or a local model (Ollama, LM Studio).
- **Local CLI adapters (`Agy`, `Claude`, `Codex`, `OpenCode`):** Invokes your locally installed official CLI via its documented headless/server flags (`agy -p`, `claude -p`, `codex exec`, `opencode serve`) connected to OpenATC's local `/radio/mcp` server.

You are responsible for using each AI provider in accordance with their Terms of Service. If a consumer subscription restricts automated CLI wrappers, use **Direct API (`Api`)** with an API key / local model or connect directly via **Standard MCP (`/mcp`)**.

---

## Voice Credits & Licensing

Downloaded neural voices are [Piper](https://github.com/OHF-Voice/piper1-gpl) models run locally via [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (not bundled in this repository):

- **British (`en_GB-vctk`):** [VCTK](https://datashare.ed.ac.uk/handle/10283/3443) — CC BY 4.0
- **American (`en_US-libritts_r`):** [LibriTTS-R](http://www.openslr.org/141/) — CC BY 4.0
- **Polish (`darkman`) & German ([Thorsten](https://github.com/thorstenMueller/Thorsten-Voice)):** CC0

> **Note on redistribution:** `sherpa-onnx` 1.x includes `espeak-ng` (GPL-3.0). That only affects distributing pre-compiled binaries; sharing or cloning the OpenATC source code is unaffected.
