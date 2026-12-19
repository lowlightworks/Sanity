"""Reading the anonymous stats: the spreadsheet the stats endpoint fills (downloaded as CSV).

Each row is one player's day: a few plain columns (received, schema, mod, session, day, moon, players) and the whole
packet as JSON in the last column ("json"). The header row is optional (a sheet set up by hand has none). Used by
analyze.py and replay.py; not run on its own.
"""
import csv
import json


def is_stats_file(path):
    """True for a stats export, False for a detailed local log. An export has a "json" column, or (when the sheet
    was set up without a header row) a packet as the last cell of its first row."""
    with open(path, newline="", encoding="utf-8") as f:
        first = next(csv.reader(f), [])
    return "json" in first or _packet(first) is not None


def _packet(row):
    """The packet in a row's last cell, or None."""
    try:
        packet = json.loads(row[-1]) if row else None
    except ValueError:
        return None
    return packet if isinstance(packet, dict) and "schema" in packet else None


def load_stats(paths):
    """Every packet from the given exports, each once (session + day). No day is thrown away: days where the debug
    menu changed the meter or the director are marked (meter_touched) and only left out of those numbers.
    Returns (packets, notes)."""
    seen, packets = set(), []
    duplicates = broken = 0
    for path in paths:
        with open(path, newline="", encoding="utf-8") as f:
            rows = list(csv.reader(f))
        if rows and "json" in rows[0]:
            column = rows[0].index("json")
            rows = [row[column:column + 1] for row in rows[1:]]
        for row in rows:
            packet = _packet(row)
            if packet is None:
                broken += 1
                continue
            key = (packet.get("session"), packet.get("day"))
            if key in seen:
                duplicates += 1
                continue
            seen.add(key)
            packets.append(packet)
    touched = sum(1 for p in packets if meter_touched(p))
    tooled = sum(1 for p in packets if test_tools(p))
    notes = (f"{len(packets)} player-days ({duplicates} duplicates and {broken} unreadable skipped; {touched} with the "
             f"debug menu changing the meter or director, {tooled} with a test tool installed)")
    return packets, notes


TEST_TOOLS = ("Imperium", "UnityExplorer")


def meter_touched(packet):
    """A day where the debug menu changed the meter or the director (set or froze sanity, paused it, ignored its
    checks, forced chains, or forced symptom plays). Its meter and director numbers (time per tier, symptom rates,
    drain) aren't normal, so they're left out of those; everything else from the day (reactions, sounds, hits,
    monsters, content, errors) is still used."""
    dbg = packet.get("debug") or {}
    return dbg.get("debug_actions", 0) > 0 or dbg.get("forced_plays", 0) > 0


def is_default_settings(packet):
    """True when gameplay-affecting settings are at default (or absent in older schemas)."""
    st = packet.get("settings") or {}
    if not isinstance(st, dict) or not st:
        return True
    for k in ("drain", "recovery", "frequency", "loudness"):
        v = st.get(k)
        if v is not None and abs(float(v) - 1.0) > 1e-3:
            return False
    off = st.get("symptoms_off")
    if off is not None and str(off).strip() != "":
        return False
    return True


def quantiles(values, probs=(0.1, 0.25, 0.5, 0.75, 0.9)):
    """Return a list of quantile values for probs, or None entries if values is empty."""
    vals = sorted(values)
    if not vals:
        return [None for _ in probs]
    n = len(vals)
    return [vals[min(n - 1, int(p * (n - 1)))] for p in probs]


def test_tools(packet):
    """Test tools installed that day (Imperium, UnityExplorer). The day is kept: they're often only used for small
    things, but they can stop the clock or the spawns, so they explain odd values (day_length -1, no monsters)."""
    mods = packet.get("mods", {})
    return [tool for tool in TEST_TOOLS if mods.get(tool)]


def get(packet, *path, default=0):
    """A nested value, or default when any part is missing (older or partial packets)."""
    value = packet
    for key in path:
        if not isinstance(value, dict) or key not in value:
            return default
        value = value[key]
    return value
