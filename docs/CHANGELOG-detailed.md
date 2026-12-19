# Detailed changelog

The technical version of [CHANGELOG.md](../CHANGELOG.md): what changed, with the numbers and where it lives in the
code. For how everything works now, see [design.md](design.md).

## 0.2.2 (2026-12-19)

### Fixed
- **Frozen-clock moon guards** (`Symptoms/FakeShipWarningSymptom.cs`, `Symptoms/LostTimeSymptom.cs`): gated fake midnight warnings and Lost Time on `DayLength.Measured` so moons whose clock never advances (such as `42 Cosmocos` and `42-2 Glimmer`) never trigger impossible clock scares.
- **`SanityNet` disconnect listener leak & version-mismatch tracking** (`SanityNet.cs`): removed the 4 duplicate `OnClientStopped`/`OnServerStopped` delegate subscriptions in `HasDeadListeners`, `SendSpectate`, `OnHello`, and `OnSpectate` (subscribing strictly in `Attach()`), added `DayStats.NoteNetMismatch` on `ProtocolVersion` mismatch, and added an ephemeral host-generated non-zero `uint` `round_id` (`Lowlight.Sanity.RoundId`) per `OnMoon` edge for multiplayer packet correlation.
- **Steam-invite consent notice & stats uploader reliability** (`StatsPanel.cs`, `StatsUploader.cs`): added `TryShowInOrbit` so Steam-invite joiners who skip the main menu still see the one-time anonymous stats notice safely in orbit; fixed `StatsUploader` `302`/`303` redirect handling by following `Location` via `UnityWebRequest.Get`, added `2-25 s` submit / `5-20 s` startup jitter, `30 -> 60 -> 120 s` retry backoff (up to 3 per launch), and `60 KB` JSON array batching (`tools/stats-endpoint/Code.gs` updated with `MAX_CHARS = 64 * 1024`, array-batch support, `waitLock(15000)`, grouped `setValues`, and 45,000-row tab rotation).
- **Phantom hit, footsteps, door & Presence edge cases** (`Symptoms/PhantomHitSymptom.cs`, `PhantomStepsSymptom.cs`, `FakeLockedDoorSymptom.cs`, `Patches/DoorPatch.cs`, `PresenceSymptom.cs`, `SpectatorSync.Items.cs`):
  - Reset `PhantomHitSymptom.playing = false` in `ResetDay()` and `ClearLost()`, set `LastSource` from `PhantomSoundSymptom.PlayCloseOneShot` for directional reaction tracking, and removed unreachable `Hygrodere` and `Butler` entries from `Hits` (excluded by `MonsterSoundCatalog.Attackers`).
  - Only yield the `0.6 s` `PhantomStepsSymptom` tail wait on normal completion, releasing `PhantomAudio` immediately on aborts (`died`, `left the moon`, `entered the ship`).
  - Wrapped `DoorPatch` `EndLockedLook` finalizers in `try/catch` with `Safety.Report`, cached `FakeLockedDoorSymptom.Doors()` once per moon, and cached `PhantomHazardSymptom.EnsureLiveHazards` once per moon (60 s rescan only inside `TryPlay`, never `CantPlayReason`).
  - Guarded `PresenceSymptom.ClimaxCoroutine` tail loop against `isPlayerDead`, `!OnMoon`, and `!ModEnabled.Value`, and replaced per-hide `GetComponentsInChildren<T>()` allocations in `SpectatorSync.Items.cs` with static reusable `List<T>` caches.
- **16-player lobby & telemetry guards** (`SanityMeter.cs`, `SanityReliefs.cs`, `Telemetry.cs`, `FlickerSymptom.cs`): capped teammate-death sanity drops to `25` per `10 s` rolling window, added `RegroupCooldownSeconds = 45f` in `SanityReliefs`, distinguished `"wipe"` day-end when `allPlayersDead`, guarded mid-day stats toggle double-counting (`discardedThisMoon`), and split `"no interior lights"` from normal LOS misses in `FlickerSymptom`.

