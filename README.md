# OpenATC

Text-based air traffic control for Microsoft Flight Simulator 2024. You type to ATC in [OpenCode](https://opencode.ai), and ATC only hears you if the right frequency is dialed in the cockpit.

It covers phases 0 to 5 of [PLAN.md](PLAN.md):

- ATC reads your aircraft, radios and weather from the simulator, and uses the airport's real in-sim frequencies.
- Taxi routes follow the taxiways of the loaded scenery. Stands are checked for size and for parked traffic.
- Runway requests are checked against live traffic, including FSLTL, on the runway, on final, and on crossing runways.
- ATC speaks first when it matters: holding short, handoffs, climbs, top of descent, approach, landing, vacating, and traffic.
- Phraseology switches between ICAO and FAA by airport.

## Requirements

- Windows, .NET 9 SDK, OpenCode 2.x with a model selected
- `SimConnect.dll` (64-bit), which comes with the MSFS 2024 SDK. Enable Developer Mode in the simulator, then use **Help > SDK Installer**.

OpenATC finds the DLL through the SDK's `MSFS2024_SDK` variable or in `C:\MSFS 2024 SDK`. To use another copy, copy `config/openatc.example.json` to `config/openatc.json` and set `SimConnectDllPath`. The SDK is not needed to build or to use mock mode.

## Fly

```powershell
.\scripts\start-openatc.ps1
```

This builds and starts the service and a private OpenCode server, then opens the chat. Closing the chat stops both. You can start the simulator before or after.

Tune a frequency and call: `Warsaw Delivery, LOT 123, A320neo at stand 23, EPWA to EDDF, request IFR clearance`.

- **First call:** whoever you call becomes your controller on the frequency you have tuned.
- **After a handoff:** the old controller only repeats the handoff. The new one answers once you have tuned the new frequency.
- **Any other frequency:** static.
- **Missed handoff:** after two minutes the old controller reminds you once. Change `MissedHandoffReminderSeconds` to adjust it, or set 0 to turn it off.
- **SimBrief:** set `SimBriefUsername` in `config/openatc.json`, then ask ATC to load your flight plan. Climbs and top of descent are timed best with a plan; otherwise tell ATC your cruise level.
- **New flight:** ask ATC to start a new flight and approve the prompt. Restarting the launcher also resets everything.

COM1 or COM2 is used, whichever is selected to transmit.

## Try it without the simulator

```powershell
.\scripts\start-openatc.ps1 -Mock
```

You get an A320 parked at Warsaw with COM1 on 121.600. Change the cockpit from a second terminal:

```powershell
Invoke-RestMethod http://127.0.0.1:5210/mock/aircraft -Method Post -ContentType application/json -Body '{"com1": 121.9}'
```

`POST /mock/traffic` replaces the surrounding traffic with a list of aircraft. Other cockpit fields: `com2`, `com1Transmit`, `com2Transmit`, `squawk`, `onGround`, `altitudeFt`, `altitudeAglFt`, `airspeedKt`, `groundSpeedKt`, `verticalSpeedFpm`, `headingDeg`, `latitude`, `longitude`, `stationIdent`, `stationType`.

## Customize

ATC's behavior lives in `prompts/`: `atc-core.md` for the rules, `phraseology-icao.md` and `phraseology-faa.md` for wording. The model is set in `prompts/opencode.jsonc`. The ATC agent can use only the OpenATC tools, not your files or shell.

The launcher uses ports 5210 and 5211. To change 5210, edit `scripts/start-openatc.ps1` and `prompts/opencode.jsonc`.

## Limits

- Enroute center frequencies in `data/enroute-centers.json` are approximate, and the nearest center is assumed to be in charge. Edit the file to correct your region.
- SIDs and STARs are named from your flight plan; ATC does not check that you fly them.
- ATC does not give radar vectors around other traffic, only advisories.
- Taxiways are only as good as the scenery. When its data is broken, ATC clears you "via preferred route".

## Develop

```powershell
dotnet test
```

`http://127.0.0.1:5210/status` shows the simulator connection. The launcher prints where the service log is.
