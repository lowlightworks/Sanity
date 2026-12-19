# Changelog

The full technical breakdown of every version lives in the
[detailed changelog](https://github.com/lowlightworks/Sanity/blob/main/docs/CHANGELOG-detailed.md) (heavy spoilers).

## 0.2.2 (2026-12-19)

Reliability, balance, and multiplayer polish pass ahead of the next major update.

### Fixed
- Fixed a few scares behaving awkwardly on modded moons with unusual day timers.
- Fixed a multiplayer cleanup bug that could build up across multiple rounds.
- Improved anonymous stats delivery reliability, including when joining lobbies straight through a Steam invite.

### Changed
- Tuned indoor/outdoor pacing, modded-moon behavior, and overall scare reliability across both solo and larger lobbies.
- General audio, reaction, and edge-case polish.

## 0.2.1 (2026-12-18)

Quick hotfix after 0.2.0 to smooth out a few rough edges.

### Fixed
- Fixed an error that could happen when using keys stored in modded inventory slots.
- Fixed a few movement and pacing issues with some of the reworked 0.2.0 scares, especially alongside speed or stamina mods.

### Changed
- Small audio and balance tweaks to make early scares land a bit better and improve solo play.

## 0.2.0 (2026-12-18)

A bigger polish and content pass following the 0.1.0 data. Added a few new ways for the game to mess with you when
things get rough, gave the stalking experience a full ground-up rework, and did a thorough cleanup pass across the
whole mod.

### New
- **New hallucinations:** added facility hazard tricks and ship-related mindgames once your nerves start fraying.

### Changed
- **Reworked stalking experience:** whatever is following you around is now far more convincing and unpredictable,
  with better movement, timing, and environmental cues, while showing up a bit less often so it stays unsettling.
- **Tighter timing and pacing:** physical scares now land faster and cleaner, item tricks behave better around
  cluttered loot, and flickers and phantom sounds are spaced out a bit more.

...and a thorough bug-fix and cleanup pass under the hood covering spectating edge cases, walkies, mid-round revives,
and overall stability.

## 0.1.0 (2026-12-16)

Back after a few quiet weeks, I was busy with my uni semester ending. Thanks to everyone who kept playing! I managed to
collect a lot of interesting data to guide this update (it looks like scares were happening a bit too often overall).
Since it's been a while, I wanted to come back with a noticeable change and not just behind the scenes stuff, so you
can now see hallucinations of your friends as you spectate them.

### New
- **Dead-player spectating:** when you die and spectate a friend, you can now hear and see what they're hallucinating.
- **Scare frequency setting:** a new config option to dial hallucinations up or down independently.
- **Combined and changing weathers:** stacked weather mods now combine properly, and disguised or mid-day changing
  weathers are picked up automatically.

### Changed
- **Better pacing, quieter ship:** hallucinations happen a bit less often overall, the ship is much calmer, and monster
  sounds better match what you've actually run into recently.
- **Modded day balance:** spread out several hallucinations so they stay surprising on both shorter and longer modded
  days.

...and other minor things like bug fixes, modded moon/interior stats fixes, and performance improvements.

## 0.0.3 (2026-11-07)

### New
- More convincing physical scares that match real danger.
- Losing facility power now adds to the tension on the way out.
- Anonymous gameplay stats to help balance the mod (with a one-click opt-out on the main menu) and feedback links.

### Changed
- Several subtler hallucinations now show up a little earlier and more reliably.

### Fixed
- Fixed a few bugs, including an outdoor hallucination triggering too early in the day.

## 0.0.2 (2026-11-06)

### Changed
- Sounds and footsteps now wait until you slow down from sprinting so they don't get drowned out.
- Reworked one of the rarer outdoor hallucinations so it lands more convincingly.

## 0.0.1 (2026-11-06)

First public release. Early build out for testing and sharing.

### New
- Core sanity system with psychological hallucinations that creep in when a run starts going wrong.
- Compatibility with popular HUD, weather, and moon mods, plus config options to tune or toggle everything.
