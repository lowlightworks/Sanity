"""Summarise telemetry: what each player went through, what the director did, what looks off.

Reads either kind of file:
  - detailed local logs (the development setting): one CSV per game launch, from the mod's telemetry/ folder;
  - the anonymous stats spreadsheet, downloaded as CSV (one row per player-day): a pooled report instead.

Usage (from the repo folder):
    python tools/analyze.py path/to/telemetry/*.csv
    python tools/analyze.py FILE --days        (local logs: adds a per-day table)
    python tools/analyze.py stats.csv          (the stats export; --per-moon adds a table per moon)

Reads old and new CSV formats. Natural symptoms are counted separately from debug/F8 ones.
"""
import argparse
import csv
import glob
import math
import re
import statistics
from collections import Counter, defaultdict

from statsdata import get, is_default_settings, is_stats_file, load_stats, meter_touched, quantiles, test_tools

TIERS = ["Calm", "Uneasy", "Disturbed", "Breaking"]

# ROLL row: "<tier> <where> <company|alone> chance X[ F8] | Key=wN Key=[reason] ... | Key:rejected[...] Key:played -> Key"
ROLL_STATUS = re.compile(r"(\w+)=(?:w([\d.]+)|\[([^\]]*)\])")
ROLL_PICK = re.compile(r"(\w+):(rejected|failed|played|armed|held)(?:\[([^\]]*)\])?")


def kind(reason):
    """The kind of a 'can't play' reason: the part before its colon ('fear: 0.15 (...)' -> 'fear')."""
    return reason.split(":", 1)[0] if ":" in reason else reason


def summarise_rolls(events):
    """Natural rolls (ROLL rows without F8): how often each symptom was in the lottery, what kept it out, what the draws did."""
    rolls = []
    for r in events:
        if r["event"] != "ROLL":
            continue
        parts = r["detail"].split(" | ")
        if len(parts) >= 3 and " F8" not in parts[0]:
            rolls.append(parts)
    if not rolls:
        return
    per_tier = defaultdict(Counter)
    in_lottery = defaultdict(Counter)   # symptom -> tier -> rolls it was in
    kept_out = defaultdict(Counter)     # symptom -> kind of reason -> rolls
    drawn = defaultdict(Counter)        # symptom -> rejected / failed / played
    fails = Counter()
    for context, statuses, picks in (p[:3] for p in rolls):
        tier = context.split()[0]
        per_tier[tier]["rolls"] += 1
        for key, weight, reason in ROLL_STATUS.findall(statuses):
            if weight:
                in_lottery[key][tier] += 1
            else:
                kept_out[key][kind(reason)] += 1
        draws, _, played = picks.rpartition(" -> ")
        for key, what, why in ROLL_PICK.findall(draws):
            drawn[key][what] += 1
            if what == "failed":
                fails[f"{key}: {why}"] += 1
        per_tier[tier]["played" if played.strip() != "none" else "nothing"] += 1
    print("natural rolls: " + ", ".join(
        f"{t} {per_tier[t]['rolls']} (played {pct(per_tier[t]['played'], per_tier[t]['rolls'])})"
        for t in TIERS if per_tier[t]["rolls"]))
    for key in sorted(set(in_lottery) | set(kept_out) | set(drawn)):
        lottery = " ".join(f"{t[0]} {in_lottery[key][t]}/{per_tier[t]['rolls']}" for t in TIERS[1:] if per_tier[t]["rolls"])
        out = ", ".join(f"{k} {n}" for k, n in kept_out[key].most_common(3))
        d = drawn[key]
        print(f"  {key:13} in lottery {lottery:28} drawn: played {d['played']} armed {d['armed']} held {d['held']} rejected {d['rejected']} failed {d['failed']}"
              + (f" | kept out by: {out}" if out else ""))
    for reason, n in fails.most_common(5):
        print(f"  failed after being drawn x{n}: {reason}")


def summarise_eligibility(events):
    """DAY_ELIGIBILITY rows: share of the possible time each symptom could have played, and the main blockers."""
    rows = [r for r in events if r["event"] == "DAY_ELIGIBILITY"]
    if not rows:
        return
    sampled = Counter()
    could = defaultdict(Counter)
    blocked = defaultdict(Counter)
    for r in rows:
        parts = r["detail"].split(" | ")
        for token in parts[0].split()[1:]:
            name, _, seconds = token.partition("=")
            sampled[name] += float(seconds)
        for part in parts[1:]:
            key, _, rest = part.partition(" ")
            main, _, blockers = rest.partition(" blocked=")
            for token in main.split():
                name, _, seconds = token.partition("=")
                could[key][name] += float(seconds)
            for item in filter(None, blockers.split("/")):
                name, _, seconds = item.rpartition(":")
                blocked[key][name] += float(seconds)
    columns = ["U", "D", "B", "inside", "outside", "ship"]
    print("could play (% of time symptoms were possible): sampled "
          + " ".join(f"{c} {sampled[c]:.0f}s" for c in columns))
    for key in could:
        total_blocked = sum(blocked[key].values())
        top = ", ".join(f"{name} {pct(seconds, total_blocked)}" for name, seconds in blocked[key].most_common(3))
        print(f"  {key:13} " + " ".join(f"{c} {pct(could[key][c], sampled[c]):>4}" for c in columns)
              + (f" | blocked by: {top}" if top else ""))