### Changed
- **Indoor-only Presence** (`Symptoms/PresenceSymptom.cs`): restricted `PresenceSymptom.CantPlayReason` to inside the facility (`!player.isInsideFactory`).
- **Phantom hazard rebalancing** (`Symptoms/PhantomHazardSymptom.cs`): rebalanced mine vs turret preference (`55-70%` mine when both are eligible), relaxed `MineMinSpeed`/`MineStopSpeed` (`0.7f`/`0.5f`), tightened turret alert range (`3.5-7 m` Disturbed, `3-5.5 m` Breaking), and added a lightweight upfront `HasTurretPlacement` check in `CantPlayReason` to cut placement failures.
- **Slow-clock Lost Time ceiling** (`Symptoms/LostTimeSymptom.cs`): lowered the `EarliestSeconds` ceiling from `600 s` (`10 min`) to `450 s` (`7.5 min`) when `DayLength.Factor > 1.3f` so slow-clock modded days still see Lost Time.
- **Poisson director step & finalized Schema v4 QA/telemetry** (`SanityDirector.cs`, `DirectorLayers.cs`, `SymptomTracker.cs`, `DayStats.cs`, `DayStats.Packet.cs`, `Reactions.cs`, `tools/analyze.py`, `tools/replay.py`):
  - Switched `SanityDirector.Tick` and `Waves.Tick` to exact Poisson frame steps (`1 - exp(-lambda * dt)`) and tracked `pacing.lambda_roll`.
  - Added generic `SymptomTracker` runtime QA (`ghost`, `stuck`, `contract`, `leak`, `hitch_ms`, `anoms`) and clean-state teardown audits, vanilla-twin reaction baselines (`twin_fear`, `twin_ship_warn`, `twin_locked_door`), directional occlusion (`occ`), 30 s ship-distance delta (`ship_d`) for slow cognitive symptoms, `opp` opportunity roll tracking, `breaking_spells`, `meter.loot_halved` / `meter.wasted_0`, `env.interior_lights` / `env.plugins`, and removed `placebo_*` probes.
  - Synced `tools/replay.py` with C# parity fixes (combined `+` weathers, `Revive()` relief/bounce reset, `PeakBounceDelay = 15s`, per-day `last_grab_relief`, and `DayMood.Rate`/`Relaxing`/`frequency` in `estimate_rolls`).

## 0.2.1 (2026-12-18)

### Fixed
- **Modded/reserved slot key removal** (`Symptoms/FakeLockedDoorSymptom.cs`): wrapped `DespawnHeldObject` and `DestroyItemInSlotAndSync` in safe fallback removal (`ClearSlotIcon`, `FallbackDespawnKey` clearing local slot state, syncing via `DestroyItemInSlotServerRpc`, and server-despawning `NetworkObject`) so keys in modded reserved slots (such as `ReservedKeySlot`) are still consumed cleanly without throwing or blocking door restoration.
- **Presence pace, retreats, pauses, and debug marker** (`Symptoms/PresenceSymptom.cs`, `PresenceSymptom.Navigation.cs`, `PresenceSymptom.Audio.cs`):
  - Added live `observedWalkSpeed` / `observedSprintSpeed` tracking (`WalkPace` `3.8-8.0 m/s`, `SprintPace` `7.5-15.0 m/s`) and matched step strides (`WalkStride = 1.65f`, `RunStride = 2.4f`, `RunSpeed = 6.2f`, `MinWalkStepGap = 0.38f`, `MinRunStepGap = 0.22f`) so movement keeps pace with vanilla and speed-modded lobbies instead of running in place.
  - Extended turn retreats (`4-6` steps, `2.6 s` cap, `6.5-12 m` reachable NavMesh cover search, immediate `BreakLosOrEnd` if still in sight when finished, `0.8-1.5 s` post-retreat pause).
  - Kept Presence active when the player pauses (finishing cautious flank steps or pulling `nextEnvCueAt` closer) and in tight modded interiors (accepting partial NavMesh flank paths and adding a local unseen pacing fallback; tightened `nextEnvCueAt` to `2.5-4.5 s` initial / `3.0-5.5 s` ongoing).
  - Removed `Observed` suppression so the `ShowPresence` red ball is purely visual and no longer disables retreats or unseen checks.

### Changed
- **Solo footsteps & Uneasy audibility** (`Symptoms/PhantomStepsSymptom.cs`, `Symptoms/PhantomSoundSymptom.cs`): scaled `PhantomStepsSymptom.WeightAt` by `SoloWeightScale = 0.35f` when playing solo (keeping `Follow` mode intact), and pulled Uneasy distances closer (`PhantomSound` `10-16 m` -> `8-13 m`, `PhantomSteps` Pass `8-13 m` -> `6.5-11 m`).
- **Sprint hold window** (`SprintHold.cs`): increased `HoldSeconds` from `10f` to `15f` so held sound and footstep rolls survive longer sprints.

