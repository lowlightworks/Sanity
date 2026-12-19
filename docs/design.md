# Sanity: how it works

> **Note:** like the code, this document was written with AI help and hasn't been reviewed by an experienced
> programmer. It's checked against the code, but small errors are possible; the code is the final word.

The full reference for Sanity: what the mod does and why, as it is now, in detail (the README is the short version
for players). The code has the same descriptions at the top of each file; the comment at the top of
`src/Sanity/Plugin.cs` is a map of where everything lives. What changed in each version, in the same detail:
[CHANGELOG-detailed.md](CHANGELOG-detailed.md).

**Contents:** [What it is](#what-it-is) · [Goals](#goals) · [Rules the mod follows](#rules-the-mod-follows) ·
[How symptoms should feel](#how-symptoms-should-feel) · [The sanity meter](#the-sanity-meter-sanitymetercs) ·
[The director](#the-director-sanitydirectorcs-directorlayerscs) · [Symptoms](#symptoms-symptoms) ·
[Settings](#settings) · [Compatibility](#compatibility) · [Testing tools](#testing-tools-all-off-by-default) ·
[Anonymous stats and the development log](#anonymous-stats-and-the-development-log) ·
[Building from source](#building-from-source) · [Known issues and limitations](#known-issues-and-limitations) ·
[Ideas and plans](#ideas-and-plans)

## What it is

Each player has a hidden sanity value. It drops when you're alone, deep in the facility, out at night or scared, and
comes back in the ship, with teammates and with loot. Low sanity brings symptoms: small effects, built from the game's
own sounds and visuals, that make you doubt what you saw or heard. Only you experience them, so your crewmates can't
confirm or deny anything.

## Goals

- Make people distrust what they see and hear, and stay unsure what was real.
- Never go stale: rare, irregular, believable. Not frequent jumpscares.
- Work for any group size, and for solo play.

## Rules the mod follows

- **Client-side compatible, with automatic multiplayer features.** Each player tracks their own meter and symptoms
  locally, and Sanity still runs standalone if the host or teammates don't have it installed. When the host and peers
  also have matching Sanity versions, networked features (`SanityNet.cs`) turn on automatically using NGO custom named
  messages (zero extra dependencies, zero custom prefabs): currently **dead-player spectating** (`SpectatorSync.cs`
  and its partial files),
  sending zero spectator traffic while everyone is alive. The two vanilla-path interactions remain: a key used on the
  fake locked door is really used up, and a phantom hit holds back the game's animation updates to living teammates for
  1.2 s (while still triggering a 3rd-person flinch only on dead spectators). Anonymous stats, if enabled, POST once per
  day to a web endpoint, never containing personal data.
- **No custom assets.** Every sound and effect is the game's own.
- **Never break the game.** If something expected is missing, that effect is skipped quietly. Every hook into the
  game's code catches its own errors and reports the first one once (`Safety.cs`).
- **Vanilla behaviour is left alone.** The mod reads the game's values; the one it writes is your local fear value,
  through the game's own `JumpToFearLevel`.
- **Nothing that hurts or kills.** Real health is never touched.
- **Config with sensible defaults.** Groups tune it with multipliers, not modes. A master switch (`EnableMod`): off
  means sanity is held at 100 and nothing happens. One on/off switch per symptom: off means it's never picked
  naturally (the debug menu can still fire it).

## How symptoms should feel

- Plausible: only fake what could really be there, and where it could be.
- Half-truths beat inventions.
- Lower sanity means more convincing effects, not just more of them. Each symptom states its strength per tier
  (Uneasy = missable, Disturbed = noticeable, Breaking = unmistakable), or is constant on purpose.
- Every symptom has a vanilla twin: indistinguishable from something the game really does, ideally the same code.
- Fakes cluster where real danger is (alone, deep inside), so "it's probably fake" is never safe.
- Random timing with soft limits: lower odds right after a symptom, never hard bans, so piles stay possible.
- Related symptoms together read as intentional; a lone oddity reads as a bug.
- No tells: the meter stays hidden.

## The sanity meter (`SanityMeter.cs`)

Sanity runs from 0 to 100. It sits at 100 whenever you're not on a moon. Each frame, rate = gains - drains.

**Tiers:** Calm (75+), Uneasy (52-75), Disturbed (25-52), Breaking (below 25). You drop a tier the moment you cross a
line, but only climb back once 3 above it, so the tier doesn't flicker at the edge. The lines are set in one place
(`SanityMeter.TierBoundaries`).

**Drains**
- Inside the facility: 0.36/s, growing to x1.5 over 4 minutes inside ("the spiral"), capped at 0.495/s. After you
  leave, the build-up fades over 15 s, so a quick step outside doesn't reset it. Once the apparatus is pulled (from
  the game's radiation warning), the inside drain and its cap are x1.75 for the rest of the day.
- Outside (not in the facility or the ship): 0.1/s at any time of day.
- Night (outside, or in the ship with the doors open): from 0 at the start of Sundown to 0.4/s at Midnight. Adds to
  the outside drain.
- Company (a living teammate within 10 m, kept until 14 m, not more than 4 m above or below you) halves the inside,
  outside and night drains.
- Fear (the game's own fear level, 0 to 1): extra drain from 0 at fear 0.1 to 0.5/s at fear 1.0. Company doesn't
  soften it.
- Lobby size: with fewer players you're alone more often, so the inside, outside and night drains are scaled by the
  number of players at the start of the day: 1 player x0.90, 2 x1.00, 3 x1.10, 4 x1.19, 5 or more x1.20. The rule
  behind these numbers is in `SanityMeter.cs` (built so every lobby size drains about the same on average).
- Weather (`Weather.cs`): each weather has an outside multiplier, an inside multiplier and a "night head start" (how
  far into the night it already counts as from landing). For example Eclipsed: outside x1.4, inside x1.2, head start
  0.3. Wesley's Weathers (Minefield, Hurricane, Earthquakes, Hallowed, Forsaken) have their own numbers; other unknown
  weathers count as clear. Names come from WeatherRegistry when it's installed. The config line `Weather/Overrides`
  can change any of them.

**Gains**
- The ship: 0.35/s with the doors open, 0.5/s closed in the daytime, sliding to 0.1 / 0.3 by Midnight; x1.1 with
  company. It builds up over the first 30 s aboard (a quick drop-off barely counts), is up to twice as strong near 0,
  and never lifts you above 85.
- Reliefs (`SanityReliefs.cs`), ways back up outside the ship, so the meter swings instead of only sliding down:
  - Regroup: meeting a teammate after being alone long enough (60 s with 3 players; longer with fewer, shorter with
    more): +16, up to +32. Below Calm only.
  - Breather: stepping out of the facility in daylight after at least 2 minutes inside: +10.
  - Find: picking up new scrap: +2, at most once every 30 s.
  - Bounce: 75 s in Breaking (outside the ship) and the crisis passes: back to at least 58, the drains run at half for
    45 s, and the director holds off for 45 s.
- Loot (`LootRecovery.cs`): bringing fresh loot to the ship restores sanity, sized by how much of the day's loot it
  is for one player (up to 15 per item). The finder gets 65%, everyone else who carried it shares 35%. Paid when the
  item is let go inside the ship. After 30 sanity from loot in a day, loot pays half. Not limited by the ship's 85 cap.
  The day's loot comes from the game's own scrap-value message, so every player gets the same numbers.

**Instant drops**
- Damage: 0.2 per health point lost, at most 10 per hit. Falls count half.
- A teammate dies: -10 within 5 m of you, -5 if you're in the ship, -2 anywhere else.
- Fear jumps to 0.4 or higher: -5, at most once every 8 s.
- The apparatus pulled (anyone's), at the game's radiation warning: -10 inside (the lights die around you), -4
  elsewhere (only the alarm).

**Other**
- Dead: sanity freezes. Brought back mid-round (for example by Lategame Upgrades' interns): a fresh start at 85.
- Config dials: `DrainMultiplier` (also scales instant drops) and `RecoveryMultiplier`.
- Day length (`DayLength.cs`): how long today really lasts compared with a normal day, measured from how fast the
  clock moves. A normal (vanilla) day is 700 real seconds from landing at 7:40 AM to midnight, so 1.4 game minutes
  pass per real second; x2 means twice as long. Used for telemetry and lost time's timing; drains don't depend on it.
- The tuning aims at about 35% of the time Calm, 28% Uneasy, 22% Disturbed and 15% Breaking, and Breaking spells of
  one to two minutes. The numbers were fitted to playtest data with `tools/replay.py`.

## The director (`SanityDirector.cs`, `DirectorLayers.cs`)

The director decides **when** a symptom happens and **which** one.

**When:** every frame there's a small chance for ambient symptoms. Per second it's 0.024 x depth x dip x tension x wave x mood x ScareFrequency x ship:
- depth: how far below Calm you are (0.22 just below the line, 1 at 0).
- dip: low right after a symptom, back to about 95% after 24 s (a soft cooldown).
- tension: grows the longer it's been quiet (doubles after 2 quiet minutes at default frequency, scaled by `ScareFrequency` and slowed in the ship), so there are no long droughts.
- waves: the chance runs at x1.6 for about 2 minutes, then x0.4 for about 1.5 minutes, switching at random, which
  makes the spacing less regular.
- mood: each player's day gets a mood: steady, whispers (sounds more likely), tricks (sights), nerves (body), quiet
  (fewer) or restless (more).
- ship: x0.25 while inside the ship, so it stays quiet (not silent) for the few symptoms still allowed there (walkie, fear, dread).

No symptoms at Calm, while dead, or off a moon. Each day starts fresh.

**Which:** a lottery by weight among the ambient symptoms that make sense right now (their tier allows it and their own
conditions pass). The winner is accepted with a chance that's low if it played recently and recovers over its
"recovery time", so recency is a soft limit. If it's turned down or can't play after all, the next is drawn in the
same roll. If nothing plays, tension keeps building.

**Opportunity symptoms** (`OpportunitySymptom.cs`: locked door, vanishing item, lost time) need a discrete player
moment (looking at a closed door, approaching an item, exiting the facility late). They stay out of the random
lottery, watch silently for their real moment, and ask the director whether now is a good time using the same shared
pacing clock, tier, waves, mood, recovery, and `ScareFrequency`. When one fires, it resets dip and tension just like
an ambient symptom; when you walk past or nothing matches, zero turns are wasted.

**Held while you sprint:** phantom sounds and steps would be drowned out by your own footsteps, so one drawn while you
sprint is held instead of skipped (`SprintHold.cs`). The roll is spent and the director carries on. It plays as soon as
you stop sprinting (if it still makes sense), or is dropped after 15 s. One at a time.

**Peaks and relaxing:** after a big moment (dread, a rush reaching you, the death static, Breaking hits, the
Presence's finale) the crisis passes sooner and the director rests for 50 s.

**Detected monsters & jumpiness:** spotting a monster (within 35 m in view), hearing one nearby, or suffering a
real fear jump raises that monster's weight (`x2.5`, fading over ~3 minutes) for phantom sounds, hits and masks.
Real danger (detection, fear, damage, nearby teammate death) also gives phantom sounds a soft jumpiness lift for a
couple minutes.

## Symptoms (`Symptoms/`)

| Symptom | From tier | Weight / chance | Recovery |
|---|---|---|---|
| Flicker | Uneasy | 0.9 | 100 s |
| Phantom sound | Uneasy | 0.6 | 125 s |
| Phantom steps | Uneasy | 0.9 | 120 s |
| Phantom walkie | Uneasy | 0.8 | 150 s |
| The Presence | Uneasy | 0.55 | 240 s |
| Lost time (opportunity) | Uneasy | 80% on exit (once/day) | 600 s |
| Locked door (opportunity) | Uneasy | 16% per approach (paced) | 420 s |
| Vanishing item (opportunity) | Uneasy | 5.5% per reach (paced) | 420 s |
| Phantom fear | Disturbed | 0.35 | 240 s |
| Phantom hit | Disturbed | 0.8 | 180 s |
| Phantom hazard | Disturbed | 0.9 | 150 s |
| Fake ship warning | Disturbed | 0.45 (once/day) | 600 s |
| Phantom dread | Breaking | 0.35 | 420 s |

Phantoms placed in the world (sounds, steps) come from behind or beside you, on walkable floor at about your height.
Phantom sounds and steps share one slot: only one plays at a time. Every phantom falls off as if it were 1.8x closer
than it is (times the `PhantomLoudness` config), because at real loudness they were too easy to miss; direction and
wall muffling stay true.

- **Flicker:** the game's own light flicker (the Ghost Girl's function), on your screen only. Triggers only when
  you are inside a powered facility looking at a powered light within 12 m, or standing right under one within 6 m.
  Disturbed adds flashlights stuttering; Breaking makes them cut out briefly.
- **Phantom fear:** the game's own fear effect (music, screen filter, heartbeat) with nothing there: a fixed spike to
  0.6, the value the game uses for spotting a Bracken. Only in a quiet moment (no real fear for 150 s, and at least
  150 s after any prior fake spike).
- **Phantom dread:** the bigger, rarer version at Breaking: a spike to 0.9, the game's value for a Coilhead or a dead
  body.
- **Phantom sound:** a real monster's sound with nothing there, only from monsters that fit this moon and where you
  are. Holds back on tiny monster pools (1-2 monsters), avoids repeating the same monster right away (~3.5 min
  recovery), favors monsters you recently detected, and keeps at least 8 m clear of a real monster of the same kind.
  Never plays while inside the ship. Distance by tier: Uneasy 8-13 m, Disturbed 6-11 m, Breaking 3.5-7 m (rhythmic
  sounds approach you at Breaking). A night monster that isn't out yet (and hasn't been detected) is heard only about a
  third of the time before late afternoon. Drawn while you sprint, it waits for you to slow down (see the director).
- **Phantom steps:** the game's own footsteps with nobody there (lower weight in solo play). Uneasy: someone walking
  past 6.5-11 m away. Disturbed: steps following you 6-9 m behind, a beat after each of yours. Breaking: a sprint from
  10-12 m that closes in to 1.5-2.5 m behind you. Looking toward them ends it. Never with a teammate within 15 m. Drawn
  while you sprint, they wait for you to slow down (see the director).
- **Phantom walkie:** your walkie clicks on as if a teammate pressed theirs. Uneasy: silence. Disturbed: something
  faint (their footsteps, or a soft monster sound near them). Breaking: a monster sound up close, cut off, or now and
  then the static of a teammate dying. Needs another player with a walkie who isn't in plain view.
- **Phantom hazard:** harmless fake landmine clicks and turret lock-on alerts inside the facility (`Disturbed+`),
  using the game's own hazard audio clips and respecting `PhantomLoudness`. Eligible whenever the current moon and
  interior's hazard spawn pool allows landmines or turrets at all (never checking whether real instances actually
  spawned today, so fakes cannot be used to infer real spawns), while staying clear of real active mines (8 m) and
  turrets (15 m from you, 10 m from the placed alert), preferring mines (55-70%) when both are eligible.
  - **Landmine:** the step-on click right under your feet while walking into newly explored facility ground
    (when not looking down at the floor), followed by the angry windup beep when you step off the spot (even after
    a brief pause). Cancelled if you freeze on the spot for 1.5 s or look down at the empty floor before stepping
    off (never an explosion or damage).
  - **Turret:** the lock-on alert chime placed out of line of sight behind or beside you (3.5-7 m at Disturbed,
    3-5.5 m at Breaking) only in unexplored, not-recently-seen spots, audio-only with no fake detector light.
- **Phantom hit:** an attack sound behind you (1.5-2.5 m), then 0.15 s later that monster's own hit, with the damage it
  really does in the game (hoarding bug 30, thumper 40, baboon hawk 20, snare flea and giant sapsucker 10, puma 7;
  a person, from the Presence, 20). Never plays while inside the ship or while another phantom
  sound is playing. One hit, never out of silence: on its own it needs its attack sound, and the Presence's comes right
  after its closing sprint behind you. Monsters that only kill don't fake hits.
  The game's own hit effects: HUD, damage sound, visor cracks, camera shake (big from 20 up), flinch, and a fear spike
  sized to the hit (0.75 from 30+ damage, 0.6 around 20, 0.5 for 10 or less). The lost health shows on your HUD (and
  HUD mods), holds for 10 s, then creeps back at about 40 HP a second. Real health is never touched, and it never shows
  below 26.
- **Locked door:** the door you reach is locked, though it isn't really. The game and mods treat it exactly like a
  locked door (text, icon, Locksmith's lockpicking). Use a key on it and the key is gone. Look away and it's an
  ordinary door again. Never when a monster is near or fear is high.
- **Vanishing item:** standalone scrap you're reaching for isn't there when you reach it: not drawn, no sound, nothing
  to grab or scan. Only triggers on visible scrap in the same area with no other ground items nearby (3 m) or in your
  view cone (20 degrees), never on tools or piles. Step back or look away and it's back.
- **Lost time:** you step out of the facility after a long trip inside and it's night: the clock says between 9 and
  10:05 PM, the sky and light match, and the game's own music cue for a new part of the day plays. The fake clock keeps
  running at the game's own pace (it's always the real time plus a fixed jump). After 12 s the clock and sky slide
  back to the real time.
  - When: at least 6 real minutes after landing on a normal-length day (scaling with day length up to a 7.5-minute
    ceiling on slow-clock modded days), and after one unbroken visit inside of at least 3 real minutes (scaling down to a 2-minute
    floor on shorter modded days; the visit can start earlier), and never on frozen-clock moons. At most once a day, 80% chance on an eligible exit
    (scaled up to 1.5x by `ScareFrequency`). Note that `Lost time` uses the shared pacing roll rather than a separate lottery.
  - It's applied as you go through the exit, so it's already night the moment you're outside; it never switches in
    front of you.
  - Never once the ship is leaving (an early-leave vote or the game's midnight warning): it won't trigger, and one
    that's showing ends at once, so the clock never contradicts the game's "return by" message.
  - The latest fake time is 10:05 PM, before the game's own "ship leaving soon" warning would appear.
- **Fake ship warning:** a separate `Disturbed+` symptom (max once per day, never if a real ship warning or early vote
  has already happened, and never overlapping Lost time) with two harmless variants using the game's own warning
  dialogue and HUD warning icon:
  - **Fake midnight warning** (solo or multiplayer): after 5+ continuous minutes inside while real time is still early
    enough for a clear fakeout (at or before roughly 8:00 PM), shows the vanilla midnight ship-leaving warning while
    inside; clears cleanly when you step outside (where real time is normal) or after 90 s.
  - **Fake early vote** (multiplayer with at least 1 living teammate, outside the ship): after 60+ seconds with zero
    contact with other players (no sight, proximity, walkie, or voice), shows the vanilla "vote cast for ship to leave
    early" warning; clears cleanly on teammate contact, stepping onto the ship, or after 90 s. Does not fake the
    terminal or ship monitor and never mutates real voting or departure state.
- **The Presence:** an unseen person shadowing you inside the facility for 15-28 s (210 s cooldown, starts only when
  no teammate is within 12 m) with shifting personality waves
  (Cautious, Stalker, Surging at Disturbed+): floor-accurate footsteps, dragging steps, gear/jump/flashlight foley,
  3D walkie clicks (when a walkie is carried in multiplayer), and audio at nearby unseen doors, entrances, unoccupied
  vents, steam valves, and localized powered-bulb flickers. Opens immediately (0.1-0.3 s), flanks around intersections,
  takes one step too late when you stop suddenly, matches your actual walking and sprinting pace, and retreats 4-6 brisk
  steps around cover when you turn toward it (up to twice per episode, never freezing invisibly in open view). At Breaking, finishes in a 3-beat climax (local
  flicker + closing sprint, then phantom hit or shove whiff, then phantom dread). Ends early if a teammate comes
  within 8 m, you die, enter the ship, or leave the facility.

## Settings

In `BepInEx/config/Lowlight.Sanity.cfg`, or in game with LethalConfig.

| Section / setting | Default | What it does |
|---|---|---|
| General / EnableMod | on | Master switch. Off: sanity stays at 100, no symptoms. |
| Symptoms / (one per symptom) | on | Off: that symptom never happens on its own (the debug menu can still fire it). |
| Tuning / DrainMultiplier | 1 | How fast sanity drops (also scales the instant drops). |
| Tuning / RecoveryMultiplier | 1 | How fast it comes back. |
| Tuning / ScareFrequency | 1 | How often symptoms happen once sanity drops (0.5 = half as often, 2 = twice as often, 0 = none). |
| Tuning / PhantomLoudness | 1 | How loud phantom steps and sounds are (2 = louder, 0.5 = quieter). |
| Weather / Overrides | empty | Replace any weather's numbers: `Name=outside/inside/nightHeadStart;...` (see the meter). |
| Stats / ShareAnonymousStats | on | The anonymous stats (see below). |
| Development / DetailedTestLog | off | The detailed local log, for playtesting (see below). |
| Debug / ShowSanityReadout, EnableDebugKeys, ShowPresence | off | The testing tools (see below). |
| Internal / ConfigVersion | 1 | Internal marker so major updates can reset tuning defaults once without changing `ShareAnonymousStats`. |

## Compatibility

- Health displays: LethalHUD and GeneralImprovements draw the phantom hit's lost health too (`Compat/`).
- Lategame Upgrades: Locksmith can pick the fake locked door; speed upgrades and longer days are measured, not assumed
  (`DayLength.cs`).
- Weathers: names come from WeatherRegistry when it's installed (Wesley's Weathers, by Magic_Wesley, and most other
  weather mods use it), reading the true active weather on the moon (ignoring disguised/uncertain terminal forecasts
  like `?` or `[UNKNOWN]` and adapting within 5 s to mid-day weather switches). Wesley's Weathers has its own numbers,
  and combined `+` weathers (such as `Stormy + Flooded`) stack with diminishing returns (strongest weather plus half of
  each extra weather's drain, capped at 1.6x outside and 1.4x inside, using the highest night head start); other
  unrecognized modded weathers count as clear unless set in `Weather/Overrides`.
- Modded moons and interiors work. Phantom sounds and the hit's attack sound only imitate vanilla monsters for now
  (see the known issues).

## Dead-player spectating & networking (`SanityNet.cs`, `SpectatorSync.cs`, `.Senders.cs`, `.Effects.cs`, `.Items.cs`)

On lobby join, clients send a tiny version handshake over NGO's `CustomMessagingManager`; if the host lacks Sanity or
differs in protocol version, Sanity silently stays standalone. When the host and peers match and at least one teammate
is dead, a living player's hallucinations are relayed via the host strictly to dead spectators watching that player:
- **World audio:** monster sounds, footsteps, phantom hazard alerts/clicks, and the Presence (steps, foley, door/vent/valve
  audio) in 3D from the spectator's camera.
- **Lights & items:** synchronized light flickers (global and localized) and vanishing items hidden visually, audibly,
  and from scans without touching colliders. Fear and dread spikes stay strictly local and are never relayed to
  spectators, keeping dead-cam spectating seamless with vanilla.
- **Fake hit:** the damage sound effect and a 3rd-person body flinch visible to spectators (never sent to living teammates).
- **Lost time & fake ship warnings:** the evening sky/ambient lighting and time-of-day music cue when the watched teammate
  steps outside (synced per source slot with a brief exit-sync grace window), plus synchronized fake midnight / fake early vote warning dialogues and icons (yielding immediately to any
  real warning).
- **Phantom walkie:** clicks, relayed footsteps/monster sounds, and death static keyed by walkie `NetworkObjectId`,
  working regardless of whether the walkie is held or pocketed via inventory mods.

No special spectator labels or UI indicators are shown, and switching cameras, reviving, or leaving the moon tears down
all active spectator effects immediately. `SanityNet.cs` provides a reusable foundation for future networked features.

## Testing tools (all off by default)

- `ShowSanityReadout`: sanity, tier, rate, fear and the director's chance on screen.
- `EnableDebugKeys`: F8 fires a random ambient symptom that makes sense right now; F7 opens a debug menu with four tabs: Now
  (what the meter and director are doing, staged opportunity tests and what's showing), Symptoms (fire or stage any symptom),
  Log (the last 80 events) and Tools (set sanity, freeze, ignore conditions, the development log and
  stats switches, loudness).
- `ShowPresence`: a red ball where the Presence is.
- `Diagnostics.cs` records when the game's interact prompt goes missing, with what the mod was doing at the time.

## Anonymous stats and the development log

All of the mod's own files live in its own folder.

**Anonymous stats** (`ShareAnonymousStats`, on by default): one small JSON packet per player per in-game day
(`DayStats.cs`, `DayStats.Packet.cs`), sent in the background when the day ends (`StatsUploader.cs`) to a Google Apps
Script that appends it as a row of a spreadsheet tab named after the mod version (`tools/stats-endpoint/Code.gs`).
- The notice: a one-time box on the main menu (`StatsPanel.cs`: an orange border and text in the game's menu font)
  says so and offers Turn off. It shows once the menu is free (no loading screen or popup) and closes on a choice, on
  any menu button, when the menu moves on, or after 30 s. Nothing is sent until it has been on screen. Whether it was
  shown is kept in the game's own saved preferences (not the config, so a shared modpack config can't skip it); it
  shows again when `StatsUploader.NoticeVersion` goes up (raise it when what's collected changes in a way players
  should hear about).
- Sending: packets wait in `stats/queue/` if they can't be sent (turning sharing off deletes them); the last 10 sent
  are kept in `stats/sent/` for the player to read.
- Contents, in short (`SchemaVersion = 4`): build and a per-launch random code; the day's context (moon, interior and
  weather with their source mod if modded, players, host or not, day length, how it ended), read once a second on
  the moon; time per tier and per place; trips inside (shared from `SanityMeter`); per-symptom counts (including
  inside/outside/ship counts) and per-symptom eligibility ticks; a compact per-event timeline (`events`: timestamp, subtype, tier, place, distance,
  sprint-hold wait, outcome, and linked reaction probe including turn speed, away/toward motion, gait, occlusion, and 30 s ship distance delta);
  short failure reason counts (`fails`); pacing, Poisson roll expectation (`lambda_roll`), and quiet-gap metrics (`pacing`); opportunity roll summaries (`opp`) and `Breaking` spell outcomes (`breaking_spells`);
  dead-player spectator sync counts (`spectate`: peer count, watched seconds, sent/received packet kinds, host-sync flag, protocol mismatch counts, ephemeral `round_id`); meter drain/recovery totals (`loot_halved`, `wasted_0`) and start/end clock fractions (`meter`);
  average walk/sprint pace and powered walkie carry time (`pace`); reactions against control moments (controls split
  into inside/outside/ship/calm, gait-stratified random controls in `gait_ctrl`, and vanilla-twin baselines `twin_fear` / `twin_ship_warn` / `twin_locked_door`; per-symptom places, looking around or flinching within 1.5 s, continuous peak rotation and approach-angle
  deltas, interact `use`, turn speed, busy-state filtering, pre-window fear/damage confound
  guards, and moving/not-sprinting conditional denominators); runtime QA health (`qa`: ghost-fire, stuck, contract, and teardown-leak counters plus frame hitch time); environment counts (`env`: interior lights, loaded plugins); each phantom sound's monster, selection origin
  (`detected` vs `pool`), pool size, recent-danger jumpiness, place and ground and each phantom hit's imitated monster
  and damage; monsters on the moon (with cataloged flag); real scares, damage, death and revives; opportunity roll
  counts; when the apparatus was pulled; loot; settings; debug use; frame rate; a few watched mods, including the test
  tools Imperium and UnityExplorer. Structured numbers flow directly from gameplay systems into `DayStats`. Never
  names, IDs, positions or timestamps. The README lists every field. `schema` changes whenever a field changes meaning;
  unknown values are "unknown" or -1, and a failure in one part never stops the rest.

**Development log** (`Development/DetailedTestLog`, for playtesting; also switchable in the F7 menu's Tools tab): a
detailed CSV per game launch in `telemetry/` inside the mod's folder. Players appear as P1, P2... The stats are
built from the same events, so the in-memory part runs when either setting is on; the file only exists for the log.
Nothing in it is sent. Its rows:
- The first row (SESSION) records the mod version, the config and every tuning number.
- S rows, once a second on a moon: sanity, rate and its parts, where you are, company, fear, health, position and
  view, and more.
- E rows, the moment something happens: entering and leaving places, damage, deaths, tier changes, every symptom and
  how it ended, every roll of the director, loot, reliefs, and a summary at the end of each day.
- REACTION rows measure whether a symptom changed what you did (turning, looking around, stopping, sprinting, scanning, answering the
  walkie), compared with random moments without a symptom.

`tools/analyze.py` summarises the logs or the stats spreadsheet; `tools/replay.py` re-runs the logs through the sanity
formula to test tuning changes before playing (exactly), or estimates them from the stats' time budgets (roughly). Its
numbers must match the C# code.

## Building from source

Needs the .NET 10 SDK.

1. Copy `Config.Build.user.props.template` to `Config.Build.user.props` and set your BepInEx folder (for a mod
   manager profile, the profile's `BepInEx` folder).
2. `dotnet build -c Release`. The DLL is copied into that BepInEx `plugins` folder automatically, and a Thunderstore
   zip is made in `artifacts/thunderstore/`.

Where to start reading the code: the comment at the top of `src/Sanity/Plugin.cs` (shared player, camera, walkie, and
footstep helpers live in `src/Sanity/PlayerUtil.cs`; larger systems split cleanly across `SpectatorSync*.cs` and
`Symptoms/PresenceSymptom*.cs`).

## Known issues and limitations

| Issue | Status |
|---|---|
| Phantom sounds and steps can't play while you sprint (your own steps would drown them out). | Now held for up to 15 s until you slow down; if you keep sprinting, that one is lost. |
| Lost time can still be missed if you don't look at the clock or the sky. | Now always deep dusk/night (9-10:05 PM) with the game's own time-of-day music cue. |
| Phantom sounds and the phantom hit's attack sound only imitate vanilla monsters. On moons with mostly modded monsters there are fewer sounds and fewer hits. | Planned: modded monster support (reading any monster's own sounds). |
| Some items (seen with flasks) act oddly when they vanish. | Being investigated (the development log records which parts were hidden). |
| The Presence previously came too often and stayed silent on turn. | Reworked: lower weight (0.55), 210 s cooldown, 15-28 s pure unseen-person stalker with retreating steps, flanking, waves, environmental cues, and a 3-beat Breaking climax. |
| A lockpicker item does nothing on the fake locked door. | Known gap. |
| Interiors that don't tag their lights the way the game expects can't flicker. | Limitation (the flicker is the game's own). |
| The game's interact prompt was seen disappearing once during testing. | Not caused by Sanity as far as known; the mod records it when it happens. |
| The locked door can be opened right after it showed "Locked". | By design: like the vanishing item, it should leave you thinking "it was just locked". |
| The meter and its tuning come from a handful of sessions with one group and one modpack. | Expect balance changes. |

## Ideas and plans

Spitballed during development. Not built and not promised; some may never happen.

| Idea | Area | Notes |
|---|---|---|
| Modded monster support | Symptoms | Read any monster's sounds by name (footsteps, idle, attack); a config list to exclude some. |
| Lying clock variants | Symptoms | Uneasy: the clock skips ahead for a moment. Disturbed: it slips or freezes for a while. Breaking: it says it's far too late, or runs backwards. |
| Rare loud scare | Symptoms | A big, rare one, for example the Jester (kept out of phantom sounds for now). |
| Aggressive monster sounds at low sanity | Symptoms | For example an angry Thumper in the distance, maybe coming closer. |
| A single near-lethal hit with dread | Symptoms | |
| A real jumpscare when the fake door takes your key | Symptoms | |
| Ghost blips on the ship's radar | Symptoms | |
| Held items acting up | Symptoms | |
| A lying scanner or a haunted terminal | Symptoms | Scanner mods replace scanning, so careful. |
| Breaking distortion | Symptoms | A screen effect at the lowest tier. |
| A glimpse of a teammate who isn't there, a fake body | Symptoms | Needs player models. |
| Apparatus-pulled sequence | Symptoms | Something special when the apparatus is taken (the drain already rises then). |
| Flicker improvements | Symptoms | One light or one direction instead of the whole facility; ship and exterior lights; pocketed flashlights. |
| Faster fade after phantom fear | Symptoms | If episodes feel too long. |
| Limits on repeats | Symptoms | Long sounds and the same monster several times in a row. |
| The Presence doing more | Symptoms | It could set up the locked door or vanishing item in a way that reads as one coherent thing. |
| Micro-texture | Director | Very rare, tiny effects at Uneasy (one far step, one light blinking once) outside the normal count. |
| Smarter picks | Director | Choose the symptom that makes the most sense, not only by chance. |
| Daily scare budget | Director | Soft cap or pace adjustment across a full day. |
| Symptoms that cost sanity | Meter | |
| More inputs to the meter | Meter | Darkness inside (beyond the apparatus), line of sight for company, more teammates together, moon difficulty. |
| A hard mode | Meter | Slower fall but harder recovery, to compare with the current one. |
| Fairer loot sharing | Meter | Split by how much of the trip each hauler carried it. |
| Effects that are actually dangerous | Gameplay | A later phase; everything is harmless for now. |
| A recap after each round | Gameplay | What you experienced, revealed afterwards (shelved until symptom effectiveness is stronger). |
| Sync settings with the host | Multiplayer | So a group plays with the same tuning. |