def load(path):
    with open(path, newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def pct(part, whole):
    return f"{100 * part / whole:.0f}%" if whole else "-"


def summarise(path, show_days):
    rows = load(path)
    samples = [r for r in rows if r["kind"] == "S" and r["dead"] == "0"]
    events = [r for r in rows if r["kind"] == "E"]
    name = path.replace("\\", "/").split("/")[-1]
    print(f"\n=== {name}")

    session = next((r["detail"] for r in events if r["event"] == "SESSION"), None)
    if session:
        print("build:", session[:160] + ("..." if len(session) > 160 else ""))
    else:
        print("build: (old file, no SESSION row)")

    alive = len(samples)
    tiers = Counter(r["tier"] for r in samples)
    print(f"alive on moons: {alive} s over {len({r['day'] for r in samples})} days | "
          + " ".join(f"{t} {pct(tiers[t], alive)}" for t in TIERS))

    where = Counter()
    for r in samples:
        place = "ship" if r["in_ship"] == "1" else "inside" if r["inside"] == "1" else "outside"
        where[place + (" +team" if r["near_teammate"] == "1" else " alone")] += 1
    print("where:", ", ".join(f"{k} {pct(v, alive)}" for k, v in sorted(where.items())))

    ev = Counter(r["event"] for r in events)
    # Armed symptoms fire later with "(armed N s before)"; they count as natural (how they were armed is in SYMPTOM_ARMED).
    def is_forced(detail):
        return "(" in detail and "(armed " not in detail and "(chain from " not in detail
    natural = Counter(r["detail"].split(" (")[0] for r in events if r["event"] == "SYMPTOM" and not is_forced(r["detail"]))
    chained = Counter(r["detail"].split(" (")[0] for r in events if r["event"] == "SYMPTOM" and "(chain from " in r["detail"])
    if chained:
        print("  of which chained follow-ups:", dict(chained))
    for name in ("MOOD", "RELIEF", "BOUNCE", "RELAX", "ECHO"):
        rows_ = [r["detail"] for r in events if r["event"] == name]
        if rows_:
            kinds = Counter(re.split(r"[ :]", d)[0] for d in rows_)
            print(f"  {name.lower()}: {len(rows_)} {dict(kinds)}")
    chain_rows = [r["detail"] for r in events if r["event"] == "CHAIN"]
    if chain_rows:
        print(f"  chains: scheduled {sum(1 for c in chain_rows if c.endswith('scheduled'))}, played {sum(1 for c in chain_rows if c.endswith('played'))}, "
              f"didn't {sum(1 for c in chain_rows if 'didn' in c)}")
    forced = Counter(r["detail"].split(" (")[0] for r in events if r["event"] == "SYMPTOM" and is_forced(r["detail"]))
    print("symptoms natural:", dict(natural) or "none", "| forced (debug/F8):", dict(forced) or "none")
    rejected = Counter(r["detail"].split(" turned")[0] for r in events if r["event"] == "SYMPTOM_REJECTED")
    failed = Counter(r["detail"] for r in events if r["event"] == "SYMPTOM_FAILED")
    print(f"rolls: rejected {sum(rejected.values())} {dict(rejected)}, nothing eligible {ev['ROLL_NOTHING_ELIGIBLE']}")
    for reason, n in failed.most_common(6):
        print(f"  failed x{n}: {reason}")
    summarise_rolls(events)
    summarise_eligibility(events)

    sounds = [r["detail"] for r in events if r["event"] == "PHANTOM_SOUND"]
    monsters = Counter(re.split(r" x\d", s)[0] for s in sounds)
    if sounds:
        print("phantom sounds:", dict(monsters))
    lasted = [float(r["value"]) for r in events if r["event"] == "PHANTOM_SOUND_END"]
    if lasted:
        print(f"  durations: min {min(lasted):.1f}s, median {sorted(lasted)[len(lasted) // 2]:.1f}s, max {max(lasted):.1f}s")
    flickers = [float(r["value"]) for r in events if r["event"] == "FLICKER"]
    if flickers:
        print(f"flicker light distances: {', '.join(f'{d:.1f}' for d in flickers)}")
        how = Counter("standing in" if "standing in" in r["detail"] else "looking at"
                      for r in events if r["event"] == "FLICKER")
        print(f"  fired by: {dict(how)}")

    drops = defaultdict(float)
    for r in events:
        m = re.search(r"sanity -([\d.]+)", r["detail"])
        if m:
            drops[r["event"]] += float(m.group(1))
    if drops:
        print("instant drops:", ", ".join(f"{k} -{v:.0f}" for k, v in sorted(drops.items())))

    deaths = [r["detail"] for r in events if r["event"] == "DIED"]
    print(f"deaths: {len(deaths)} {dict(Counter(deaths))}" if deaths else "deaths: 0")

    steps = [r["detail"] for r in events if r["event"] == "PHANTOM_STEPS"]
    if steps:
        modes = Counter(s.split(" ")[0] for s in steps)
        ends = [r["detail"] for r in events if r["event"] == "PHANTOM_STEPS_END"]
        played = [int(float(r["value"])) for r in events if r["event"] == "PHANTOM_STEPS_END"]
        endings = Counter(re.sub(r" after [\d.]+s$", "", e.split(" ended ", 1)[1]) if " ended " in e else e for e in ends)
        print(f"phantom steps: {len(steps)} {dict(modes)}, steps heard per episode {dict(sorted(Counter(played).items()))}, "
              f"ended: {dict(endings)}")
    walkie = [r["detail"] for r in events if r["event"] == "PHANTOM_WALKIE"]
    if walkie:
        kinds = Counter(w.split(" implied sender ")[0].split(" ")[0] for w in walkie)
        ends = Counter(re.sub(r" after [\d.]+s$", "", r["detail"]) for r in events if r["event"] == "PHANTOM_WALKIE_END")
        print(f"phantom walkie: {len(walkie)} {dict(kinds)}, ended: {dict(ends)}")
    hazards = [r["detail"] for r in events if r["event"] == "PHANTOM_HAZARD"]
    if hazards:
        kinds = Counter(h.split(" ")[0] for h in hazards)
        print(f"phantom hazards: {len(hazards)} {dict(kinds)}")
    presences = [r["detail"] for r in events if r["event"] == "PRESENCE"]
    if presences:
        modes = Counter(m.group(1) if (m := re.search(r"\(([^/)]+)", p)) else p.split(" ")[0] for p in presences)
        p_events = [r["detail"] for r in events if r["event"] == "PRESENCE_EVENT"]
        p_ends = [r for r in events if r["event"] == "PRESENCE_END"]
        durs = sorted(float(r["value"]) for r in p_ends if r.get("value") not in (None, ""))
        end_reasons = Counter(r["detail"].split(" after ", 1)[0] for r in p_ends)
        cues = Counter()
        for pe in p_events:
            if pe.startswith("retreating on turn") or pe == "you turned toward it":
                cues["turn_retreat"] += 1
            elif pe == "one step too late":
                cues["late_step"] += 1
            elif pe in ("facility door cue", "entrance door cue", "vent crawl cue", "steam valve cue", "local light flickered", "lights flickered as it passed"):
                cues["env"] += 1
            elif pe.startswith("climax:") or pe.startswith("set piece:"):
                cues["climax"] += 1
        dur_txt = f", median {durs[len(durs) // 2]:.1f}s" if durs else ""
        print(f"presence: {len(presences)} {dict(modes)}{dur_txt}, cues={dict(cues)}, ended: {dict(end_reasons)}")

    armed = [r["detail"] for r in events if r["event"] == "SYMPTOM_ARMED"]
    if armed:
        fired = [r["detail"] for r in events if r["event"] == "SYMPTOM" and "(armed " in r["detail"]]
        dropped = [r["detail"] for r in events if r["event"] == "SYMPTOM_DROPPED"]
        waits = [float(re.search(r"\(armed (\d+) s before\)", f).group(1)) for f in fired if re.search(r"\(armed (\d+) s before\)", f)]
        print(f"armed symptoms: armed {dict(Counter(a.split(':')[0] for a in armed))}, "
              f"fired {dict(Counter(f.split(' (armed')[0] for f in fired))}, "
              f"dropped {dict(Counter(d.split(': ', 1)[1] if ': ' in d else d for d in dropped))}"
              + (f", wait median {sorted(waits)[len(waits) // 2]:.0f}s max {max(waits):.0f}s" if waits else ""))
    for name, label in (("FAKE_DOOR", "locked door"), ("VANISH", "vanishing item"), ("LOST_TIME", "lost time"), ("FAKE_SHIP_WARNING", "fake ship warning")):
        shown = [r["detail"] for r in events if r["event"] == name]
        if shown:
            ends = Counter(re.sub(r" after [\d.]+s$", "", r["detail"]) for r in events if r["event"] == name + "_END")
            print(f"{label}: {len(shown)}, ended: {dict(ends)}")
            for d in shown[:6]:
                print(f"  {d}")

    # Reactions: what the player did right after a symptom (needs the speed/sprint columns; older files lack them).
    replies = [r["detail"] for r in events if r["event"] == "PHANTOM_WALKIE_REPLY"]
    if walkie or replies:
        print(f"  walkie answered after a phantom transmission: {len(replies)} of {len(walkie)}"
              + (f" ({'; '.join(replies[:4])})" if replies else ""))
    after = [r["detail"] for r in events if r["event"] == "FAKE_DOOR_AFTER"]
    if after:
        print(f"  opened the 'locked' door again within a minute: {len(after)} ({'; '.join(after[:4])})")
    errors = [r["detail"] for r in events if r["event"] == "SANITY_ERROR"]
    if errors:
        print(f"ERRORS inside Sanity ({len(errors)}): " + " | ".join(errors[:5]))
    if samples and "speed" in samples[0]:
        timed = sorted(((float(r["t"]), r) for r in samples if r.get("speed") not in (None, "")), key=lambda x: x[0])
        times = [t for t, _ in timed]
        import bisect
        reactions = defaultdict(list)
        for r in events:
            if r["event"] != "SYMPTOM":
                continue
            t = float(r["t"])
            i = bisect.bisect_left(times, t)
            before = [float(x["speed"]) for _, x in timed[max(0, i - 5):i]]
            later = [x for _, x in timed[i:i + 5]]
            if before and later:
                reactions[r["detail"].split(" (")[0]].append((
                    sum(before) / len(before), sum(float(x["speed"]) for x in later) / len(later),
                    any(x.get("sprint") == "1" for x in later)))
        if reactions:
            print("reactions (speed 5 s before -> 5 s after, share sprinting after):")
            for key, items in sorted(reactions.items()):
                b = sum(i[0] for i in items) / len(items)
                a = sum(i[1] for i in items) / len(items)
                sp = sum(1 for i in items if i[2]) / len(items)
                print(f"  {key}: {len(items)}x  {b:.1f} -> {a:.1f} m/s, sprinting after {sp * 100:.0f}%")
    for r in events:
        if r["event"] == "DAY_LENGTH":
            print(f"  day {r['day']} {r['moon']}: {r['detail']}")
    for r in events:
        if r["event"] == "DAY_END":
            m = re.search(r"fps=(\d+) fps_min=(\d+)", r["detail"])
            if m:
                print(f"  day {r['day']} {r['moon']}: fps avg {m.group(1)}, slowest second {m.group(2)}")

    hits = [r for r in events if r["event"] == "PHANTOM_HIT"]
    if hits:
        # 0.0.3 on: one hit, "as <monster> hit <damage>"; older logs: "x<count> hits ...".
        kinds = Counter()
        for r in hits:
            m = re.match(r"as (.+?) hit (\d+)", r["detail"])
            kinds[f"{m.group(1)} {m.group(2)}" if m else f"old: {int(float(r['value']))} hits"] += 1
        print(f"phantom hits: {len(hits)}, as {dict(kinds.most_common(10))}, "
              f"ended: {dict(Counter(r['detail'] for r in events if r['event'] == 'PHANTOM_HIT_END'))}")
        healed = [r for r in events if r["event"] == "PHANTOM_HIT_HEALED"]
        print(f"  crept back fully: {len(healed)} (the rest cleared by death, leaving or the day ending)")

    loot = [r for r in events if r["event"] == "LOOT_RECOVERY"]
    if loot:
        roles = Counter(re.search(r"\((finder\+hauler|finder|hauler)\)", r["detail"]).group(1) if "(" in r["detail"] else "none" for r in loot)
        gained = sum(float(r["value"]) for r in loot)
        print(f"loot recovery: {len(loot)} payouts, +{gained:.1f} sanity, roles {dict(roles)}")

    deposits = [int(float(r["value"])) for r in events if r["event"] == "DEPOSIT"]
    team = [int(float(r["value"])) for r in events if r["event"] == "DEPOSIT_TEAMMATE"]
    if deposits or team:
        print(f"loot brought to ship: you {len(deposits)} items worth {sum(deposits)}, teammates seen {len(team)} worth {sum(team)}")
    for r in events:
        if r["event"] == "SCRAP_SYNC":
            print(f"  day {r['day']} {r['moon']}: scrap values arrived: {r['detail']}")
        elif r["event"] == "LEVEL_SCRAP":
            print(f"  day {r['day']} {r['moon']}: {r['detail']}")
    queued = [r for r in events if r["event"] == "LOOT_QUEUED"]
    if queued:
        print(f"  loot let go before the day's loot was counted (paid once counted): {len(queued)}")

    for r in events:
        if r["event"] == "DAY_START" and " lights " in r["detail"]:
            m = re.search(r"interior (\S+) players (\d+) lobby x([\d.]+) lights (\S+)", r["detail"])
            if m:
                print(f"  day {r['day']} {r['moon']}: interior {m.group(1)}, players {m.group(2)} (drain x{m.group(3)}), "
                      f"flickerable lights/animators {m.group(4)}")

    if show_days:
        print(f"  {'day':>3} {'moon':18} {'weather':12} {'alive':>5} {'min':>5}  calm/uneasy/dist/break   symptoms deaths  loot")
        by_day = defaultdict(list)
        for r in samples:
            by_day[(int(r["day"]), r["moon"])].append(r)
        for (d, moon), rs in sorted(by_day.items()):
            c = Counter(r["tier"] for r in rs)
            low = min(float(r["sanity"]) for r in rs)
            sym = sum(1 for r in events if r["event"] == "SYMPTOM" and r["day"] == str(d))
            died = sum(1 for r in events if r["event"] == "DIED" and r["day"] == str(d))
            weather = rs[0].get("weather", "") or ""
            loot_gain = sum(float(r["value"]) for r in events if r["event"] == "LOOT_RECOVERY" and r["day"] == str(d))
            print(f"  {d:>3} {moon[:18]:18} {weather[:12]:12} {len(rs):>5} {low:5.1f}  "
                  + "/".join(pct(c[t], len(rs)) for t in TIERS) + f"   {sym:>8} {died:>6}  +{loot_gain:.1f}")


# ---- Reactions (real vs control), profiles, opportunities, projections ----

FEATURES = [  # (key, label, only among probes where ...)
    ("turned", "turned toward the source", "dir"),
    ("looked", "looked around / flinched (1.5 s)", "looked"),
    ("away", "moved away from it", "dir"),
    ("toward", "moved toward it", "dir"),
    ("stopped", "stopped (was moving 2+ m/s)", "moving"),
    ("sprinted", "started sprinting", None),
    ("scan", "scanned", None),
    ("use", "pressed use", None),
    ("walkie", "pressed their walkie (carrying one)", "walkie"),
]


def kv(detail):
    return dict(part.split("=", 1) for part in detail.split() if "=" in part)


def wilson(k, n, z=1.96):
    if n == 0:
        return 0.0, 0.0, 0.0
    p = k / n
    d = 1 + z * z / n
    c = (p + z * z / (2 * n)) / d
    h = z * math.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / d
    return p, max(0.0, c - h), min(1.0, c + h)


def newcombe(k1, n1, k2, n2):
    """Difference of two proportions with Newcombe's hybrid score interval (good at small n)."""
    p1, l1, u1 = wilson(k1, n1)
    p2, l2, u2 = wilson(k2, n2)
    d = p1 - p2
    return d, d - math.sqrt((p1 - l1) ** 2 + (u2 - p2) ** 2), d + math.sqrt((u1 - p1) ** 2 + (p2 - l2) ** 2)


def applies(probe, only):
    if only == "dir":
        return probe.get("dir") == "1"
    if only == "looked":
        return "looked" in probe
    if only == "moving":
        return float(probe.get("v_b", 0)) >= 2.0
    if only == "walkie":
        return probe.get("has_walkie") == "1"
    return True


def summarise_reactions(all_events):
    probes = [kv(r["detail"]) for r in all_events if r["event"] == "REACTION"]
    if not probes:
        return
    clean = [p for p in probes if p.get("confound") == "none"]
    controls = [p for p in clean if p.get("kind") == "control"]
    print(f"\n=== reactions: {len(probes)} probes, {len(clean)} unconfounded, {len(controls)} controls")
    print("    lift = rate after the symptom - rate at random control moments (same detector), 95% interval;")
    print("    controls are re-weighted to each symptom's mix of place and moving (standardised). * = interval excludes 0.")
    conf = Counter(p.get("confound") for p in probes if p.get("confound") != "none")
    if conf:
        print("    left out as confounded:", dict(conf))
    by_name = defaultdict(list)
    for p in clean:
        if p.get("kind") == "real":
            by_name[p.get("name")].append(p)
    for name, reals in sorted(by_name.items(), key=lambda x: -len(x[1])):
        lines = []
        for key, label, only in FEATURES:
            r = [p for p in reals if applies(p, only)]
            c = [p for p in controls if applies(p, only)]
            if len(r) < 3 or len(c) < 5:
                continue
            k1 = sum(1 for p in r if p.get(key) == "1")
            # standardise the control rate to this symptom's strata (place x moving)
            strata = Counter((p.get("place"), p.get("moving")) for p in r)
            rate_c, weight = 0.0, 0
            for stratum, count in strata.items():
                cs = [p for p in c if (p.get("place"), p.get("moving")) == stratum]
                if cs:
                    rate_c += count * sum(1 for p in cs if p.get(key) == "1") / len(cs)
                    weight += count
            rate_c = rate_c / weight if weight else sum(1 for p in c if p.get(key) == "1") / len(c)
            k2 = round(rate_c * len(c))
            d, lo, hi = newcombe(k1, len(r), k2, len(c))
            star = "*" if lo > 0 or hi < 0 else " "
            lines.append(f"      {label:38} {100 * k1 / len(r):4.0f}% vs {100 * rate_c:4.0f}%  lift {100 * d:+4.0f} [{100 * lo:+.0f}, {100 * hi:+.0f}]{star} (n {len(r)}/{len(c)})")
        yaw = [float(p["yaw_a"]) - float(p["yaw_b"]) for p in reals if "yaw_a" in p]
        yaw_c = [float(p["yaw_a"]) - float(p["yaw_b"]) for p in controls if "yaw_a" in p]
        if len(yaw) >= 3 and len(yaw_c) >= 5:
            m1, m2 = statistics.mean(yaw), statistics.mean(yaw_c)
            se = math.sqrt(statistics.pvariance(yaw) / len(yaw) + statistics.pvariance(yaw_c) / len(yaw_c))
            lines.append(f"      {'head turning (deg/s, after - before)':38} {m1:+5.0f} vs {m2:+5.0f}  diff {m1 - m2:+.0f} [{m1 - m2 - 1.96 * se:+.0f}, {m1 - m2 + 1.96 * se:+.0f}]")
        print(f"  {name}: {len(reals)} probes")
        for line in lines:
            print(line)


def summarise_profiles(all_events):
    rows = [(r["moon"], kv(r["detail"])) for r in all_events if r["event"] == "DAY_PROFILE"]
    if not rows:
        return
    print(f"\n=== player profiles ({len(rows)} player-days; medians)")
    keys = ["alive", "inside", "outside", "ship", "alone_inside", "alone_outside", "speed", "still", "sprint", "turn_inside",
            "turn_outside", "scans_min", "use_min", "walkie_min", "walkie_carried", "light_inside", "trips", "trip_median", "left_at"]
    out = []
    for key in keys:
        vals = [float(d[key].rstrip("s")) for _, d in rows if key in d]
        if vals:
            out.append(f"{key} {statistics.median(vals):g}")
    print("  " + ", ".join(out))


ARMED = {  # opportunity kind -> (symptom, lowest tier index, wait in minutes)
    "door": ("Locked door", 2, 6.0),
    "item": ("Vanishing item", 2, 5.0),
    "light": ("Flicker (armed)", 1, 2.0),
    "exit": ("Lost time", 1, 999.0),
}


def summarise_opportunities(all_events, all_samples):
    rows = [(r["_file"], r["day"], r["detail"]) for r in all_events if r["event"] == "DAY_OPPORTUNITIES"]
    if not rows:
        return
    minutes_by_tier = defaultdict(lambda: [0.0] * 4)
    for r in all_samples:
        minutes_by_tier[(r["_file"], r["day"])][TIERS.index(r["tier"]) if r["tier"] in TIERS else 0] += 1 / 60
    totals = {k: [0] * 4 for k in ARMED}
    minutes = [0.0] * 4
    doors = Counter()
    for f, d, detail in rows:
        m = re.search(r"by tier C/U/D/B: door (\S+) item (\S+) light (\S+) exit (\S+)", detail)
        if not m:
            continue
        for kind, field in zip(("door", "item", "light", "exit"), m.groups()):
            for i, n in enumerate(field.split("/")):
                totals[kind][i] += int(n)
        for i in range(4):
            minutes[i] += minutes_by_tier[(f, d)][i]
        dm = re.search(r"doors(.*?)\|", detail)
        if dm:
            for part in dm.group(1).split():
                k, _, v = part.partition("=")
                doors[k] += int(v)
    print(f"\n=== opportunities: how often each armed symptom's moment came up (armed or not), {len(rows)} player-days")
    if doors:
        print("  door hovers:", dict(doors))
    for kind, (name, low, wait) in ARMED.items():
        n = sum(totals[kind][low:])
        mins = sum(minutes[low:])
        if mins <= 0:
            continue
        rate = n / mins
        p = 1 - math.exp(-rate * wait) if wait < 900 else 1 - math.exp(-rate * 30)
        print(f"  {name:18} {n:4} moments in {mins:5.1f} min at its tiers = {rate:.2f}/min"
              f" -> projected chance it fires before its {'wait' if wait < 900 else 'day'} ends once armed: {100 * p:.0f}%")


def _fmt_q(vals, unit=""):
    qs = quantiles(vals)
    if qs[0] is None:
        return "-"
    return "/".join(f"{v:g}" for v in qs) + unit


def _tier_pcts(group):
    total = Counter()
    for p in group:
        for tier in ("calm", "uneasy", "disturbed", "breaking"):
            total[tier] += get(p, "tiers_s", tier)
    whole = sum(total.values())
    if whole <= 0:
        return None
    return [100 * total[t] / whole for t in ("calm", "uneasy", "disturbed", "breaking")]


def _tier_split(group):
    pcts = _tier_pcts(group)
    return "/".join(f"{v:.0f}" for v in pcts) if pcts else "0/0/0/0"


def _player_role(p):
    alive = get(p, "alive_s")
    death = get(p, "death", default="none")
    if alive < 120 and death not in ("none", "", None):
        return "early_death"
    ts = get(p, "time_s", default=None)
    if not isinstance(ts, dict) or alive <= 0:
        return "loot_runner"
    ship_s = ts.get("ship", 0)
    inside_s = ts.get("inside_alone", 0) + ts.get("inside_company", 0)
    if ship_s >= 0.5 * alive:
        return "ship_duty"
    if inside_s >= 0.5 * alive:
        return "deep_explorer"
    return "loot_runner"


def _collect_red_flags(packets, clean_steady):
    flags = []
    errors = Counter()
    for p in packets:
        errors.update(get(p, "errors", default={}) or {})
    if sum(errors.values()) > 0:
        flags.append(f"errors={sum(errors.values())} {dict(errors.most_common(4))}")

    qa_counts = Counter()
    max_hitch = 0.0
    for p in packets:
        qa = get(p, "qa", default=None)
        if isinstance(qa, dict):
            for k in ("ghost", "stuck", "contract", "leak"):
                qa_counts[k] += qa.get(k, 0)
            max_hitch = max(max_hitch, qa.get("hitch_ms", 0) or 0)
            if qa.get("anoms"):
                qa_counts["anoms"] += len(qa["anoms"])
    if sum(qa_counts.values()) > 0:
        flags.append(f"qa_anoms={dict(qa_counts)}")
    if max_hitch > 25:
        flags.append(f"hitch_ms={max_hitch:.1f}")

    pacings = [get(p, "pacing", default=None) for p in clean_steady]
    pacings = [x for x in pacings if isinstance(x, dict)]
    if pacings:
        n_rolls = sum(x.get("rolls", 0) for x in pacings)
        lam = sum(x.get("lambda_roll", 0) for x in pacings)
        if lam > 0:
            z = (n_rolls - lam) / math.sqrt(max(1.0, lam))
            if abs(z) > 2.5:
                flags.append(f"lambda_roll z={z:+.2f} (rolls={n_rolls}, exp={lam:.1f})")

    sym_tot = defaultdict(Counter)
    for p in clean_steady:
        for k, v in (get(p, "symptoms", default={}) or {}).items():
            sym_tot[k].update(v)
    for k, v in sorted(sym_tot.items()):
        pl, fl, dr, hl = v["played"], v["failed"], v["dropped"], v["held"]
        if pl + fl >= 5 and fl / (pl + fl) > 0.15:
            flags.append(f"{k} fail={100 * fl / (pl + fl):.0f}% ({fl}/{pl + fl})")
        if hl >= 5 and dr / hl > 0.40:
            flags.append(f"{k} drop/held={100 * dr / hl:.0f}% ({dr}/{hl})")

    clean_2m = [p for p in clean_steady if get(p, "alive_s") >= 120]
    pcts = _tier_pcts(clean_2m)
    if pcts:
        if pcts[3] > 35:
            flags.append(f"Breaking={pcts[3]:.1f}% (>35% on clean >=120s)")
        if pcts[0] > 75:
            flags.append(f"Calm={pcts[0]:.1f}% (>75% on clean >=120s)")

    hm = sum(1 for p in packets if get(p, "spectate", "host_mismatch", default=False))
    if hm > 0:
        flags.append(f"spectate.host_mismatch={hm}")

    cat_seen = sum(m.get("count", 0) for p in packets for m in (get(p, "monsters", default=[]) or []) if m.get("cat") is True)
    cat_tot = sum(m.get("count", 0) for p in packets for m in (get(p, "monsters", default=[]) or []) if "cat" in m)
    if cat_tot > 0 and (cat_tot - cat_seen) / cat_tot > 0.20:
        flags.append(f"uncataloged_monsters={100 * (cat_tot - cat_seen) / cat_tot:.0f}% ({cat_tot - cat_seen}/{cat_tot})")

    zero_lights = sum(1 for p in packets if isinstance(get(p, "env", default=None), dict) and get(p, "env", "interior_lights", default=-1) == 0)
    if zero_lights > 0:
        flags.append(f"interior_lights=0 on {zero_lights} days")

    return flags


def summarise_stats(paths, per_moon):
    """The anonymous stats export: pooled numbers over every player-day. The meter and director numbers (tier split,
    symptom rates, lost time) use only default-settings days the debug menu didn't touch ("clean steady")."""
    packets, notes = load_stats(paths)
    print(f"=== anonymous stats: {notes}")
    if not packets:
        return
    steady_raw = [p for p in packets if not meter_touched(p)]
    clean_steady = [p for p in steady_raw if is_default_settings(p)]
    non_default = [p for p in steady_raw if not is_default_settings(p)]
    n_sessions = len({p.get("session") for p in packets})
    n_clean_sessions = len({p.get("session") for p in clean_steady})

    flags = _collect_red_flags(packets, clean_steady)
    print("[RED FLAGS]", " | ".join(flags) if flags else "none")

    tooled = Counter(tool for p in packets for tool in test_tools(p))
    if tooled:
        print(f"kept, with a test tool installed (odd values may come from it: day_length -1, no monsters): {dict(tooled)}")

    def count(key):
        return Counter(str(get(p, *key.split("."), default="unknown")) for p in packets)

    alive = sum(get(p, "alive_s") for p in packets)
    print(f"alive on moons: {alive / 3600:.1f} h | sessions {n_sessions} | versions {dict(count('mod').most_common(5))}")
    print(f"players at start {dict(sorted(count('players').items()))} | role {dict(count('role'))} | ended {dict(count('ended'))}")
    print(f"day length {dict(Counter(round(get(p, 'day_length', default=-1), 1) for p in packets).most_common(6))}")
    alive_vals = [get(p, "alive_s") for p in packets]
    min_san_vals = [get(p, "min_sanity", default=100) for p in clean_steady]
    print(f"alive_s p10/p25/p50/p75/p90: {_fmt_q(alive_vals, 's')} | <120s: {sum(a < 120 for a in alive_vals)} | min_sanity p10..p90: {_fmt_q(min_san_vals)}")

    clean_short = [p for p in clean_steady if get(p, "alive_s") < 120]
    clean_2m = [p for p in clean_steady if get(p, "alive_s") >= 120]
    sess_groups = defaultdict(list)
    for p in clean_2m:
        sess_groups[p.get("session")].append(p)
    sess_pcts = [x for x in (_tier_pcts(g) for g in sess_groups.values()) if x is not None]
    sess_split = "/".join(f"{sum(x[i] for x in sess_pcts) / len(sess_pcts):.0f}" for i in range(4)) if sess_pcts else "-"

    print(f"tier split (calm/uneasy/disturbed/breaking %, {len(clean_steady)} clean steady days across {n_clean_sessions} sessions):"
          f" all {_tier_split(clean_steady)} | >=120s ({len(clean_2m)}d) {_tier_split(clean_2m)} (sess-weighted {sess_split})"
          + (f" | <120s ({len(clean_short)}d) {_tier_split(clean_short)}" if clean_short else ""))
    by_players = defaultdict(list)
    for p in clean_2m:
        by_players[get(p, "players")].append(p)
    for n in sorted(by_players):
        print(f"  {n} players (>=120s, {len(by_players[n])} days): {_tier_split(by_players[n])}")

    if any(isinstance(get(p, "time_s", default=None), dict) for p in clean_steady):
        by_prole = defaultdict(list)
        for p in clean_steady:
            by_prole[_player_role(p)].append(p)
        print("player-role stratification (clean steady):")
        for rk in ("ship_duty", "loot_runner", "deep_explorer", "early_death"):
            grp = by_prole.get(rk, [])
            if not grp:
                continue
            ah = sum(get(p, "alive_s") for p in grp) / 3600 or 1e-9
            pl = sum(v.get("played", 0) for p in grp for v in (get(p, "symptoms", default={}) or {}).values())
            print(f"  {rk:14} {len(grp):3d}d ({ah:4.1f}h) tiers {_tier_split(grp):11} plays {pl / ah:4.1f}/h")

    if non_default:
        print(f"non-default settings (isolated from clean steady, {len(non_default)} days):")
        by_launch = defaultdict(list)
        for p in non_default:
            by_launch[p.get("session")].append(p)
        for sid, grp in sorted(by_launch.items()):
            st = get(grp[0], "settings", default={})
            ah = sum(get(p, "alive_s") for p in grp) / 3600 or 1e-9
            pl = sum(v.get("played", 0) for p in grp for v in (get(p, "symptoms", default={}) or {}).values())
            print(f"  session {str(sid)[:8]} ({len(grp)}d, {ah:.1f}h): tiers {_tier_split(grp)} plays {pl / ah:.1f}/h settings={st}")

    moons = Counter(get(p, "moon", "name", default="unknown") for p in packets)
    print("moons (days):", dict(moons.most_common(12)))
    if per_moon:
        for moon, _ in moons.most_common(12):
            print(f"  {moon}: {_tier_split([p for p in clean_steady if get(p, 'moon', 'name', default='unknown') == moon])}")
    modded = Counter(f"{get(p, kind, 'name', default='?')} [{get(p, kind, 'source', default='?')}]"
                     for p in packets for kind in ("moon", "interior") if not get(p, kind, "vanilla", default=True))
    if modded:
        print("modded moons/interiors (days):", dict(modded.most_common(10)))

    hours = sum(get(p, "alive_s") for p in clean_steady) / 3600 or 1
    print("symptoms, clean steady days (played/h | played held dropped failed [elig conv%] [by place] | played by tier):")
    totals = defaultdict(Counter)
    for p in clean_steady:
        for key, n in get(p, "symptoms", default={}).items():
            totals[key].update(n)
    for key, n in sorted(totals.items(), key=lambda kv: -kv[1]["played"]):
        elig = n.get("elig", 0)
        elig_s = f" elig {elig} ({pct(n['played'], elig)})" if elig else ""
        places = (f" [I {n['played_inside']} O {n['played_outside']} S {n['played_ship']}]"
                  if n.get("played_inside") or n.get("played_outside") or n.get("played_ship") else "")
        print(f"  {key:15} {n['played'] / hours:5.1f}/h | {n['played']} {n['held']} {n['dropped']} {n['failed']}{elig_s}{places}"
              f" | U {n['played_uneasy']} D {n['played_disturbed']} B {n['played_breaking']}")

    print("reactions (share of unconfounded probes; control = random quiet moments):")
    react = defaultdict(Counter)
    looked_probes = Counter()
    for p in packets:
        for key, n in get(p, "reactions", default={}).items():
            react[key].update(n)
            if "looked_around" in n:
                looked_probes[key] += n.get("probes", 0)
    has_looked = bool(looked_probes)

    def share(n, field, base="probes"):
        return f"{100 * n[field] / n[base]:.0f}%" if n[base] else "-"
    for key, n in sorted(react.items(), key=lambda kv: -kv[1]["probes"]):
        if key.startswith("placebo_") or key.startswith("twin_"):
            continue
        looked = f" looked {pct(n['looked_around'], looked_probes[key]):>4}" if has_looked else ""
        print(f"  {key:15} n={n['probes']:4} turned {share(n, 'turned', 'directional'):>4}{looked} stopped {share(n, 'stopped'):>4}"
              f" sprinted {share(n, 'sprinted'):>4} scanned {share(n, 'scanned'):>4}")
    if any(k == "control" or k.startswith("control_") for k in react):
        print("  (compare each line with the matching control line: the difference is the symptom's effect)")
    twins = [(k, v) for k, v in sorted(react.items(), key=lambda kv: -kv[1]["probes"]) if k.startswith("twin_") and v.get("probes", 0) > 0]
    if twins:
        print("VANILLA TWIN BASELINES (real vanilla events vs controls):")
        for key, n in twins:
            looked = f" looked {pct(n['looked_around'], looked_probes[key]):>4}" if has_looked else ""
            use_c = f" use {share(n, 'use'):>4}" if "use" in n else ""
            print(f"  {key:18} n={n['probes']:4} turned {share(n, 'turned', 'directional'):>4}{looked} stopped {share(n, 'stopped'):>4}"
                  f" sprinted {share(n, 'sprinted'):>4} scanned {share(n, 'scanned'):>4}{use_c}")

    sounds = [s for p in packets for s in get(p, "sounds", default=[])]
    if sounds:
        def turned_rate(group):
            judged = [s for s in group if s.get("turned", -1) >= 0]
            return f"{100 * sum(s['turned'] for s in judged) / len(judged):.0f}% of {len(judged)}" if judged else "-"
        sound_fields = ("monster", "ground", "place", "origin") if any("origin" in s for s in sounds) else ("monster", "ground", "place")
        for field in sound_fields:
            groups = defaultdict(list)
            for s in sounds:
                groups[s.get(field, "unknown")].append(s)
            print(f"phantom sounds by {field} (count, turned toward):",
                  ", ".join(f"{k} {len(v)} ({turned_rate(v)})" for k, v in sorted(groups.items(), key=lambda kv: -len(kv[1]))[:12]))

    fired = sum(1 for p in clean_steady if get(p, "lost_time", "fired", default=False))
    trips = sorted(get(p, "trips", "median_s") for p in packets if get(p, "trips", "count"))
    print(f"lost time fired on {fired} of {len(clean_steady)} clean steady days | median trip inside {trips[len(trips) // 2] if trips else 0} s")
    seen = Counter()
    cat_seen = 0
    cat_total = 0
    for p in packets:
        for m in get(p, "monsters", default=[]):
            cnt = m.get("count", 0)
            seen[f"{m.get('name')} [{m.get('source')}]"] += cnt
            if "cat" in m:
                cat_total += cnt
                if m.get("cat"):
                    cat_seen += cnt
    cat_note = f" | cataloged {100 * cat_seen / cat_total:.0f}% ({cat_seen}/{cat_total})" if cat_total else ""
    print("monsters on the moon (total spawned):", dict(seen.most_common(15)), cat_note)
    hits = Counter()
    for p in packets:
        for h in get(p, "phantom_hits", default=[]):
            hits[h.get("as")] += 1
    pulled = [get(p, "apparatus_pulled_s", default=-1) for p in packets]
    pulled = sorted(s for s in pulled if s is not None and s >= 0)
    print("phantom hits by what they imitated:", dict(hits.most_common(10)) or "none",
          f"| apparatus pulled on {len(pulled)} days" + (f" (median {pulled[len(pulled) // 2] // 60} min in)" if pulled else ""))
    errors = Counter()
    for p in packets:
        errors.update(get(p, "errors", default={}))
    fps = sorted(get(p, "fps", "avg") for p in packets)
    print("errors:", dict(errors) or "none", "| median fps", fps[len(fps) // 2])

    # Schema v4+ sections (printed only when present in any packet).
    if any("moving_n" in v or "rot_d_sum" in v or "yaw_d_sum" in v for v in react.values()):
        by_sess = defaultdict(lambda: defaultdict(Counter))
        for p in packets:
            sid = p.get("session")
            for rk, rv in (get(p, "reactions", default={}) or {}).items():
                by_sess[sid][rk].update(rv)
        global_ctrl = Counter()
        for ck in ("control", "control_inside", "control_outside", "control_ship"):
            global_ctrl.update(react[ck])
        global_ctrl_rot = (global_ctrl["rot_d_sum"] / global_ctrl["probes"]) if global_ctrl["probes"] and "rot_d_sum" in global_ctrl else None

        def sess_cons(sym_key):
            sw = sp = 0
            for sr in by_sess.values():
                sk = sr.get(sym_key)
                if not sk or not sk.get("probes"):
                    continue
                sw += 1
                sc = Counter()
                for ck in ("control", "control_inside", "control_outside", "control_ship"):
                    sc.update(sr.get(ck) or {})
                if global_ctrl_rot is not None and "rot_d_sum" in sk:
                    sv = sk["rot_d_sum"] / sk["probes"]
                    bv = (sc["rot_d_sum"] / sc["probes"]) if sc["probes"] and "rot_d_sum" in sc else global_ctrl_rot
                    if sv > bv:
                        sp += 1
                elif sk.get("directional", 0) > 0 and (sc.get("directional", 0) > 0 or global_ctrl.get("directional", 0) > 0):
                    sv = sk["turned"] / sk["directional"]
                    bv = (sc["turned"] / sc["directional"]) if sc.get("directional", 0) > 0 else (global_ctrl["turned"] / max(1, global_ctrl["directional"]))
                    if sv > bv:
                        sp += 1
                else:
                    sv = sk["looked_around"] / sk["probes"]
                    bv = (sc["looked_around"] / sc["probes"]) if sc["probes"] > 0 else (global_ctrl["looked_around"] / max(1, global_ctrl["probes"]))
                    if sv > bv:
                        sp += 1
            return f"{sp}/{sw}" if sw else "-"

        print("reactions extended (v4+ exact pooled averages / conditional denominators):")
        for key, n in sorted(react.items(), key=lambda kv: -kv[1]["probes"]):
            if key.startswith("placebo_") or not n.get("probes") or ("moving_n" not in n and "rot_d_sum" not in n and "yaw_d_sum" not in n):
                continue
            pr = n["probes"]
            stop_c = f"{100 * n['stopped'] / n['moving_n']:.0f}%({n['moving_n']})" if n.get("moving_n") else "-"
            spr_c = f"{100 * n['sprinted'] / n['not_spr_n']:.0f}%({n['not_spr_n']})" if n.get("not_spr_n") else "-"
            use_c = f"{100 * n.get('use', 0) / pr:.0f}%" if "use" in n else "-"
            rot_d = f"{n['rot_d_sum'] / pr:+.1f}" if "rot_d_sum" in n else "-"
            ang_d = f"{n['ang_d_sum'] / n['directional']:.1f}" if "ang_d_sum" in n and n.get("directional") else "-"
            ts = f"{n['turn_s_sum'] / n['turn_s_n']:.2f}s" if n.get("turn_s_n") else "-"
            sc_s = "" if key == "control" or key.startswith("control_") else f" sess={sess_cons(key)}"
            print(f"  {key:20} stop|mov {stop_c:>9} spr|!spr {spr_c:>9} use {use_c:>4} rot_d {rot_d:>6} ang_d {ang_d:>5} ts {ts}{sc_s}")

    gait_ctrl = defaultdict(Counter)
    for p in packets:
        for gk, gn in (get(p, "gait_ctrl", default={}) or {}).items():
            gait_ctrl[gk].update(gn)
    if gait_ctrl:
        print("gait controls (v4+ random control baselines by starting gait):")
        for gk in ("still", "walk", "sprint"):
            n = gait_ctrl.get(gk)
            if not n or not n.get("probes"):
                continue
            pr = n["probes"]
            dr = n.get("directional", 0)
            stop_c = f"{100 * n['stopped'] / n['moving_n']:.0f}%({n['moving_n']})" if n.get("moving_n") else "-"
            spr_c = f"{100 * n['sprinted'] / n['not_spr_n']:.0f}%({n['not_spr_n']})" if n.get("not_spr_n") else "-"
            turn_c = f"{100 * n['turned'] / dr:.0f}%" if dr else "-"
            look_c = f"{100 * n['looked_around'] / pr:.0f}%"
            use_c = f"{100 * n.get('use', 0) / pr:.0f}%" if "use" in n else "-"
            rot_d = f"{n['rot_d_sum'] / pr:+.1f}" if "rot_d_sum" in n else "-"
            ang_d = f"{n['ang_d_sum'] / dr:.1f}" if "ang_d_sum" in n and dr else "-"
            print(f"  {gk:8} n={pr:4} turn {turn_c:>4} look {look_c:>4} stop|mov {stop_c:>9} spr|!spr {spr_c:>9} use {use_c:>4} rot_d {rot_d:>6} ang_d {ang_d:>5}")

    events = [ev for p in clean_steady for ev in (get(p, "events", default=[]) or [])]
    if events:
        print("events by subtype (count | med dist | top outcomes | clean turn / look / stop / occ / ship_d / med turn_s):")
        groups = defaultdict(list)
        for ev in events:
            key = f"{ev.get('sym', '?')}:{ev.get('sub', '-')}" if ev.get("sub") else ev.get("sym", "?")
            groups[key].append(ev)
        for key, arr in sorted(groups.items(), key=lambda kv: -len(kv[1]))[:24]:
            dists = sorted(e["dist"] for e in arr if isinstance(e.get("dist"), (int, float)) and e["dist"] >= 0)
            dist_s = f"{dists[len(dists) // 2]:.1f}m" if dists else "-"
            outs = Counter(e["out"] for e in arr if e.get("out"))
            out_s = ", ".join(f"{o} {c}" for o, c in outs.most_common(3)) or "-"
            clean = [e["rx"] for e in arr if isinstance(e.get("rx"), dict) and e["rx"].get("clean")]
            t_dir = [r for r in clean if r.get("turn", -1) >= 0]
            t_yes = sum(1 for r in t_dir if r.get("turn") == 1)
            ts = sorted(r["turn_s"] for r in t_dir if r.get("turn") == 1 and isinstance(r.get("turn_s"), (int, float)) and r["turn_s"] >= 0)
            t_s = f"{100 * t_yes / len(t_dir):.0f}%({len(t_dir)})" if t_dir else "-"
            l_s = f"{100 * sum(r.get('look', 0) for r in clean) / len(clean):.0f}%" if clean else "-"
            st_s = f"{100 * sum(r.get('stop', 0) for r in clean) / len(clean):.0f}%" if clean else "-"
            occ_r = [r["occ"] for r in t_dir if "occ" in r]
            occ_s = f"{100 * sum(occ_r) / len(occ_r):.0f}%" if occ_r else "-"
            sd_r = sorted(r["ship_d"] for r in clean if isinstance(r.get("ship_d"), (int, float)))
            sd_s = f"{sd_r[len(sd_r) // 2]:+.1f}m" if sd_r else "-"
            ts_s = f"{ts[len(ts) // 2]:.2f}s" if ts else "-"
            print(f"  {key:26} n={len(arr):3} | d={dist_s:>6} | {out_s:24} | turn {t_s:>8} look {l_s:>4} stop {st_s:>4} occ {occ_s:>4} ship_d {sd_s:>6} ts {ts_s}")

    fails = Counter()
    for p in clean_steady:
        for fk, fv in (get(p, "fails", default={}) or {}).items():
            if isinstance(fv, dict):
                for rk, rv in fv.items():
                    fails[f"{fk}:{rk}"] += rv
            else:
                fails[fk] += fv
    if fails:
        print("top failure reasons:", dict(fails.most_common(10)))

    pacings = [get(p, "pacing", default=None) for p in clean_steady]
    pacings = [x for x in pacings if isinstance(x, dict)]
    if pacings:
        fp = [x["first_play_s"] for x in pacings if isinstance(x.get("first_play_s"), (int, float)) and x["first_play_s"] >= 0]
        mq = [x.get("max_quiet_s", 0) for x in pacings if isinstance(x.get("max_quiet_s"), (int, float))]
        rolls = sum(x.get("rolls", 0) for x in pacings)
        empty = sum(x.get("empty_rolls", 0) for x in pacings)
        f_rolls = sum(x.get("failed_rolls", 0) for x in pacings)
        relax = sum(x.get("relax_s", 0) for x in pacings)
        peaks = sum(x.get("peaks", 0) for x in pacings)
        lam = sum(x.get("lambda_roll", 0) for x in pacings)
        lam_s = f" exp={lam:.1f} z={(rolls - lam) / math.sqrt(max(1.0, lam)):+.2f}" if lam > 0 else ""
        print(f"pacing: first_play p10..p90 {_fmt_q(fp, 's')} | max_quiet p10..p90 {_fmt_q(mq, 's')}"
              f" | relax {relax}s | rolls {rolls}{lam_s} (empty {empty}, failed {f_rolls}) | peaks {peaks}")

    opp_tot = defaultdict(lambda: {"n": 0, "sp": 0.0, "st": 0})
    for p in clean_steady:
        opp = get(p, "opp", default=None)
        if isinstance(opp, dict):
            for ok, ov in opp.items():
                if isinstance(ov, dict):
                    opp_tot[ok]["n"] += ov.get("n", 0)
                    opp_tot[ok]["sp"] += ov.get("sp", 0.0)
                    opp_tot[ok]["st"] += ov.get("st", 0)
    if opp_tot:
        parts = []
        for ok in ("lt", "vi", "ld"):
            if ok in opp_tot:
                ov = opp_tot[ok]
                st_s = f" st={ov['st']}" if ok == "ld" or ov["st"] > 0 else ""
                parts.append(f"{ok}: n={ov['n']} sp={ov['sp']:.2f}{st_s}")
        if parts:
            print("opportunities (v4+):", " | ".join(parts))

    bs_list = [get(p, "breaking_spells", default=None) for p in clean_steady]
    bs_list = [x for x in bs_list if isinstance(x, dict)]
    if bs_list:
        bs_n = sum(x.get("n", 0) for x in bs_list)
        bs_max = max((x.get("max_s", 0) for x in bs_list), default=0)
        ends = {k: sum(x.get(k, 0) for x in bs_list) for k in ("bounce", "ship", "relief", "death", "day")}
        print(f"breaking_spells: n={bs_n} max={bs_max:.1f}s | ends={ends}")

    specs = [get(p, "spectate", default=None) for p in packets]
    specs = [x for x in specs if isinstance(x, dict)]
    if specs:
        ws = sum(x.get("watched_s", 0) for x in specs)
        synced = sum(1 for x in specs if x.get("synced"))
        hm = sum(1 for x in specs if x.get("host_mismatch"))
        mp = sum(x.get("mismatch_peers", 0) for x in specs)
        rids = len({x.get("round_id") for x in specs if x.get("round_id")})
        sent = Counter()
        recv = Counter()
        for x in specs:
            sent.update(x.get("sent", {}) or {})
            recv.update(x.get("recv", {}) or {})
        extra_sp = (f" | host_mismatch={hm} mismatch_peers={mp} round_ids={rids}"
                    if hm or mp or rids else "")
        print(f"spectate: synced {synced}/{len(specs)} days | watched {ws / 60:.1f} min{extra_sp} | sent {sum(sent.values())} {dict(sent.most_common(6))} | recv {sum(recv.values())} {dict(recv.most_common(6))}")

    meters = [get(p, "meter", default=None) for p in clean_steady]
    meters = [x for x in meters if isinstance(x, dict)]
    if meters:
        keys = ("drain_inside", "drain_outside", "drain_night", "drain_fear", "drain_instant",
                "rec_ship", "rec_relief", "rec_bounce", "rec_loot", "loot_halved", "wasted_0")
        msum = {k: round(sum(x.get(k, 0) for x in meters), 1) for k in keys if any(k in x for x in meters)}
        print("meter totals (sanity points):", msum)

    qa_list = [get(p, "qa", default=None) for p in packets]
    qa_list = [x for x in qa_list if isinstance(x, dict)]
    if qa_list:
        qtot = {k: sum(x.get(k, 0) for x in qa_list) for k in ("ghost", "stuck", "contract", "leak")}
        hitches = [x.get("hitch_ms", 0) for x in qa_list if x.get("hitch_ms", 0) > 0]
        anoms = Counter(a for x in qa_list for a in (x.get("anoms") or []))
        print(f"qa: {qtot} | max_hitch={max(hitches) if hitches else 0:.1f}ms | anoms={dict(anoms.most_common(6)) or 'none'}")

    envs = [get(p, "env", default=None) for p in packets]
    envs = [x for x in envs if isinstance(x, dict)]
    if envs:
        plugs = [x.get("plugins", -1) for x in envs if (x.get("plugins", -1) or -1) >= 0]
        lights = [x.get("interior_lights", -1) for x in envs if (x.get("interior_lights", -1) or -1) >= 0]
        zero_l = sum(1 for l in lights if l == 0)
        print(f"env: plugins p10..p90 {_fmt_q(plugs)} | interior_lights med {quantiles(lights, (0.5,))[0]} (zero={zero_l}/{len(lights)})")

    paces = [get(p, "pace", default=None) for p in packets]
    paces = [x for x in paces if isinstance(x, dict)]
    if paces:
        ws = sorted(x["walk_mps"] for x in paces if isinstance(x.get("walk_mps"), (int, float)) and x["walk_mps"] > 0)
        ss = sorted(x["sprint_mps"] for x in paces if isinstance(x.get("sprint_mps"), (int, float)) and x["sprint_mps"] > 0)
        wk = sum(x.get("walkie_s", 0) for x in paces)
        print(f"pace: walk med {ws[len(ws) // 2] if ws else -1} m/s | sprint med {ss[len(ss) // 2] if ss else -1} m/s | powered walkie {wk / 60:.1f} min")


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("files", nargs="+")
    parser.add_argument("--days", action="store_true", help="local logs: per-day table for each file")
    parser.add_argument("--per-moon", action="store_true", help="stats export: tier split per moon")
    args = parser.parse_args()
    paths = sorted({p for pattern in args.files for p in glob.glob(pattern)})
    if not paths:
        raise SystemExit("No files matched.")
    stats_paths = [p for p in paths if is_stats_file(p)]
    if stats_paths:
        summarise_stats(stats_paths, args.per_moon)
        paths = [p for p in paths if p not in stats_paths]
        if not paths:
            return
    all_events, all_samples = [], []
    for path in paths:
        summarise(path, args.days)
        for r in load(path):
            r["_file"] = path
            if r["kind"] == "E":
                all_events.append(r)
            elif r["kind"] == "S" and r.get("dead") == "0":
                all_samples.append(r)
    # Across all files (reactions need pooled numbers to say anything).
    summarise_reactions(all_events)
    summarise_profiles(all_events)
    summarise_opportunities(all_events, all_samples)


if __name__ == "__main__":
    main()