## 0.2.0 (2026-12-18)

### New
- **Phantom hazards** (`Symptoms/PhantomHazardSymptom.cs`, `Patches/RoundManagerPatch.cs`, `SpectatorSync.Senders.cs`, `SpectatorSync.Effects.cs`):
  - Harmless `Disturbed+` facility landmine and turret scares (`BaseWeight = 0.9f`, `RecoverySeconds = 150f`), unlocked by a pre-spawn moon/interior hazard pool snapshot captured before `RoundManager.SpawnMapObjects` (never inspecting whether real hazards actually spawned, while keeping 8 m clear of live mines and 10-15 m clear of live turrets).
  - **Landmine:** triggers the step-on `minePress` click under your feet on newly entered facility ground (when not looking down at the floor), followed by the `mineTrigger` windup beep when you step off; cancelled cleanly if you freeze for 1.5 s or look down at the empty floor before stepping off (never explodes or deals damage).
  - **Turret:** plays `detectPlayerSFX` behind or beside you (4.5-8.5 m at `Disturbed`, 3.5-6.5 m at `Breaking`) only in unexplored, not-recently-seen 3 m grid cells, without a fake detector light.
- **Fake ship warnings** (`Symptoms/FakeShipWarningSymptom.cs`, `Patches/EntrancePatch.cs`, `SpectatorSync.Senders.cs`, `SpectatorSync.Effects.cs`):
  - Separate `Disturbed+` once-per-day symptom (`BaseWeight = 0.45f`, `RecoverySeconds = 600f`) blocked whenever a real departure warning or early-leave countdown is active or Lost Time is running.
  - **Fake midnight warning:** fires in solo or multiplayer after 5+ continuous minutes inside while real time is still at or before roughly 8:00 PM; clears on exiting the facility or after 90 s.
  - **Fake early vote:** fires outside the ship in multiplayer (1+ living teammate) after 60+ s with zero player contact (line of sight, proximity, voice, or powered walkie); clears on teammate contact, boarding the ship, or after 90 s without mutating real votes or the ship monitor.
- **Head-turn reaction tracking** (`Reactions.cs`, `DayStats.cs`, `tools/analyze.py`): added `looked_around` (detecting >=90 deg total yaw change, >=120 deg jerk in 0.5 s, or >=150 deg sweep within 1.5 s) across probes and aggregate reaction summaries, bumping `DayStats.SchemaVersion` to `3` (`NoticeVersion` unchanged at `1`, no re-prompting).

### Changed
- **Presence ground-up rework** (`Symptoms/PresenceSymptom.cs`, `PresenceSymptom.Audio.cs`, `PresenceSymptom.Navigation.cs`):
  - Reworked into a pure unseen-person stalker (`BaseWeight = 0.55f`, `CooldownSeconds = 210f`, `RecoverySeconds = 240f`, `15-28 s` duration) with personality weights by tier (`Cautious`, `Stalker`, `Surging`) and shifting wave phases (`Observe`, `Flank`, `Surge`).
  - Added immediate opening cues (`0.1-0.3 s`), stride-driven floor-surface-accurate footsteps, "one step too late" when stopping suddenly (`0.25-0.45 s` lag), 3-5 brisk retreating steps around cover when looked toward (up to 2 retreats per episode, never freezing invisibly in open view), audio-only door/vent/steam-valve/foley cues, localized `SetTrigger("Flicker")` bulb flickers, and a 3-beat `Breaking` climax (local flicker + closing sprint -> `PhantomHitSymptom.Person` or shove whiff -> `PhantomDread` fear spike).
