using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GameNetcodeStuff;
using Sanity.Symptoms;
using UnityEngine;

namespace Sanity;

internal static partial class DayStats
{
    // Each phantom sound: which monster, why picked, pool size, jumpiness, where, ground, and probe reaction.
    private sealed class Sound
    {
        internal string Monster = ContentInfo.Unknown;
        internal string Source = ContentInfo.Unknown;
        internal string Place = ContentInfo.Unknown;
        internal string Ground = ContentInfo.Unknown;
        internal string Origin = "pool";
        internal int Pool;
        internal float Jumpy;
        internal int Turned = -1;
        internal int Stopped = -1;
    }

    // One played symptom on the day's timeline, paired with its subtype, distance, outcome, and reaction probe.
    private sealed class EventRecord
    {
        internal int T;
        internal string Sym = "";
        internal string Sub = "";
        internal string Tier = "U";
        internal string Place = "O";
        internal float Dist = -1f;
        internal float Held;
        internal string Outcome = "";
        internal bool HasRx;
        internal bool RxClean;
        internal string RxConfound = "";
        internal int RxTurn = -1;
        internal float RxTurnS = -1f;
        internal bool RxLook;
        internal bool RxStop;
        internal bool RxSprint;
        internal bool RxScan;
        internal bool RxUse;
        internal bool RxAway;
        internal bool RxToward;
        internal float RxRotDelta;
        internal float RxAngleDelta;
        internal int RxGait;
        internal bool RxOccluded;
        internal bool HasShipDelta;
        internal float RxShipDelta;
        internal bool RxCompany;
        internal bool RxLight;
    }

    private sealed class OppStats
    {
        internal int N;
        internal float SumP;
        internal int Staged;
    }

    // Extended reaction accumulators (exact additive counts + sums) per symptom/control key.
    private sealed class ReactionExtra
    {
        internal int MovingN;
        internal int NotSprintingN;
        internal int Away;
        internal int Toward;
        internal int Used;
        internal int TurnedWithTime;
        internal float RotDeltaSum;
        internal float AngleDeltaSum;
        internal float TurnTimeSum;
    }

    private const int MaxQaAnomalies = 8;

    private static float lambdaRoll;
    private static readonly Dictionary<string, OppStats> Opportunities = new Dictionary<string, OppStats>();
    private static int breakingSpellCount, breakingSpellBounce, breakingSpellShip, breakingSpellRelief, breakingSpellDeath, breakingSpellDay;
    private static float breakingSpellMaxS;
    private static float lootHalved, wastedDrain;
    private static bool hostMismatch;
    private static int mismatchPeers;
    private static uint roundId;
    private static int interiorLights = -1;
    private static int qaGhost, qaStuck, qaContract, qaLeak;
    private static float qaHitchMs;
    private static readonly List<string> QaAnoms = new List<string>();

    private static void ResetExtraDayFields()
    {
        lambdaRoll = 0f;
        Opportunities.Clear();
        breakingSpellCount = breakingSpellBounce = breakingSpellShip = breakingSpellRelief = breakingSpellDeath = breakingSpellDay = 0;
        breakingSpellMaxS = 0f;
        lootHalved = wastedDrain = 0f;
        hostMismatch = false;
        mismatchPeers = 0;
        roundId = 0;
        interiorLights = -1;
        qaGhost = qaStuck = qaContract = qaLeak = 0;
        qaHitchMs = 0f;
        QaAnoms.Clear();
    }

    internal static void NoteSymptomEligible(string key)
    {
        if (active && key.Length > 0)
        {
            SymptomCounts(key)[Elig]++;
        }
    }

    internal static void NoteRollCompensator(float pFrame)
    {
        if (active)
        {
            lambdaRoll = pFrame;
        }
    }

