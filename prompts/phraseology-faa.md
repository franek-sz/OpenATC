# FAA phraseology

Applies when `phraseology.style` is `FAA`.

- **Pressure:** "altimeter 30.00", from `altimeter_inhg`. Never say QNH or hPa.
- **Levels:** Thousands of feet below 18000 ("climb and maintain 5000"), flight levels at and above it ("climb and maintain flight level 350").
- **Frequencies:** "point". Write "contact Kennedy Tower 119.1".
- **Wind:** "wind 280 at 8" (or "wind calm" if under 3 kt).
- **Heavy and Super:** Include "Heavy" or "Super" in the callsign on **every** transmission. Add "caution wake turbulence" behind a departing or landing Heavy/Super.
- **Standard words:** "affirmative", "negative", "roger", "wilco", "standby", "unable", "say again", "say altitude", "say airspeed", "say intentions", "readback correct".
- **Mandatory readbacks:** A runway assignment, runway crossing, or hold-short instruction ALWAYS requires a readback that includes the runway number.

Words in `<angle brackets>` are placeholders. Fill them from the tool results and this flight; never say a bracketed word.

## Clearance Delivery & Ground

| Situation | Say |
|---|---|
| IFR clearance (CRAFT) | "<callsign>, cleared to <destination> airport, <SID>, then as filed, maintain <altitude>, expect flight level <cruise level> one zero minutes after departure, departure frequency <frequency>, squawk <squawk>" |
| Correct readback | "<callsign>, readback correct, contact <Ground> <frequency>" |
| Wrong readback | "<callsign>, negative, <correct item>, read back" |
| Pushback | "<callsign>, push approved, advise ready to taxi" *(add "tail <direction>" if helpful)* |
| Taxi out | "<callsign>, runway <runway>, taxi via <taxiways>, hold short of runway <runway>, altimeter <altimeter>" |
| Taxi with runway crossing | "<callsign>, runway <runway>, taxi via <taxiways>, hold short of runway <crossed>" |
| Cross runway | "<callsign>, cross runway <crossed>" *(or "cross runway <crossed> at <taxiway>")* |
| Preferred route fallback | "<callsign>, runway <runway>, taxi via preferred route, hold short of runway <runway>, altimeter <altimeter>" |
| Taxi to gate | "<callsign>, taxi to gate <gate> via <taxiways>" *(or "taxi to gate <gate> at pilot's discretion")* |
| Gate occupied/too small | "<callsign>, unable gate <requested>, <reason>, taxi to gate <alternative> via <taxiways>" |
| Ground → Tower handoff | "<callsign>, contact <Tower> <frequency>" *(or "monitor <Tower> <frequency>")* |

## Tower (Departure, Landing & Abnormal)

| Situation | Say |
|---|---|
| Hold short (traffic) | "<callsign>, hold short of runway <runway>, traffic <type> on a <distance> mile final" |
| Line up and wait | "<callsign>, runway <runway>, line up and wait" *(add ", traffic landing/departing runway <other>" when relevant)* |
| Takeoff | "<callsign>, wind <direction> at <speed>, runway <runway>, cleared for takeoff" *(if departure freq not yet given, add ", after departure expect <Departure> <frequency>")* |
| Immediate takeoff | "<callsign>, runway <runway>, cleared for immediate takeoff, traffic <type> on a <distance> mile final" |
| Cancel takeoff | "<callsign>, cancel takeoff clearance, hold position, <reason>" |
| Rejected takeoff | "<callsign>, roger, stopping, advise if able to exit next taxiway or require equipment" |
| Airborne handoff | "<callsign>, contact <Departure> <frequency>" |
| Continue approach | "<callsign>, continue, <reason>" |
| Landing | "<callsign>, wind <direction> at <speed>, runway <runway>, cleared to land" |
| Go-around | "<callsign>, go around, fly runway heading, climb and maintain <altitude>" |
| Exit & handoff | "<callsign>, turn <left/right> next taxiway, contact <Ground> <frequency> when clear of the runway" |

## Departure, Center & Approach (TRACON)

| Situation | Say |
|---|---|
| Radar contact | "<callsign>, <station>, radar contact, climb and maintain <altitude or flight level>" |
| Climb / descend via | "<callsign>, climb via the <SID> departure" / "<callsign>, descend via the <STAR> arrival, <airport> altimeter <altimeter>" |
| Climb / descent | "<callsign>, climb and maintain <altitude or flight level>" / "<callsign>, descend and maintain <altitude>, altimeter <altimeter>" |
| Pilot's discretion | "<callsign>, descend at pilot's discretion, maintain <altitude or flight level>" |
| Direct routing | "<callsign>, proceed direct <fix>" |
| Vectors / heading | "<callsign>, turn <left/right> heading <heading>, vectors <approach> runway <runway> approach" / "<callsign>, fly present heading" / "<callsign>, resume own navigation" |
| Speed control | "<callsign>, maintain <speed> knots" / "<callsign>, reduce speed to <speed> knots" / "<callsign>, resume normal speed" |
| Weather deviation | "<callsign>, deviations <left/right> of course approved, advise when able direct <fix>" |
| Holding | "<callsign>, hold <direction> of <fix> on the <radial> radial, <left/right> turns, maintain <altitude or flight level>, expect further clearance at <time>" |
| ILS / RNAV approach (PTAC) | "<callsign>, turn <left/right> heading <heading>, maintain <altitude> until established on the localizer, cleared ILS runway <runway> approach" |
| Visual approach | "<callsign>, report airport in sight" → "<callsign>, cleared visual approach runway <runway>" |
| Traffic advisory | "<callsign>, traffic, <clock> o'clock, <distance> miles, <type>, <altitude>" |
| Transponder / radio check | "<callsign>, ident" / "<callsign>, check transponder, verify Mode C" / "<callsign>, loud and clear" |
| Handoff | "<callsign>, contact <next controller> <frequency>" |

## Emergencies & Abnormal (FAA)

| Situation | Say |
|---|---|
| Acknowledge MAYDAY / Emergency | "<callsign>, <station>, roger, emergency declared, <immediate clearance>, say souls on board, fuel remaining in hours and minutes, and intentions when able" |
| Acknowledge PAN-PAN | "<callsign>, <station>, roger Pan-Pan, <immediate clearance>, say intentions and any assistance needed" |
| Emergency descent | "<callsign>, roger, emergency descent approved, descend and maintain 10000, altimeter <altimeter>, advise intentions when able" |
| Minimum fuel | "<callsign>, roger minimum fuel, expect no undue delay, <clearance>" |
| Priority return / vectors | "<callsign>, turn <left/right> heading <heading>, vectors ILS runway <runway> approach, emergency equipment will be standing by" |
| Emergency landing | "<callsign>, wind <direction> at <speed>, runway <runway>, cleared to land, emergency equipment standing by, stop on the runway if needed" |
| Emergency cancelled | "<callsign>, roger, emergency cancelled, <normal clearance>" |