- **Tighter phantom hits** (`Symptoms/PhantomHitSymptom.cs`): synced `CauseLead = 0.15f` behind `1.5-2.5 m` melee cause audio, changed recovery after the 10 s hold to FPS-independent `~40 HP/s`, scaled local fear spikes to match vanilla attack sizes (`0.5` / `0.6` / `0.75`), and fixed busy audio-slot handling (`CanLandHitReason`).
- **Standalone vanishing scrap & pacing tuning:** `VanishingItemSymptom.cs` now targets standalone visible scrap only (`3 m` radius / `20 deg` cone clear of other ground items, skipping tools and piles); `LostTimeSymptom.cs` narrowed its fake clock range to `9:00-10:05 PM`; `FakeLockedDoorSymptom.cs` nudged `OpportunityChance` from `0.14f` to `0.16f`; `FlickerSymptom.cs` (`BaseWeight = 0.9f`, `RecoverySeconds = 100f`) and `PhantomSoundSymptom.cs` (`RecoverySeconds = 125f`) spaced slightly further apart.
- **Vanilla-consistent dead-player spectating** (`SpectatorSync.cs`, `PhantomDreadSymptom.cs`): removed fear/dread heartbeat relays to dead spectators (`Kind.FearSpike` deleted) so dead-cam spectating never adds fear/audio effects teammates wouldn't experience in vanilla.

### Fixed & Refactored
- **Key consumption & Locksmith safety** (`Symptoms/FakeLockedDoorSymptom.cs`): fixed `TakeKey` NRE/slot mismatches with `ItemOnlySlot` / `ReservedItemSlot` (`DestroyNonHeldSlot`, null guards), tracked `TempLocked` doors explicitly so `EndLockedLook` never unlocks real doors, and fixed `pickable` trigger scanning across all `Changed` entries.
- **Gameplay, networking & stats fixes:**
  - Fixed `LostTime` `played_inside` -> `played_outside` attribution in `DayStats` (`OpportunitySymptom.CommitMoment` passes `SanityMeter.PlaceOf(player)`).
  - Hardened `FakeShipWarningSymptom.RealShipLeaving` / `LostTimeSymptom` so partial non-leaving votes do not count as real departure; ensured `PhantomWalkieSymptom` stops active relays on interruption and `SpectatorSync.CleanupEffects()` clears active spectated walkies, validates incoming floats (`IsFinite`), and verifies watched client slot identity.
  - Fixed `SanityMeter` / `SanityDirector` `ModEnabled` gating, mid-round `Revive()` resets (`SanityReliefs.ResetProgress()`), `ResetMoonState()`, `PhantomFearSymptom.ResetDay()`, `PhantomSoundSymptom` `NightOnly` clearing, `LootRecovery` zero-sync scene fallback, and `SanityNet` disconnect/main-menu (`MenuPatch`) resets.
  - Hardened `StatsUploader` (`Sharing` and `File.Exists` checks + queue cleanup) and `Telemetry` (whitelisted `DAY_PROFILE` / `DAY_OPPORTUNITIES` while dead, reset per-day sample counters, guarded `Clean` and null menu managers).
- **Architecture & cleanup:** added shared `PlayerUtil.cs` (`LocalPlayer`, `IsLocalPlayer`, `EyeOrigin`, `EyeForward`, `YawOf`, `CarriesWalkie`, `FootstepClips`), split `SpectatorSync*.cs` and `PresenceSymptom*.cs` into focused `partial class` files, reused static scratch lists in `VanishingItemSymptom.cs`, scrubbed stale/internal/redundant comments, synced `docs/design.md`, and verified zero warnings under strict `AnalysisLevel=latest`.

## 0.1.0 (2026-12-16)

### New
- **Dead-player spectating & NGO messaging** (`SanityNet.cs`, `SpectatorSync.cs`, `Patches/ClockPatch.cs`,
  `Patches/PlayerControllerBPatch.cs`, `Symptoms/MonsterSoundCatalog.cs`):
  - Lightweight custom message handshake (`Lowlight.Sanity.Hello`, `Lowlight.Sanity.Spectate`, `ProtocolVersion = 1`)
    over Unity Netcode `CustomMessagingManager` with automatic mixed-lobby standalone fallback and zero traffic while
    all players are alive.
  - Mirrors active hallucinations strictly to dead spectators watching that living teammate: world monster sounds,
    human footsteps, the Presence, facility/flashlight flickers, vanishing items (visuals, lights, audio, and scan node
    only, never colliders), phantom hit SFX and a 3rd-person `Damage` animation flinch (never sent to living
    teammates), Lost Time evening sky/sun animation + music cue (with a 1.5 s exit-sync grace window and per-source
    slot tracking), and Phantom Walkie clicks/death static/relayed audio keyed by `WalkieTalkie.NetworkObjectId`
    (held or pocketed). Strict teardown runs on camera switch, revive, disconnect, or orbit return.