    internal static void NoteOpportunityRoll(string shortKey, float p, bool passed, bool isStaging = false)
    {
        if (!active || shortKey.Length == 0)
        {
            return;
        }
        if (!Opportunities.TryGetValue(shortKey, out OppStats opp))
        {
            opp = new OppStats();
            Opportunities[shortKey] = opp;
        }
        opp.N++;
        opp.SumP += p;
        if (isStaging)
        {
            opp.Staged++;
        }
    }

    internal static void NoteBreakingSpell(float durationSeconds, string endReason)
    {
        if (!active)
        {
            return;
        }
        breakingSpellCount++;
        if (durationSeconds > breakingSpellMaxS)
        {
            breakingSpellMaxS = durationSeconds;
        }
        switch (endReason)
        {
            case "bounce": breakingSpellBounce++; break;
            case "ship": breakingSpellShip++; break;
            case "relief": breakingSpellRelief++; break;
            case "death": breakingSpellDeath++; break;
            case "day": breakingSpellDay++; break;
        }
    }

    internal static void NoteLootHalved(float amount)
    {
        if (active && amount > 0f)
        {
            lootHalved += amount;
        }
    }

    internal static void NoteWastedDrain(float amount)
    {
        if (active && amount > 0f)
        {
            wastedDrain += amount;
        }
    }

    internal static void NoteNetMismatch(bool fromHost)
    {
        if (!active)
        {
            return;
        }
        if (fromHost)
        {
            hostMismatch = true;
        }
        else
        {
            mismatchPeers++;
        }
    }

    internal static void NoteRoundId(uint roundId)
    {
        if (active && roundId != 0)
        {
            DayStats.roundId = roundId;
        }
    }

    internal static void NoteInteriorLights(int count)
    {
        if (active)
        {
            interiorLights = count;
        }
    }

    internal static void NoteQaAnomaly(string kind, string siteAndSym)
    {
        if (!active)
        {
            return;
        }
        switch (kind)
        {
            case "ghost": qaGhost++; break;
            case "stuck": qaStuck++; break;
            case "contract": qaContract++; break;
            case "leak": qaLeak++; break;
        }
        if (QaAnoms.Count < MaxQaAnomalies && siteAndSym.Length > 0)
        {
            QaAnoms.Add(ContentInfo.Clean(siteAndSym));
        }
    }

    internal static void NoteHitchMs(float ms)
    {
        if (active && ms > qaHitchMs)
        {
            qaHitchMs = ms;
        }
    }

    internal static void NoteSlowShipDelta(object? eventRecord, float shipDistDelta)
    {
        if (eventRecord is EventRecord ev)
        {
            ev.HasShipDelta = true;
            ev.RxShipDelta = shipDistDelta;
        }
    }

