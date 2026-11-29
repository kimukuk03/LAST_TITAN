# LAST TITAN — Audio credits & licences (Revision18)

Downloaded 2026-11-29. Every licence below was read on the source page itself (OpenGameArt "License(s)" field,
or the pack's own licence file), not taken from search results.

All music and all sound sources used are **CC0 1.0 (public domain dedication)** — commercial use, modification and
redistribution inside the game are allowed and no attribution is legally required. Credits are given anyway.
CC0 legal code: https://creativecommons.org/publicdomain/zero/1.0/legalcode

## Music — `Assets/_Project/Audio/BGM/Metal/`

| Game slot | File | Title / author | Source page | Licence |
|---|---|---|---|---|
| Prologue | `BGM_Metal_Prologue_DarkRisingGuitar.wav` | *Dark Rising Guitar* — Pro Sensory (Alex McCulloch) | https://opengameart.org/content/dark-rising-guitar | CC0 |
| Battle (until R19; now comparison only) | `BGM_Metal_Battle_HeavyBossBattle2.ogg` | *Heavy Boss Battle 2* (110 bpm, loopable) — MintoDog | https://opengameart.org/content/heavy-boss-battle-2 | CC0 |
| Enraged (phase 2) | `BGM_Metal_Enraged_HeavyBossBattle1.ogg` | *Heavy Boss Battle 1* (200 bpm, loopable) — MintoDog | https://opengameart.org/node/183631 | CC0 |
| Victory | `BGM_Metal_Victory_EndingSceneV3.wav` | *Ending Scene* (V3) — nene | https://opengameart.org/content/ending-scene | CC0 |
| Defeat | `BGM_Metal_Defeat_BraveryVampire.ogg` | *Bravery Vampire* (180 bpm, loopable) — MintoDog | https://opengameart.org/node/157850 | CC0 |

### Revision19 — battle BGM candidates (downloaded 2026-11-29, all CC0)

`Heavy Boss Battle 2` above is no longer the default; it stays in the project for comparison (VFXLab SOUND TEST →
BATTLE BGM CANDIDATES → "old Heavy Boss 2"). The default is a **provisional pick made without listening**
(chosen from tags, loop design, tempo and loudness); the final choice is the user's, by ear.

| # | File | Title / author | Source page | Licence | Notes |
|---|---|---|---|---|---|
| 1 (default) | `BGM_Metal_BattleCand1_JRPGEpicRockBattleTheme1.wav` | *JRPG Epic Rock Battle Theme #1* — HydroGene | https://opengameart.org/content/jrpg-epic-rock-battle-theme-1 | CC0 | the author's seamless "loop" file (113.7 s, ~152 bpm); the 1.6 s intro is not used |
| 2 | `BGM_Metal_BattleCand2_BossBattle2SymphonicMetal_Loop.wav` | *Boss Battle #2 [Symphonic Metal]* — nene | https://opengameart.org/content/boss-battle-2-symphonic-metal | CC0 | the pack's loop part (26.5 s; per the page the ZIP's names are swapped, so this is `..._opening.wav`); the 40 s intro is not used |
| 3 | `BGM_Metal_BattleCand3_DevotedGuard.wav` | *Devoted Guard* — vitalezzz | https://opengameart.org/content/devoted-guard | CC0 | full song (181.7 s), not written as a loop: it fades out and restarts |

Conversion only: decoded from the authors' MP3 / WAV to 16-bit 44.1 kHz WAV (gapless loop in Unity, no MP3 padding);
candidate 3 had its leading / trailing digital silence trimmed. No other edits. Loudness is matched in
`BgmDirector.battleCandidateGains` (0.74 / 1.55 / 0.62; old track 1.10).

Looked at and not used: *The Battle of Atheria* — Hitctrl (CC-BY 3.0, attribution required; kept the set CC0),
*Fight Theme (Metal)* — Fato_Shadow_Music (CC-BY / CC-BY-SA / GPL, author asks for contact),
*Boss Battle #8 Metal* — nene (CC0, ~200 bpm: likely too frantic), *Metal (Chromatic, Electronic)* — Pro Sensory (CC0, 33 s, ends in silence).

Files are the authors' own downloads, unedited (Victory starts playing at 56 s — `BgmDirector.victoryStart`).
Whether each guitar is a microphone recording or an amp-simulated / virtual instrument is **not stated** on the pages
for MintoDog's and nene's tracks; Pro Sensory's pages describe his own guitar work.

The Revision13 Python-synthesized tracks stay in `Assets/_Project/Audio/BGM/BGM_*.wav` as a backup
(BgmDirector "synth" fields; A/B switch in VFXLab).

## Sound effects — `Assets/_Project/Audio/SFX/Recorded/`

The 64 `SFX_*.wav` files were **edited from the recordings below** (trim, layer, tape-style pitch shift, filters,
fades, a short convolution room tail, normalise) by `Tools/AudioDesign/design_sfx.py`; the exact source files of every
output are listed in `Tools/AudioDesign/sfx_sources.json`. No oscillator synthesis is used for them.

| Pack | Author(s) | Source page | Licence | Used for |
|---|---|---|---|---|
| The Free Firearm Sound Library (AK-47, PPSh, Mossberg, Nova recordings) | Ben Jaszczak, Brian Nelson, Kevin Heras, Matthew Nanney (uploaded by bart) | https://opengameart.org/content/the-free-firearm-sound-library | CC0 | minigun loop / spin-up / spin-down, shots, cannon blast core & tail |
| 75 CC0 breaking / falling / hit sfx | rubberduck | https://opengameart.org/content/75-cc0-breaking-falling-hit-sfx | CC0 | bullet hits on walls, crash / crumble / rubble, casings, metal clangs, thumps |
| 100 CC0 metal and wood SFX | rubberduck | https://opengameart.org/content/100-cc0-metal-and-wood-sfx | CC0 | mechanical clunk / rattle, metal slam, structure creak, parry ring |
| 80 CC0 creature SFX / #2 | rubberduck | https://opengameart.org/content/80-cc0-creature-sfx , https://opengameart.org/content/80-cc0-creture-sfx-2 | CC0 | roar layers, hurt groans, stomp |
| Monster or beast sounds | pauliuw | https://opengameart.org/content/monster-or-beast-sounds | CC0 | roar body (Beast Growl 2–5, Demon Growl) |
| 150 Combat Sound Effects (compilation; its LICENSES.txt lists every file as CC0) | untamedpixels — incl. Kenney *Impact Sounds* / *Sci-fi Sounds*, lentikula *Sci-Fi Weapon Shots* | https://opengameart.org/node/195932 | CC0 | heavy / medium punch impacts, low-frequency explosions, explosion crunch, beam loop |
| Swishes Sound Pack | artisticdude | https://opengameart.org/content/swishes-sound-pack | CC0 | claw / tail swings |
| Rocket Engine | theMinesAreShakin | https://opengameart.org/content/rocket-engine | CC0 | boost engine loop / stop, thruster ignition body |
| Boost or Launch or Thruster Sound Effect | EZduzziteh | https://opengameart.org/content/boost-or-launch-or-thruster-sound-effect | CC0 | thruster ignition, missile launch |
| Explosions | EZduzziteh | https://opengameart.org/content/explosions-4 | CC0 | ignition pop |

Still the Revision13 **synthesized** sounds (no fitting CC0 recording found / kept on purpose):
`Charge` (cannon tell, Q ignition, beam charge), `Alarm`, `UI`.
Revision19: the `Alarm` beep no longer plays on kaiju attack telegraphs (`CombatGameManager.telegraphBeep = false`);
it is still used for the battle start, phase-2 enrage, city-damage warning and the defeat cinematic.