- **Scare frequency config dial** (`Plugin.cs`, `SanityDirector.cs`): added `Tuning/ScareFrequency` (`0` to `3`,
  default `1`) scaling both ambient roll frequency and `quietSeconds` tension buildup linearly while leaving
  `SanityMeter` drains/recoveries untouched.
- **Combined & dynamic WeatherRegistry support** (`Weather.cs`):
  - Stacked `+` weathers stack via diminishing returns (`strongest + 0.5 * extra`, capped at `1.6x` outside and `1.4x`
    inside, taking max `NightHeadStart`).
  - Calls `WeatherRegistry.WeatherManager.GetCurrentWeatherName(level, ignoreOverride: true)` with a reflection
    fallback over active `WeatherManager.Weathers` (`Effect.EffectEnabled`) for uncertain/progressing names (`?`, `/`,
    `unknown`), refreshing every 5 s and logging `WEATHER_CHANGED` on mid-day switches.

### Changed
- **Two-lane director & pacing calibration** (`SanityDirector.cs`, `Symptoms/OpportunitySymptom.cs`, `DirectorLayers.cs`):
  - Replaced `ArmedSymptom.cs` with `OpportunitySymptom.cs` (`FakeLockedDoorSymptom`, `VanishingItemSymptom`,
    `LostTimeSymptom`). Opportunity symptoms stay out of the random lottery, watch silently for their discrete trigger,
    and share the director's pacing clock (`ComputePacing`, tier, `ScareFrequency`, `Waves`, `DayMood`, and
    `Recovery` recovery weight) without wasting failed rolls. `FakeLockedDoorSymptom` stages at most 1 unseen door
    group with a `120 s` per-door recheck (`OpportunityChance = 0.14f`, `RecoverySeconds = 420f`); `VanishingItemSymptom`
    rolls per reach with a `45 s` per-item recheck (`OpportunityChance = 0.055f`, `RecoverySeconds = 420f`).
  - Set `MaxChancePerSecond = 0.024f`, `DepthFloor = 0.22f` (smooth ramp leaving Calm), and `ShipRateMultiplier = 0.25f`.
  - Moved `FlickerSymptom` back to direct ambient push (`BaseWeight = 1.35f`, `CantPlayReason` verifies a visible
    powered light via `NearestVisibleLight`); removed `Chains` (`DirectorLayers.cs`, `SanityDirector.cs`) and
    `PresenceSymptom.TryArmCompanion`; trimmed `PhantomFearSymptom` (`BaseWeight = 0.35f`, `RecoverySeconds = 240f`,
    `SharedGapSeconds = 150f`) and `PhantomDreadSymptom` (`BaseWeight = 0.35f`, `RecoverySeconds = 420f`).
  - Blocked `PhantomSoundSymptom` and `PhantomHitSymptom` while inside the ship.
- **Smart phantom monster sounds** (`Symptoms/PhantomSoundSymptom.cs`, `SanityMeter.cs`):
  - Removed unseen proximity boosts and the 90-degree misdirection angle while keeping the 8 m same-kind overlap guard.
  - Added throttled (`0.5 s`) sight/audio detection (`2.5x` weight boost decaying over `180 s`, max age `480 s`),
    anti-repeat cooldown (`RepeatFloor = 0.1f`, `RepeatRecoverySeconds = 210f`), small-pool holdback (`0.45x` for 1
    monster, `0.75x` for 2), and soft jumpiness lift (`0.80x` baseline rising to `1.0x` over `150 s` after real
    detection, fear jump, damage, or nearby teammate death).
- **Lost time timing for modded days** (`Symptoms/LostTimeSymptom.cs`, `SanityMeter.cs`):
  - Capped the day-length-scaled landing wait at `MaxMinutesAfterLanding = 10f` real minutes, and changed inside visit
    tracking to `SanityMeter.CurrentInsideTripSeconds` / `LastCompletedInsideTripSeconds` (`MinInsideSeconds` stays
    `180 s` on normal/long days and scales down to a `120 s` floor on shorter days).