    private static string Build(string ended, float fps, float fpsMin)
    {
        Json json = new Json();
        json.Num("schema", SchemaVersion)
            .Str("mod", Plugin.BuildVersion)
            .Str("game", gameVersion)
            .Str("session", SessionId)
            .Num("day", day)
            .Str("role", role)
            .Num("players", SanityMeter.PlayersAtStart)
            .Obj("moon", o => o.Str("name", moonName).Bool("vanilla", ContentInfo.IsVanillaMoon(moonName)).Str("source", moonSource))
            .Obj("interior", o => o.Str("name", interiorName).Bool("vanilla", ContentInfo.IsVanillaInterior(interiorName)).Str("source", interiorSource))
            .Obj("weather", o => o.Str("name", weatherName).Bool("vanilla", ContentInfo.IsVanillaWeather(weatherName)).Bool("known", Weather.IsKnown(weatherName)))
            .Num("day_length", Round(dayLength, 2))
            .Str("ended", earlyVote && ended == "left" ? "early_vote" : ended)
            .Num("alive_s", Mathf.RoundToInt(alive))
            .Num("dead_s", Mathf.RoundToInt(dead))
            .Str("death", causeOfDeath.Length > 0 ? causeOfDeath : "none")
            .Num("revives", revives)
            .Num("teammates_alive_at_end", teammatesAlive)
            .Obj("tiers_s", o => o.Num("calm", Mathf.RoundToInt(TierSeconds[0])).Num("uneasy", Mathf.RoundToInt(TierSeconds[1])).Num("disturbed", Mathf.RoundToInt(TierSeconds[2])).Num("breaking", Mathf.RoundToInt(TierSeconds[3])))
            .Num("tier_changes", tierChanges)
            .Num("min_sanity", (int)minSanity)
            .Num("bounces", bounces)
            .Obj("reliefs", o => { foreach (var r in Reliefs) o.Num(r.Key, r.Value); })
            .Obj("time_s", o => o.Num("inside_alone", Mathf.RoundToInt(insideAlone)).Num("inside_company", Mathf.RoundToInt(insideCompany))
                .Num("outside_alone", Mathf.RoundToInt(outsideAlone)).Num("outside_company", Mathf.RoundToInt(outsideCompany)).Num("ship", Mathf.RoundToInt(ship))
                .Num("fear", Mathf.RoundToInt(fear)).Num("evening", Mathf.RoundToInt(evening)).Num("sprint", Mathf.RoundToInt(sprint)))
            .Obj("trips", o => o.Num("count", Trips.Count).Num("longest_s", Trips.Count > 0 ? (int)Trips.Max() : 0)
                .Num("median_s", Trips.Count > 0 ? (int)Trips.OrderBy(t => t).ElementAt(Trips.Count / 2) : 0))
            .Obj("real", o => o.Num("fear_jumps", realFearJumps).Num("hits", hits).Num("damage", (int)damageTaken))
            .Obj("loot", o => o.Num("delivered", delivered).Num("sanity", Round(lootSanity, 1)))
            .Obj("symptoms", o =>
            {
                foreach (var c in Counts)
                {
                    int[] n = c.Value;
                    o.Obj(c.Key, s => s.Num("drawn", n[Drawn]).Num("played", n[Played]).Num("held", n[Held])
                        .Num("dropped", n[Dropped]).Num("failed", n[Failed]).Num("rejected", n[Rejected])
                        .Num("played_uneasy", n[PlayedU]).Num("played_disturbed", n[PlayedD]).Num("played_breaking", n[PlayedB])
                        .Num("played_inside", n[PlayedInside]).Num("played_outside", n[PlayedOutside]).Num("played_ship", n[PlayedShip])
                        .Num("elig", n[Elig]));
                }
            })
            .Obj("reactions", o =>
            {
                foreach (var r in ReactionCounts)
                {
                    ReactionExtras.TryGetValue(r.Key, out ReactionExtra? ex);
                    WriteReactionEntry(o, r.Key, r.Value, ex);
                }
            })
            .Obj("gait_ctrl", o =>
            {
                foreach (var r in GaitCtrlCounts)
                {
                    GaitCtrlExtras.TryGetValue(r.Key, out ReactionExtra? ex);
                    WriteReactionEntry(o, r.Key, r.Value, ex);
                }
            })
            .Arr("sounds", Sounds, (s, a) => a.Str("monster", s.Monster).Str("source", s.Source).Str("place", s.Place)
                .Str("ground", s.Ground).Str("origin", s.Origin).Num("pool", s.Pool).Num("jumpy", Round(s.Jumpy, 2))
                .Num("turned", s.Turned).Num("stopped", s.Stopped))
            .Arr("phantom_hits", Hits, (h, a) => a.Str("as", h.As).Num("damage", h.Damage))
            .Num("apparatus_pulled_s", (int)powerOffAt)
            .Arr("monsters", Monsters.ToList(), (m, a) => a.Str("name", m.Key).Num("count", m.Value.Count).Str("source", m.Value.Source).Bool("cat", m.Value.Cataloged))
            .Obj("lost_time", o => o.Bool("fired", lostTimeFired).Num("min_after_landing", Round(lostTimeMinutes, 1)).Num("trip_s", (int)lostTimeTrip))
            .Obj("could_play_s", o => { foreach (var e in Eligibility) o.Obj(e.Key, s => s.Num("seconds", e.Value.Seconds).Str("main_blocker", e.Value.Blocker)); })
            .Str("mood", moodName)
            .Num("echoes", echoes)
            .Obj("pacing", o => o.Num("first_play_s", firstPlayBelowCalm < 0f ? -1 : (int)firstPlayBelowCalm)
                .Num("max_quiet_s", (int)maxQuietBelowCalm).Num("relax_s", (int)relaxBelowCalmSeconds)
                .Num("rolls", rollsCount).Num("empty_rolls", emptyRolls).Num("failed_rolls", failedRolls).Num("peaks", peaksCount)
                .Num("lambda_roll", Round(lambdaRoll, 4)))
            .Obj("opp", o =>
            {
                foreach (var kv in Opportunities)
                {
                    o.Obj(kv.Key, s =>
                    {
                        s.Num("n", kv.Value.N).Num("sp", Round(kv.Value.SumP, 3));
                        if (kv.Key == "ld" || kv.Value.Staged > 0) s.Num("st", kv.Value.Staged);
                    });
                }
            })
            .Obj("breaking_spells", o => o.Num("n", breakingSpellCount).Num("max_s", Round(breakingSpellMaxS, 1))
                .Num("bounce", breakingSpellBounce).Num("ship", breakingSpellShip)
                .Num("relief", breakingSpellRelief).Num("death", breakingSpellDeath).Num("day", breakingSpellDay))
            .Obj("spectate", o =>
            {
                o.Bool("synced", hadSanityHost).Num("peers", maxSanityPeers).Num("watched_s", (int)watchedSeconds)
                    .Bool("host_mismatch", hostMismatch).Num("mismatch_peers", mismatchPeers);
                if (roundId != 0) o.Str("round_id", roundId.ToString("x8", CultureInfo.InvariantCulture));
                o.Obj("sent", s => { foreach (var kv in SpectateSent) s.Num(kv.Key, kv.Value); })
                    .Obj("recv", s => { foreach (var kv in SpectateRecv) s.Num(kv.Key, kv.Value); });
            })
            .Obj("meter", o => o.Num("drain_inside", Round(drainInside, 1)).Num("drain_outside", Round(drainOutside, 1))
                .Num("drain_night", Round(drainNight, 1)).Num("drain_fear", Round(drainFear, 1))
                .Num("drain_instant", Round(drainInstant, 1)).Num("rec_ship", Round(recShip, 1))
                .Num("rec_relief", Round(recRelief, 1)).Num("rec_bounce", Round(recBounce, 1))
                .Num("rec_loot", Round(lootSanity, 1)).Num("loot_halved", Round(lootHalved, 1))
                .Num("wasted_0", Round(wastedDrain, 1)).Num("end_sanity", Round(endSanity, 1))
                .Num("clock_start", Round(clockStart, 2)).Num("clock_end", Round(clockEnd, 2)))
            .Obj("pace", o => o.Num("walk_mps", walkSpeedTime >= 1f ? Round(walkSpeedSum / walkSpeedTime, 2) : -1f)
                .Num("sprint_mps", sprintSpeedTime >= 1f ? Round(sprintSpeedSum / sprintSpeedTime, 2) : -1f)
                .Num("walkie_s", walkieSeconds))
            .Obj("fails", o => { foreach (var kv in FailReasons) o.Num(kv.Key, kv.Value); })
            .Arr("events", Events, (ev, a) =>
            {
                a.Num("t", ev.T).Str("sym", ev.Sym);
                if (ev.Sub.Length > 0) a.Str("sub", ev.Sub);
                a.Str("tier", ev.Tier).Str("place", ev.Place);
                if (ev.Dist >= 0f) a.Num("dist", Round(ev.Dist, 1));
                if (ev.Held > 0f) a.Num("held", Round(ev.Held, 1));
                if (ev.Outcome.Length > 0) a.Str("out", ev.Outcome);
                if (ev.HasRx)
                {
                    a.Obj("rx", r =>
                    {
                        r.Bool("clean", ev.RxClean);
                        if (!ev.RxClean && ev.RxConfound.Length > 0) r.Str("conf", ev.RxConfound);
                        r.Num("turn", ev.RxTurn);
                        if (ev.RxTurn == 1 && ev.RxTurnS >= 0f) r.Num("turn_s", Round(ev.RxTurnS, 2));
                        r.Num("look", ev.RxLook ? 1 : 0).Num("stop", ev.RxStop ? 1 : 0)
                            .Num("spr", ev.RxSprint ? 1 : 0).Num("scan", ev.RxScan ? 1 : 0).Num("use", ev.RxUse ? 1 : 0)
                            .Num("away", ev.RxAway ? 1 : 0).Num("toward", ev.RxToward ? 1 : 0)
                            .Num("rd", Round(ev.RxRotDelta, 1));
                        if (ev.RxTurn >= 0) r.Num("ad", Round(ev.RxAngleDelta, 1)).Num("occ", ev.RxOccluded ? 1 : 0);
                        if (ev.HasShipDelta) r.Num("ship_d", Round(ev.RxShipDelta, 1));
                        r.Num("gait", ev.RxGait).Num("co", ev.RxCompany ? 1 : 0).Num("lit", ev.RxLight ? 1 : 0);
                    });
                }
            })
            .Obj("debug", o => o.Bool("keys", Plugin.DebugKeys.Value).Bool("readout", Plugin.ShowReadout.Value)
                .Bool("presence_marker", Plugin.ShowPresence.Value).Num("forced_plays", forcedPlays).Num("debug_actions", debugEvents))
            .Obj("settings", o => o.Num("drain", Round(Plugin.DrainMultiplier.Value, 2)).Num("recovery", Round(Plugin.RecoveryMultiplier.Value, 2))
                .Num("frequency", Round(Plugin.ScareFrequency != null ? Plugin.ScareFrequency.Value : 1f, 2))
                .Num("loudness", Round(PhantomAudio.Loudness != null ? PhantomAudio.Loudness.Value : 1f, 2))
                .Str("symptoms_off", string.Join(" ", SanityDirector.Symptoms.Where(s => !s.Enabled).Select(s => s.ConfigKey))))
            .Obj("mods", o => { foreach (string mod in Telemetry.WatchedModsFound()) o.Bool(mod, true); })
            .Obj("env", o => o.Num("interior_lights", interiorLights).Num("plugins", PluginCount()))
            .Obj("qa", o => o.Num("ghost", qaGhost).Num("stuck", qaStuck).Num("contract", qaContract)
                .Num("leak", qaLeak).Num("hitch_ms", Round(qaHitchMs, 1)).StrArr("anoms", QaAnoms))
            .Obj("errors", o => { foreach (var e in Errors) o.Num(e.Key, e.Value); })
            .Obj("fps", o => o.Num("avg", (int)fps).Num("min", (int)fpsMin));
        return json.ToString();
    }

