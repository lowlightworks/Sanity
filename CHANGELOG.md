# Changelog

The nuts and bolts of every version are in the
[detailed changelog](https://github.com/lowlightworks/Sanity/blob/main/docs/CHANGELOG-detailed.md).

## 0.1.0 (2026-12-16)

Back after a few quiet weeks, I was busy with my uni semester ending. Thanks to everyone who kept playing! I managed to
collect a lot of interesting data to guide this update (it looks like scares were happening a bit too often overall).
Since it's been a while, I wanted to come back with a noticeable change and not just behind the scenes stuff, so you
can now see hallucinations of your friends as you spectate them.

### New
- **Dead-player spectating:** when you die and spectate a friend, you can now hear and see what they're hallucinating
  (monster sounds, footsteps, light flickers, the Presence, vanishing items, walkie clicks, fake hits, and fake night
  skies).
- **Scare frequency setting:** a new setting in the config (and LethalConfig) to turn hallucinations up or down without
  messing with how fast your sanity drains or recovers.
- **Combined and changing weathers:** stacked weather mods now combine properly, and disguised or mid-day changing
  weathers are picked up automatically.

### Changed
- **Better pacing, quieter ship:** hallucinations happen a bit less often overall, phantom monster sounds and fake hits
  no longer happen inside the ship, and other ship scares are much rarer.
- **More believable phantom sounds:** sounds now favor monsters you actually saw or heard recently, avoid repeating the
  same monster back-to-back, and hold back when a moon only has one or two fitting monsters.
- **Locked doors, vanishing items, and lost time:** spread out locked doors and vanishing items a bit more so they stay
  surprising, and adjusted lost time so it actually shows up on shorter or longer modded days.

...and other minor things like bug fixes, modded moon/interior stats fixes, and performance improvements.

## 0.0.3 (2026-11-07)

### New
- Phantom hits now hit like the real thing. Heard a thumper behind you? That's a thumper-sized hit, and a
  thumper-sized scare.
- Pulling the apparatus gets to you now: the lights die, your nerves take a hit, and the dark facility wears you down
  faster on the way out.
- Anonymous gameplay stats, to help balance the mod. You're told on the main menu and can switch it off with one
  click. No names, no IDs; everything that's sent is listed in the README.
- A feedback form and a Discussions page: tell us what got you (links in the README).

### Changed
- Locked doors and vanishing loot turn up earlier, and a little more often.

### Fixed
- Fixed a few bugs, including lost time showing up too early in the day.

## 0.0.2 (2026-11-06)

### Changed
- Sounds and footsteps no longer get lost while you sprint: they wait until you slow down enough to hear them.
- Lost time reworked: you step out of the facility and it's night, music cue and all. It happens more often, never
  right in front of you, and sometimes your walkie clicks on right after.

## 0.0.1 (2026-11-06)

First public release. Very early and still rough: it's out so it's easy to install and share, not because it's
finished. Expect rough edges, and balance changes between versions.

### New
- A hidden sanity meter for every player. Stay alone in the dark too long and it starts slipping; the ship, your crew
  and a good haul bring you back.
- Things start happening that only you can see and hear: lights, sounds, footsteps, a door that won't open... and
  something that likes to follow you around.
- Plays nice with popular mods: HUD mods, Lategame Upgrades, weather mods and modded moons.
- Settings to turn any of it down, or off.