- **Anonymous stats v2 & endpoint tabs** (`DayStats.cs`, `StatsUploader.cs`, `tools/stats-endpoint/Code.gs`, `tools/analyze.py`):
  - Bumped `SchemaVersion = 2` while keeping `NoticeVersion = 1` (no re-prompting). Replaced log-text regex parsing
    with direct structured ingestion (`NoteInsideTrip`, `NoteSymptom*`, `NoteReaction`, `NoteLostTime`, `NoteSound`,
    `NoteEligibility`), split quiet controls into `control_inside`/`control_outside`/`control_ship`/`control_calm`,
    added per-symptom place counts (`played_inside`/`outside`/`ship`) and sound context (`origin`, `pool`, `jumpy`),
    and dropped obsolete `armed`/`chains`.
  - Updated `Code.gs` to route packets into spreadsheet tabs named by `a.b.c` version (`0.0.3`, `0.1.0`, `other`).
- **One-time config reset** (`Plugin.cs`, `thunderstore.toml`): added `Internal/ConfigVersion` (`CurrentConfigVersion = 1`)
  so upgrading resets tuning/symptom entries to `0.1.0` defaults and clears orphaned keys while preserving
  `ShareAnonymousStats`. Added `serverside` alongside `clientside` in `thunderstore.toml`.

### Fixed
- **Modded moon and interior sources** (`ContentInfo.cs`): reads `ModName` then `contentSourceName` (fixing the old
  `ContentSourceName` typo); vanilla content always reports `"vanilla"`.
- **Tools** (`statsdata.py`): reads stats CSV exports even without a header row.
- **Lifecycle, safety & cleanup** (`SpectatorSync.cs`, `SanityNet.cs`, `SanityMeter.cs`, `SanityDirector.cs`, `DayStats.cs`,
  `Telemetry.cs`, `Weather.cs`, `PhantomAudio.cs`, `StatsUploader.cs`, `DebugMenu.cs`, `InputWatch.cs`, `Symptoms/*`):
  - Replaced `?.` / `??` null-conditionals on `UnityEngine.Object` subclasses with explicit `!= null` checks; guarded
    all `player.gameplayCamera` and `hud.UIAudio` accesses; validated/clamped incoming NGO payload floats and player slots;
    deduplicated `PresenceSymptom.SetPiece` before running sub-effects; filtered passive wildlife (`DoublewingAI`,
    `DocileLocustBeesAI`) out of monster jumpiness detection; saved ongoing inside trips if a round ends while inside;
    gated `Insights` and file-only telemetry behind `FileWanted`; eliminated per-frame closure allocations in `DayStats`
    and periodic list allocations in `Weather`; resolved all strict `AnalysisLevel=latest` analyzer warnings.

## 0.0.3 (2026-11-07)