    // ---- Context & packet helpers ----

    private static void WriteReactionEntry(Json parent, string key, int[] n, ReactionExtra? ex)
    {
        parent.Obj(key, s => s.Num("probes", n[Probes]).Num("directional", n[Directional]).Num("turned", n[Turned])
            .Num("looked_around", n[LookedAround]).Num("stopped", n[Stopped]).Num("sprinted", n[Sprinted])
            .Num("scanned", n[Scanned]).Num("inside", n[PlaceInside]).Num("outside", n[PlaceOutside]).Num("ship", n[PlaceShip])
            .Num("away", ex != null ? ex.Away : 0).Num("toward", ex != null ? ex.Toward : 0)
            .Num("use", ex != null ? ex.Used : 0)
            .Num("moving_n", ex != null ? ex.MovingN : 0).Num("not_spr_n", ex != null ? ex.NotSprintingN : 0)
            .Num("rot_d_sum", ex != null ? Round(ex.RotDeltaSum, 1) : 0f)
            .Num("ang_d_sum", ex != null ? Round(ex.AngleDeltaSum, 1) : 0f)
            .Num("turn_s_sum", ex != null ? Round(ex.TurnTimeSum, 2) : 0f)
            .Num("turn_s_n", ex != null ? ex.TurnedWithTime : 0));
    }

