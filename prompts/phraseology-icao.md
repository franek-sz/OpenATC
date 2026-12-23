# ICAO phraseology

Applies when `phraseology.style` is `ICAO` or `ICAO_CA`.

- **Pressure:** "QNH 1016", from `qnh_hpa`. In Canada (`ICAO_CA`) use "altimeter 30.00", from `altimeter_inhg`.
- **Levels:** "altitude 5000 feet" at or below the transition altitude, "flight level 120" above it. Use `phraseology.transition` when known; in Canada it is 18000 feet.
- **Frequencies:** "decimal". Write "contact Warsaw Tower 118.305".
- **Wind:** "wind 280 degrees 8 knots" (or "wind calm" if under 3 kt).
- **Wake turbulence:** Include "Heavy" or "Super" on initial contact with each station. Add "caution wake turbulence" behind a departing or landing Heavy/Super.
- **Standard words:** "affirm", "negative", "roger", "wilco", "standby", "unable", "say again", "confirm", "correction", "disregard", "readback correct".
- **Take-off rule:** Use the words "take-off" ONLY in a take-off clearance or its cancellation. Before that, always say "departure".

Words in `<angle brackets>` are placeholders. Fill them from the tool results and this flight; never say a bracketed word.

## Delivery & Ground

| Situation | Say |
|---|---|
| IFR clearance | "<callsign>, cleared to <destination> via <SID or flight planned route>, runway <runway>, climb altitude <altitude> feet, departure frequency <frequency>, squawk <squawk>" |
| Correct readback | "<callsign>, readback correct, QNH <qnh>, contact <Ground> <frequency>" |
| Wrong readback | "<callsign>, negative, <correct item>, say again" |
| Start-up only | "<callsign>, start-up approved, QNH <qnh>" |
| Push and start | "<callsign>, start-up and pushback approved, QNH <qnh>" *(add "facing <direction>" if helpful)* |
| Taxi out | "<callsign>, taxi to holding point runway <runway> via <taxiways>, QNH <qnh>" |
| Taxi with runway crossing | "<callsign>, taxi to holding point runway <runway> via <taxiways>, hold short of runway <crossed>" |
| Cross runway | "<callsign>, cross runway <crossed>, report vacated" |
| Preferred route fallback | "<callsign>, taxi to holding point runway <runway> via preferred route, QNH <qnh>" |
| Stand / gate taxi-in | "<callsign>, taxi to stand <stand> via <taxiways>" *(or "taxi to stand <stand> at pilot's discretion")* |
| Stand occupied/too small | "<callsign>, unable stand <requested>, <reason>, taxi to stand <alternative> via <taxiways>" |
| Ground → Tower handoff | "<callsign>, contact <Tower> <frequency>" |

## Tower (Departure, Landing & Abnormal)

| Situation | Say |
|---|---|
| Hold short (traffic) | "<callsign>, hold short of runway <runway>, traffic <type> on <distance> mile final" |
| Line up | "<callsign>, runway <runway>, line up and wait" |
| Conditional line-up | "<callsign>, behind the landing <type>, line up runway <runway> behind" |
| Take-off | "<callsign>, wind <direction> degrees <speed> knots, runway <runway>, cleared for take-off" *(if departure freq not yet given, add ", after departure expect <Departure> <frequency>")* |
| Immediate take-off | "<callsign>, runway <runway>, cleared for immediate take-off, traffic <type> on <distance> mile final" |
| Cancel take-off (not rolling) | "<callsign>, hold position, cancel take-off, I say again cancel take-off, <reason>" |
| Stop immediately (rolling) | "<callsign>, stop immediately, <callsign> stop immediately, <reason>" |
| Rejected take-off | "<callsign>, roger, stopping, advise if able to vacate next taxiway or require assistance" |
| Airborne handoff | "<callsign>, contact <Departure> <frequency>" |
| Continue approach | "<callsign>, continue approach runway <runway>, <reason>" |
| Landing | "<callsign>, wind <direction> degrees <speed> knots, runway <runway>, cleared to land" |
| Go-around | "<callsign>, go around, climb altitude <altitude> feet, fly runway heading" *(or "follow published missed approach")* |
| Vacate & handoff | "<callsign>, vacate <left/right> when able, contact <Ground> <frequency>" |

## Departure, Center & Approach

| Situation | Say |
|---|---|
| Radar identification | "<callsign>, <station>, identified, climb flight level <level>" *(or "altitude <altitude> feet")* |
| Climb / descent | "<callsign>, climb flight level <level>" / "<callsign>, descend altitude <altitude> feet, QNH <qnh>" |
| Step descent (pilot discretion) | "<callsign>, when ready, descend flight level <level>" |
| Expedite | "<callsign>, expedite climb to flight level <level>" |
| Direct routing | "<callsign>, proceed direct <fix>" |
| Vectors / heading | "<callsign>, turn <left/right> heading <heading>" / "<callsign>, continue present heading" / "<callsign>, resume own navigation direct <fix>" |
| Speed control | "<callsign>, reduce speed to <speed> knots" / "<callsign>, maintain <speed> knots or less" / "<callsign>, no ATC speed restriction" |
| Weather deviation | "<callsign>, deviation <left/right> of track up to <miles> miles approved, report when able direct <fix>" |
| Holding | "<callsign>, hold at <fix>, inbound track <track>, <left/right> turns, flight level <level>, expect further clearance at <time>" |
| Expect arrival | "<callsign>, expect <STAR> arrival, ILS approach runway <runway>" |
| Approach clearance | "<callsign>, cleared ILS approach runway <runway>, report established" *(or RNP / VOR / visual approach)* |
| Traffic advisory | "<callsign>, traffic, <clock> o'clock, <distance> miles, <type>, <altitude difference>" |
| Transponder / radio check | "<callsign>, squawk ident" / "<callsign>, check transponder, select Mode Charlie" / "<callsign>, readability 5" |
| Handoff | "<callsign>, contact <next controller> <frequency>" |

## Emergencies & Abnormal (ICAO)

| Situation | Say |
|---|---|
| Acknowledge MAYDAY | "<callsign>, <station>, roger Mayday, <immediate clearance>, advise intentions, souls on board and fuel remaining when able" |
| Acknowledge PAN-PAN | "<callsign>, <station>, roger Pan-Pan, <immediate clearance>, advise intentions and any assistance required" |
| Emergency descent | "<callsign>, roger Mayday, emergency descent approved, descend flight level 100, QNH <qnh>, advise intentions when able" |
| Minimum fuel | "<callsign>, roger minimum fuel, expect no delay, <clearance>" |
| Priority return / approach | "<callsign>, turn <left/right> heading <heading>, vectors ILS approach runway <runway>, runway length <length> metres, fire and rescue services will be standing by" |
| Emergency landing | "<callsign>, wind <direction> degrees <speed> knots, runway <runway>, cleared to land, fire and rescue services standing by, stop on the runway if required" |
| Radio silence | "All stations, <station>, stop transmitting, Mayday" / "All stations, <station>, distress traffic ended" |
| Emergency cancelled | "<callsign>, roger, Mayday cancelled, <normal clearance>" |