### New
- **Phantom hits imitate the monster** (`PhantomHitSymptom.cs`). The attack sound picks the monster, only among those
  whose hit fits the room left on the shown health (`PhantomSoundSymptom.PlayCloseOneShot` takes a filter and returns
  the monster's name), then one hit for that monster's real damage in the game: hoarding bug 30, thumper 40,
  hygrodere 35, baboon hawk 20, snare flea 10, butler 10, giant sapsucker 10, puma 7. "A person" hits for 20 (a
  shovel): the hit after a rush of phantom steps (chain), and the Presence's finale when its mask is a person. The
  Presence wearing a monster hits as that monster; bunker spider and coilhead (90, more than can be shown above 26)
  and monsters that only kill don't fake hits, so the Presence picks another finale. A hit never comes out of
  silence: on its own it needs its attack sound (it used to fall back to a silent "person" hit), and the Presence's
  comes right after its step behind you. Camera shake is big from 20 up;
  the fear spike is sized to the hit (0.6 from 30 damage, 0.45 around 20, 0.3 for 10 or less; it was 0.45 always).
  Replaces 1-3 hits (2-4 at Breaking) of 8-15 each. A Breaking hit still counts as a peak for the director.
- **Apparatus pulled** (`SanityMeter.OnPowerOff`, `Patches/ApparatusPatch.cs`). On the game's radiation warning (it
  plays a moment after the power is cut for good, on every player's HUD, and only for the apparatus): an instant drop
  of 10 if you're inside, 4 elsewhere (scaled by `DrainMultiplier`), then the inside drain and its cap are x1.75 for
  the rest of the day (the same way weather scales them). If the warning never comes (another mod), the power being
  off for good (`RoundManager.powerOffPermanently`) starts it 3 s later. Event APPARATUS_PULLED; `replay.py` mirrors
  the drop and the multiplier.
- **Anonymous stats** (`DayStats.cs`, `StatsUploader.cs`, `StatsPanel.cs`, `ContentInfo.cs`, `Patches/MenuPatch.cs`).
  One JSON packet per player per in-game day, sent in the background with UnityWebRequest to a Google Apps Script
  (`tools/stats-endpoint/Code.gs`) that appends it as a row of a spreadsheet.
  - On by default (`Stats/ShareAnonymousStats`). A one-time notice on the main menu: a bordered box in the game's
    menu font with Keep sharing / Turn off / What's sent?. It waits until the menu is free, closes on a choice, on any
    menu button, when the menu moves on (another screen, the loading screen, a popup) or after 30 s. Whether it was
    seen is kept in the game's PlayerPrefs (not the config, so a modpack's shared config can't skip it); it shows
    again when `StatsUploader.NoticeVersion` goes up. Nothing is sent until it has been on screen.
  - Contents: build, game version, a random code per game launch (no lasting ID); the day's context (moon, interior,
    weather with vanilla flags and source mod, through LethalLevelLoader or the monster's assembly), players, role,
    day length, how the day ended (left, early vote, quit, disconnected); time per tier and per place, trips inside,
    dead time, revives; per-symptom counts (drawn, played, armed, held, dropped, failed, rejected, played per tier);
    reactions against control moments; each phantom sound (monster, place, the floor under you read by a raycast,
    reaction) and phantom hit (imitated monster, damage); monsters on the moon; real scares, damage, death; loot;
    when the apparatus was pulled; what kept each symptom from playing; mood, echoes, chains; settings; debug use;
    watched mods (including the test tools Imperium and UnityExplorer, so odd days can be explained); errors; frame
    rate. The day's context is a once-a-second snapshot taken on the moon (orbit resets the weather, day length and
    mood first; a disconnect removes the round).
  - Queue in `stats/queue/` inside the mod's folder (sent on the next launch or day if offline; deleted if sharing is
    turned off); the last 10 sent are kept in `stats/sent/`. A redirect from the script counts as delivered (it isn't
    followed, so a row is never sent twice). Files are written without a byte-order mark.
  - Every part fails on its own; the first error is logged once.
- **Feedback channels**: a form and GitHub Discussions, linked in the README.
- **Tools**: `analyze.py` and `replay.py` read the stats export (CSV with a `json` column) through `statsdata.py`:
  duplicates (session + day) skipped; no day thrown away: a day where the debug menu changed the meter or director is
  left out of only those numbers, and days with test tools are kept and counted. `analyze.py` reports the pooled
  numbers (tier split overall, by lobby size and with `--per-moon` by moon; symptoms per hour; reactions against
  control; phantom sounds and hits; monsters; the apparatus); `replay.py` gives a rough drain and gain estimate per
  day from the time budget.

### Changed
- **Locked door and vanishing item** can be armed from Uneasy, at weight 1.0 there (1.6 below). The director supports
  per-tier weights (`Symptom.WeightAt`).
- **Lost time** no longer takes one of the two armed slots (`ArmedSymptom.CountsTowardCap`), so it can't keep the
  flicker, the locked door or the vanishing item from arming.
- **The development log**: setting renamed `Development/DetailedTestLog` (was `Telemetry/EnableTelemetry`; the old
  entry does nothing), CSVs moved from `BepInEx/Sanity_Telemetry/` to the mod's folder under `telemetry/`, file names
  without the player's name, players written as their lobby slot (P1, P2...). Also switchable in the F7 menu's Tools
  tab. The recording behind it runs when either the log or the stats is on; only the log writes a file. Its DAY_END
  `day_length` is -1 when the clock didn't move enough to measure.

- **Docs**: the README is cut down to what a player needs (the anonymous stats field list stays in full);
  `docs/design.md` is the full reference, with a contents list and new Settings, Compatibility and Building from
  source sections. The public changelog is sorted into New / Changed / Fixed; this file holds the technical details.

### Fixed
- **Day length** (`DayLength.cs`): measured against the vanilla pace (a clock day of 1080 game units at the game's
  time speed of 1.4, about 771 real s; 700 s from landing at 7:40 AM to midnight). A normal day now reads x1.0; it
  read x0.71, so lost time's "6 minutes after landing" came after about 4.

## 0.0.2 (2026-11-06)