    private static string ShortReason(string raw)
    {
        int cut = raw.IndexOf(':');
        int paren = raw.IndexOf('(');
        if (paren >= 0 && (cut < 0 || paren < cut))
        {
            cut = paren;
        }
        string trimmed = (cut >= 0 ? raw.Substring(0, cut) : raw).Trim();
        if (trimmed.Length > MaxReasonLength)
        {
            trimmed = trimmed.Substring(0, MaxReasonLength);
        }
        return ContentInfo.Clean(trimmed);
    }

    private static void CountMonsters()
    {
        RoundManager roundManager = RoundManager.Instance;
        if (roundManager == null || roundManager.SpawnedEnemies == null)
        {
            return;
        }
        foreach (EnemyAI enemy in roundManager.SpawnedEnemies)
        {
            if (enemy == null || !MonstersCounted.Add(enemy.GetInstanceID()) || Monsters.Count >= MaxMonsters)
            {
                continue;
            }
            string name = ContentInfo.Clean(enemy.enemyType != null ? enemy.enemyType.enemyName : null);
            bool cataloged = MonsterSoundCatalog.Find(enemy) != null;
            Monsters[name] = Monsters.TryGetValue(name, out var seen)
                ? (seen.Count + 1, seen.Source, seen.Cataloged || cataloged)
                : (1, ContentInfo.MonsterSource(enemy), cataloged);
        }
    }

