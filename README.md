# Sanity

*Did you hear that?*

You swear something just moved behind you. Your friends didn't hear a thing.

**Sanity** quietly tracks how well you're holding it together on a moon. When a run starts going wrong, the job wears on your nerves; sticking with your crew, getting back to safety, and small wins help steady you again.

Let your head slip too far and the game starts turning on you. Every hallucination is built to feel indistinguishable from the real thing, so even after hundreds of hours you won't be sure whether to run, hide, or laugh it off.

## What you might run into

- The lights flickering right as you look up at them.
- Something moving or calling out just behind you, with nothing there when you spin around.
- Footsteps keeping pace down an empty corridor, then hurrying out of sight the moment you turn.
- Your walkie clicking on in the dark, with nobody on the other end.
- ...and a handful of nastier tricks that work best when you don't see them coming.

## Multiplayer

Works solo or in any lobby, even if only you have it installed.

When the host and your crew also have Sanity, **dead-player spectating** kicks in automatically: anyone watching your camera after they die hears and sees your hallucinations right along with you.

## Compatibility

Works alongside LethalHUD and GeneralImprovements (health displays), Lategame Upgrades (Locksmith, movement speed, day length), WeatherRegistry / Wesley's Weathers, LethalConfig, and modded moons and interiors. Phantom monster sounds currently imitate only vanilla monsters.

## Anonymous stats

On by default, with a small corner notice on your first launch and a one-click **Turn off** button (also configurable via `ShareAnonymousStats`). Sends one tiny anonymous gameplay summary per in-game day to help tune pacing and catch bugs. Never sends names, Steam IDs, positions, timestamps, or your full mod list, and saves the last 10 summaries locally in `stats/sent/` so you can inspect everything that leaves your machine.

<details>
<summary>See every field included</summary>

| What | Details |
|---|---|
| The build | mod and game version; a random code that resets every launch (cannot link sessions together) |
| The day | moon, interior, weather (with source mod, if modded), day length, lobby size, host flag, how the day ended, surviving crew |
| Sanity | time spent in each state, how often it shifted, lowest point, recovery events |
| Activity | seconds inside / outside / in the ship, alone or with crew, in fear, in the evening, sprinting, dead, and trips inside |
| Symptoms | per symptom: rolls, triggers (by state and location), held while sprinting, skipped reasons, and day mood |
| Reactions | how often players turned, looked around, stopped, sprinted, or scanned after a symptom vs. random quiet moments |
| Sounds and hits | which monster, whether recently detected or general pool, pool size, recent-danger state, surface/location, and player reaction |
| The real game | monsters on the moon (with source mod, if modded), real scares, damage taken, cause of death, revives, loot returned, apparatus pull |
| Settings | mod multipliers, disabled symptoms, debug usage, and presence of a few compatibility-relevant mods |
| Performance | average and lowest frame rate |

</details>

## Feedback & More

- **Quick feedback or ratings:** [Feedback form](https://forms.gle/zraR8cwDnDv6Yz5a7) (1-2 minutes, no sign-in)
- **Moments that got you, ideas, questions:** [GitHub Discussions](https://github.com/lowlightworks/Sanity/discussions)
- **Bug reports:** [GitHub Issues](https://github.com/lowlightworks/Sanity/issues) (your `BepInEx/LogOutput.log` helps a lot, just strip any names first)
- **Want the full breakdown (heavy spoilers)?** Read the [design document](https://github.com/lowlightworks/Sanity/blob/main/docs/design.md) or the [detailed changelog](https://github.com/lowlightworks/Sanity/blob/main/docs/CHANGELOG-detailed.md).

## About

Created with the assistance of AI coding tools (Claude and Gemini), with direction, design, and testing by me. Licensed under [MIT](https://github.com/lowlightworks/Sanity/blob/main/LICENSE).