### New
- **Held while you sprint** (`SprintHold.cs`): a phantom sound or phantom steps drawn while you sprint waits up to
  10 s for you to slow down instead of being skipped (the roll is spent, like arming). One at a time, outside the
  armed cap. Events: SYMPTOM_ARMED "waits for you to stop sprinting", SYMPTOM "(held while you sprinted)",
  SYMPTOM_DROPPED.

### Changed
- **Lost time reworked** (`LostTimeSymptom.cs`, `Patches/EntrancePatch.cs`):
  - When: at least 6 real minutes after landing on a normal-length day (scaled by day length) and one unbroken visit
    inside of at least 3 minutes (was: from 1 PM on the clock, 2 minutes inside). Daily chance 80% (was 55%).
  - What: the clock shows 8 to 10 PM (was the real time plus 3-6 hours, up to 11:50 PM), the sky and light match, and
    the game's own time-of-day music cue plays; it lasts 12 s (was 7) before sliding back.
  - How: applied at the exit, in the same frame as the game's entrance teleport, so it's already night when you're
    outside. Not armed once the ship is leaving (early vote, midnight warning); an armed one is dropped and a showing
    one ends.
- **Lost time's walkie click** chain: 50% (was 25%).

## 0.0.1 (2026-11-06)

First public release.

### New
- **The sanity meter** (`SanityMeter.cs`), 0 to 100, at 100 off a moon. Tiers Calm (75+), Uneasy (52-75), Disturbed
  (25-52), Breaking (below 25), with a 3-point deadband on the way up.
  - Drains: inside 0.36/s growing to x1.5 over 4 minutes inside, capped at 0.495/s, fading over 15 s after you leave;
    outside 0.1/s; night (outside, or the ship with doors open) up to 0.4/s by Midnight; fear from 0 at 0.1 to 0.5/s
    at 1.0. Company (a living teammate within 10 m, kept to 14 m, within 4 m of height) halves inside, outside and
    night drain. Lobby size scales them (1 player x0.90 to 5+ x1.20). Weather multipliers per weather (`Weather.cs`,
    names through WeatherRegistry; `Weather/Overrides` in the config), with numbers for Wesley's Weathers.
  - Gains: the ship (0.35/s doors open, 0.5/s closed by day, sliding to 0.1 / 0.3 by Midnight; x1.1 with company;
    ramps up over 30 s; up to twice as strong near 0; never above 85). Reliefs (`SanityReliefs.cs`): regroup +16 (up
    to +32), breather +10, finding scrap +2, and the bounce out of Breaking after 75 s (back to 58, drains at half for
    45 s). Loot brought to the ship (`LootRecovery.cs`), sized by its share of the day's loot (up to 15 per item, 65%
    to the finder, half after 30 a day).
  - Instant drops: damage 0.2 per HP (at most 10, falls half), a teammate dying (10 nearby, 5 from the ship, 2
    elsewhere), fear jumps to 0.4+ (5, at most every 8 s). Revived: 85.
- **The director** (`SanityDirector.cs`, `DirectorLayers.cs`): per second 0.044 x depth x dip x tension x wave x mood;
  a weighted lottery with soft recency (recovery); armed symptoms (at most 2 waiting, 5 s from any other symptom);
  waves, day moods, chains, peaks and relax windows, echoes of real scares.
- **Symptoms** (`Symptoms/`): Flicker, Phantom fear, Phantom dread, Phantom sound, Phantom steps, Phantom walkie,
  Phantom hit, Locked door, Vanishing item, Lost time, the Presence. All from the game's own sounds and effects,
  local to your screen (except a key used on the fake locked door, which is really used up, and the hit's flinch
  holding back your animation sync for 1.2 s).
- **Compatibility**: GeneralImprovements and LethalHUD health and clock displays (`Compat/`), Lategame Upgrades
  (Locksmith, speed upgrades, longer days), Wesley's Weathers through WeatherRegistry, modded moons and interiors.
- **Config**: master switch, a switch per symptom, drain and recovery multipliers, phantom loudness.
- **Testing tools** (off by default): on-screen readout, the F7 debug menu, F8 (a random symptom that fits), the
  Presence marker, a local CSV log with reaction probes and player profiles, `analyze.py` and `replay.py`.
- **Release button**: a GitHub Actions workflow that builds and publishes to Thunderstore.