    private static string GroundName(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.footstepSurfaces == null || player.thisPlayerBody == null)
        {
            return ContentInfo.Unknown;
        }
        Ray down = new Ray(player.thisPlayerBody.position + Vector3.up, Vector3.down);
        if (!Physics.Raycast(down, out RaycastHit hit, 6f, startOfRound.walkableSurfacesMask, QueryTriggerInteraction.Ignore))
        {
            return ContentInfo.Unknown;
        }
        if (hit.collider.GetComponent<Terrain>() != null)
        {
            return "terrain";
        }
        foreach (FootstepSurface surface in startOfRound.footstepSurfaces)
        {
            if (surface != null && hit.collider.CompareTag(surface.surfaceTag))
            {
                string tag = ContentInfo.Clean(surface.surfaceTag);
                return tag.Equals("Untagged", StringComparison.OrdinalIgnoreCase) ? "untagged" : tag;
            }
        }
        return "untagged";
    }

    private static string Role()
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound != null && startOfRound.connectedPlayersAmount == 0)
        {
            return "solo";
        }
        return startOfRound != null && startOfRound.IsServer ? "host" : "client";
    }

    private static string GameVersion()
    {
        GameNetworkManager networkManager = GameNetworkManager.Instance;
        return networkManager != null ? networkManager.gameVersionNum.ToString(CultureInfo.InvariantCulture) : ContentInfo.Unknown;
    }

    private static int TeammatesAlive()
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        PlayerControllerB? local = PlayerUtil.LocalPlayer();
        if (startOfRound == null || startOfRound.allPlayerScripts == null || local == null)
        {
            return -1;
        }
        return startOfRound.allPlayerScripts.Count(p => p != null && p != local
            && p.isPlayerControlled && !p.isPlayerDead);
    }

    private static string Source(string found, bool vanilla) => vanilla ? "vanilla" : found.Length > 0 ? found : ContentInfo.Unknown;

    private static void ReadContext()
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null)
        {
            return;
        }
        moonName = Known(ContentInfo.Clean(startOfRound.currentLevel != null ? startOfRound.currentLevel.PlanetName : null), moonName);
        moonSource = Source(ContentInfo.MoonSource(), ContentInfo.IsVanillaMoon(moonName));
        interiorName = Known(ContentInfo.Clean(Telemetry.CurrentInterior), interiorName);
        interiorSource = Source(ContentInfo.InteriorSource(), ContentInfo.IsVanillaInterior(interiorName));
        weatherName = Known(ContentInfo.Clean(Weather.Name), weatherName);
        moodName = Known(ContentInfo.Clean(DayMood.Name), moodName);
        role = Role();
        gameVersion = Known(GameVersion(), gameVersion);
        if (DayLength.Measured)
        {
            dayLength = DayLength.Factor;
        }
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        if (timeOfDay != null && timeOfDay.totalTime > 0f)
        {
            float frac = timeOfDay.normalizedTimeOfDay;
            if (clockStart < 0f)
            {
                clockStart = frac;
            }
            clockEnd = frac;
        }
        earlyVote = timeOfDay != null && (timeOfDay.votedShipToLeaveEarlyThisRound || timeOfDay.shipLeaveAutomaticallyTime < 0.99f);
        teammatesAlive = TeammatesAlive();
    }

    private static int PluginCount()
    {
        try
        {
            return BepInEx.Bootstrap.Chainloader.PluginInfos.Count;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static string Known(string value, string previous) => value != ContentInfo.Unknown ? value : previous;

    private static float Round(float value, int digits) => (float)Math.Round(value, digits);

    private static void Add(Dictionary<string, int> counts, string key)
    {
        counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void WarnOnce(Exception e)
    {
        if (!warned)
        {
            warned = true;
            Plugin.Log.LogWarning($"Stats: skipped a part ({e.GetType().Name}: {e.Message}).");
        }
    }

    // A tiny JSON writer: numbers, strings, booleans, nested objects and arrays. Enough for the packet.
    private sealed class Json
    {
        private readonly StringBuilder text = new StringBuilder("{");
        private bool first = true;

        internal Json Num(string key, float value) => Raw(key, float.IsNaN(value) || float.IsInfinity(value) ? "-1" : value.ToString("0.##", CultureInfo.InvariantCulture));

        internal Json Str(string key, string value) => Raw(key, Quote(value));

        internal Json Bool(string key, bool value) => Raw(key, value ? "true" : "false");

        // A part that fails keeps what it had written so far (Raw only ever writes whole pairs), and the rest goes on.
        internal Json Obj(string key, Action<Json> fill)
        {
            Json inner = new Json();
            Safely(() => fill(inner));
            return Raw(key, inner.ToString());
        }

        internal Json Arr<T>(string key, IEnumerable<T> items, Action<T, Json> fill)
        {
            StringBuilder list = new StringBuilder("[");
            bool firstItem = true;
            Safely(() =>
            {
                foreach (T item in items)
                {
                    Json inner = new Json();
                    fill(item, inner);
                    list.Append(firstItem ? "" : ",").Append(inner);
                    firstItem = false;
                }
            });
            return Raw(key, list.Append(']').ToString());
        }

        internal Json StrArr(string key, IEnumerable<string> items)
        {
            StringBuilder list = new StringBuilder("[");
            bool firstItem = true;
            Safely(() =>
            {
                foreach (string item in items)
                {
                    list.Append(firstItem ? "" : ",").Append(Quote(item));
                    firstItem = false;
                }
            });
            return Raw(key, list.Append(']').ToString());
        }

        private static void Safely(Action action) => Guard(action);

        public override string ToString() => text.ToString() + "}";

        private Json Raw(string key, string value)
        {
            text.Append(first ? "" : ",").Append(Quote(key)).Append(':').Append(value);
            first = false;
            return this;
        }

        private static string Quote(string value)
        {
            StringBuilder quoted = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"' || c == '\\')
                {
                    quoted.Append('\\').Append(c);
                }
                else if (c < ' ')
                {
                    quoted.Append(' ');
                }
                else
                {
                    quoted.Append(c);
                }
            }
            return quoted.Append('"').ToString();
        }
    }
}
