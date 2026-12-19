using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameNetcodeStuff;
using Sanity.Symptoms;
using UnityEngine;

namespace Sanity;

// The anonymous stats: one small packet per player per in-game day, built from direct structured calls from gameplay,
// the director, reaction probes, spectator sync, and telemetry events.
// Only numbers, short codes, and content names: no player names, no persistent IDs, no positions or timestamps.
// The packet is sent (StatsUploader) only while sharing is on; every field is listed in the README.
// Format: JSON, "schema" = SchemaVersion (raise it whenever a field changes meaning). Unknown values are "unknown" or
// -1, never an error: anything that fails is skipped and the rest of the packet still goes.
internal static partial class DayStats
{
    internal const int SchemaVersion = 4;
    private const int MaxSounds = 30;
    private const int MaxMonsters = 30;
    private const int MaxEvents = 40;
    private const int MaxFailKeys = 24;
    private const int MaxSpectateKinds = 20;
    private const int MaxReasonLength = 36;
    private const float FearLine = 0.1f;          // the game's own "tension" line

    // A new random number every game launch: tells one launch's days apart (and retries apart), nothing more.
    internal static readonly string SessionId = Guid.NewGuid().ToString("N").Substring(0, 12);

    private static int day;
    private static bool active;
    private static bool warned;

    // Time budget and meter (alive on the moon).
    private static float alive, insideAlone, insideCompany, outsideAlone, outsideCompany, ship, fear, evening, sprint, dead;
    private static readonly float[] TierSeconds = new float[4];
    private static float minSanity;
    private static int tierChanges, bounces, echoes, realFearJumps, hits, debugEvents, forcedPlays;
    private static float damageTaken, lootSanity;
    private static int delivered;
    private static string causeOfDeath = "";
    private static readonly Dictionary<string, int> Reliefs = new Dictionary<string, int>();
    private static readonly Dictionary<string, int> Errors = new Dictionary<string, int>();

    // Per symptom (by config key): what happened to it today.
    private static readonly Dictionary<string, int[]> Counts = new Dictionary<string, int[]>();
    private const int Drawn = 0, Played = 1, Held = 2, Dropped = 3, Failed = 4, Rejected = 5,
        PlayedU = 6, PlayedD = 7, PlayedB = 8, PlayedInside = 9, PlayedOutside = 10, PlayedShip = 11, Elig = 12, Size = 13;

    // Reactions (unconfounded probes only): per symptom/twin key, place-split controls, and gait-stratified controls.
    private static readonly Dictionary<string, int[]> ReactionCounts = new Dictionary<string, int[]>();
    private static readonly Dictionary<string, ReactionExtra> ReactionExtras = new Dictionary<string, ReactionExtra>();
    private static readonly Dictionary<string, int[]> GaitCtrlCounts = new Dictionary<string, int[]>();
    private static readonly Dictionary<string, ReactionExtra> GaitCtrlExtras = new Dictionary<string, ReactionExtra>();
    private const int Probes = 0, Directional = 1, Turned = 2, LookedAround = 3, Stopped = 4, Sprinted = 5, Scanned = 6,
        PlaceInside = 7, PlaceOutside = 8, PlaceShip = 9, RSize = 10;

    // Timeline events, failure reasons, pacing, spectator sync, meter drivers, and player pace.
    private static readonly List<EventRecord> Events = new List<EventRecord>();
    private static readonly Dictionary<string, EventRecord> LatestEventBySymptom = new Dictionary<string, EventRecord>();
    private static EventRecord? justPlayedEvent;
    private static readonly Dictionary<string, int> FailReasons = new Dictionary<string, int>();

    private static float belowCalmSeconds, quietBelowCalm, maxQuietBelowCalm, firstPlayBelowCalm = -1f, relaxBelowCalmSeconds;
    private static int rollsCount, emptyRolls, failedRolls, peaksCount;

    private static int maxSanityPeers;
    private static bool hadSanityHost;
    private static float watchedSeconds;
    private static readonly Dictionary<string, int> SpectateSent = new Dictionary<string, int>();
    private static readonly Dictionary<string, int> SpectateRecv = new Dictionary<string, int>();

    private static float drainInside, drainOutside, drainNight, drainFear, drainInstant;
    private static float recShip, recRelief, recBounce, endSanity = 100f, clockStart = -1f, clockEnd = -1f;

    private static Vector3 lastPlayerPos;
    private static bool hasLastPlayerPos;
    private static float walkSpeedSum, walkSpeedTime, sprintSpeedSum, sprintSpeedTime;
    private static int walkieSeconds;

    // Sounds, hits, apparatus, monsters, trips, lost time, and eligibility.
    private static readonly List<Sound> Sounds = new List<Sound>();
    private static readonly List<(string As, int Damage)> Hits = new List<(string, int)>();
    private static float powerOffAt = -1f;   // seconds alive on the moon when the apparatus was pulled (-1: it wasn't)
    private static Sound? justPlayed;        // the newest sound, until Reactions opens its probe and takes it

    private static readonly Dictionary<string, (int Count, string Source, bool Cataloged)> Monsters = new Dictionary<string, (int, string, bool)>();
    private static readonly HashSet<int> MonstersCounted = new HashSet<int>();
    private static float monsterTimer;
    private static readonly List<float> Trips = new List<float>();

    private static bool lostTimeFired;
    private static float lostTimeMinutes = -1f, lostTimeTrip = -1f;
    private static readonly Dictionary<string, (int Seconds, string Blocker)> Eligibility = new Dictionary<string, (int, string)>();

    // The day's context, re-read once a second while on the moon.
    private static string moonName = ContentInfo.Unknown, moonSource = ContentInfo.Unknown;
    private static string interiorName = ContentInfo.Unknown, interiorSource = ContentInfo.Unknown;
    private static string weatherName = ContentInfo.Unknown, moodName = ContentInfo.Unknown;
    private static string role = ContentInfo.Unknown, gameVersion = ContentInfo.Unknown;
    private static float dayLength = -1f;
    private static bool earlyVote;
    private static int teammatesAlive = -1, revives;

    // ---- Fed by Telemetry ----

    internal static void StartDay()
    {
        Guard(() =>
        {
            active = true;
            day++;
            alive = insideAlone = insideCompany = outsideAlone = outsideCompany = ship = fear = evening = sprint = dead = 0f;
            Array.Clear(TierSeconds, 0, TierSeconds.Length);
            minSanity = 100f;
            tierChanges = bounces = echoes = realFearJumps = hits = debugEvents = forcedPlays = 0;
            damageTaken = lootSanity = 0f;
            delivered = 0;
            causeOfDeath = "";
            Reliefs.Clear();
            Errors.Clear();
            Counts.Clear();
            ReactionCounts.Clear();
            ReactionExtras.Clear();
            GaitCtrlCounts.Clear();
            GaitCtrlExtras.Clear();
            Events.Clear();
            LatestEventBySymptom.Clear();
            justPlayedEvent = null;
            FailReasons.Clear();
            belowCalmSeconds = quietBelowCalm = maxQuietBelowCalm = relaxBelowCalmSeconds = 0f;
            firstPlayBelowCalm = -1f;
            rollsCount = emptyRolls = failedRolls = peaksCount = 0;
            maxSanityPeers = 0;
            hadSanityHost = false;
            watchedSeconds = 0f;
            SpectateSent.Clear();
            SpectateRecv.Clear();
            drainInside = drainOutside = drainNight = drainFear = drainInstant = 0f;
            recShip = recRelief = recBounce = 0f;
            clockStart = clockEnd = -1f;
            endSanity = 100f;
            hasLastPlayerPos = false;
            walkSpeedSum = walkSpeedTime = sprintSpeedSum = sprintSpeedTime = 0f;
            walkieSeconds = 0;
            Sounds.Clear();
            justPlayed = null;
            Hits.Clear();
            powerOffAt = -1f;
            Monsters.Clear();
            MonstersCounted.Clear();
            monsterTimer = 0f;
            Trips.Clear();
            lostTimeFired = false;
            lostTimeMinutes = lostTimeTrip = -1f;
            Eligibility.Clear();
            moonName = moonSource = interiorName = interiorSource = weatherName = moodName = role = gameVersion = ContentInfo.Unknown;
            dayLength = -1f;
            earlyVote = false;
            teammatesAlive = -1;
            revives = 0;
            ResetExtraDayFields();
            ReadContext();
        });
    }

    // Recording was switched off mid-day: forget the day, so a part of it is never sent as if it were a whole day.
    internal static void Discard()
    {
        active = false;
    }

    // Every frame on the moon, alive or dead.
    internal static void Tick(PlayerControllerB player, float dt)
    {
        if (!active)
        {
            return;
        }
        try
        {
            // Once a second, alive or dead: the monsters on the moon, peer count, walkie carry, and day context.
            monsterTimer -= dt;
            if (monsterTimer <= 0f)
            {
                monsterTimer = 1f;
                CountMonsters();
                ReadContext();
                maxSanityPeers = Mathf.Max(maxSanityPeers, SanityNet.PeerCount);
                hadSanityHost |= SanityNet.HostSupported;
                if (!player.isPlayerDead && PlayerUtil.CarriesWalkie(player, poweredOnly: true))
                {
                    walkieSeconds++;
                }
            }

            if (player.isPlayerDead)
            {
                dead += dt;
                hasLastPlayerPos = false;
                if (player.spectatedPlayerScript != null && !player.spectatedPlayerScript.isPlayerDead)
                {
                    watchedSeconds += dt;
                }
                return;
            }

            alive += dt;
            SanityTier tier = SanityMeter.Tier;
            TierSeconds[(int)tier] += dt;
            minSanity = Mathf.Min(minSanity, SanityMeter.Value);
            endSanity = SanityMeter.Value;

            if (tier != SanityTier.Calm)
            {
                if (SanityDirector.Relaxing)
                {
                    relaxBelowCalmSeconds += dt;
                }
                else if (!SanityMeter.InShip)
                {
                    belowCalmSeconds += dt;
                    quietBelowCalm += dt;
                    if (quietBelowCalm > maxQuietBelowCalm)
                    {
                        maxQuietBelowCalm = quietBelowCalm;
                    }
                }
            }

            if (!SanityMeter.Frozen)
            {
                drainInside += SanityMeter.PartInside * dt;
                drainOutside += SanityMeter.PartOutside * dt;
                drainNight += SanityMeter.PartNight * dt;
                drainFear += SanityMeter.PartFear * dt;
                recShip += SanityMeter.PartShip * dt;
            }

            Vector3 here = player.transform.position;
            if (hasLastPlayerPos && dt > 0f)
            {
                Vector3 delta = here - lastPlayerPos;
                delta.y = 0f;
                float dist = delta.magnitude;
                if (dist < 4f)
                {
                    float speed = dist / dt;
                    if (!player.isSprinting && speed > 1.5f && speed < 9f)
                    {
                        walkSpeedSum += dist;
                        walkSpeedTime += dt;
                    }
                    else if (player.isSprinting && speed > 4.5f && speed < 18f)
                    {
                        sprintSpeedSum += dist;
                        sprintSpeedTime += dt;
                    }
                }
            }
            lastPlayerPos = here;
            hasLastPlayerPos = true;

            bool company = SanityMeter.NearTeammate;
            if (SanityMeter.InShip)
            {
                ship += dt;
            }
            else if (SanityMeter.Inside)
            {
                if (company) insideCompany += dt; else insideAlone += dt;
            }
            else
            {
                if (company) outsideCompany += dt; else outsideAlone += dt;
            }
            if (SanityMeter.Fear >= FearLine)
            {
                fear += dt;
            }
            if (SanityMeter.DayFraction >= SanityMeter.SundownStart)
            {
                evening += dt;
            }
            if (player.isSprinting)
            {
                sprint += dt;
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    internal static void OnEvent(string name, float value, string detail)
    {
        if (!active)
        {
            return;
        }
        try
        {
            switch (name)
            {
                case "TIER": tierChanges++; break;
                case "BOUNCE":
                    bounces++;
                    recBounce += Mathf.Max(0f, value);
                    break;
                case "ECHO": echoes++; break;
                case "FEAR_JUMP": realFearJumps++; break;
                case "DAMAGE": hits++; damageTaken += Mathf.Abs(value); break;
                case "DIED": causeOfDeath = ContentInfo.Clean(detail); break;
                case "REVIVED": revives++; break;
                case "APPARATUS_PULLED": if (powerOffAt < 0f) powerOffAt = alive; break;
                case "DEPOSIT": delivered++; break;
                case "LOOT_RECOVERY": lootSanity += Mathf.Max(0f, value); break;
                case "DEBUG": debugEvents++; break;
                case "SANITY_ERROR": Add(Errors, ContentInfo.Clean(detail.Split(':')[0])); break;
                case "RELIEF":
                    Add(Reliefs, ContentInfo.Clean(detail.Split(' ')[0]));
                    recRelief += Mathf.Max(0f, value);
                    break;
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    // ---- Structured ingestion ----

    internal static void NoteInsideTrip(float seconds)
    {
        if (active && seconds > 0f)
        {
            Trips.Add(seconds);
        }
    }

    internal static void NoteInstantDrain(float amount)
    {
        if (active && amount > 0f)
        {
            drainInstant += amount;
        }
    }

    internal static void NoteRoll(int eligibleCount, bool played)
    {
        if (!active)
        {
            return;
        }
        rollsCount++;
        if (eligibleCount == 0)
        {
            emptyRolls++;
        }
        else if (!played)
        {
            failedRolls++;
        }
    }

    internal static void NotePeak()
    {
        if (active)
        {
            peaksCount++;
        }
    }

    internal static void NoteSpectateSent(string kind)
    {
        if (active && kind.Length > 0 && (SpectateSent.ContainsKey(kind) || SpectateSent.Count < MaxSpectateKinds))
        {
            Add(SpectateSent, kind);
        }
    }

    internal static void NoteSpectateRecv(string kind)
    {
        if (active && kind.Length > 0 && (SpectateRecv.ContainsKey(kind) || SpectateRecv.Count < MaxSpectateKinds))
        {
            Add(SpectateRecv, kind);
        }
    }

    internal static void NoteSymptomDrawn(string key)
    {
        if (active)
        {
            SymptomCounts(key)[Drawn]++;
        }
    }

    internal static void NoteSymptomPlayed(string key, SanityTier tier, string place, bool forced,
                                           string subtype = "", float distance = -1f, float heldSeconds = 0f)
    {
        if (!active)
        {
            return;
        }
        if (forced)
        {
            forcedPlays++;
            LatestEventBySymptom.Remove(key);
            justPlayedEvent = null;
            return;
        }
        int[] n = SymptomCounts(key);
        n[Played]++;
        n[tier >= SanityTier.Breaking ? PlayedB : tier >= SanityTier.Disturbed ? PlayedD : PlayedU]++;
        n[place == "inside" ? PlayedInside : place == "ship" ? PlayedShip : PlayedOutside]++;

        if (firstPlayBelowCalm < 0f)
        {
            firstPlayBelowCalm = belowCalmSeconds;
        }
        if (quietBelowCalm > maxQuietBelowCalm)
        {
            maxQuietBelowCalm = quietBelowCalm;
        }
        quietBelowCalm = 0f;

        justPlayedEvent = null;
        if (Events.Count < MaxEvents)
        {
            EventRecord ev = new EventRecord
            {
                T = (int)alive,
                Sym = key,
                Sub = subtype.Length > 0 ? ContentInfo.Clean(subtype) : "",
                Tier = tier >= SanityTier.Breaking ? "B" : tier >= SanityTier.Disturbed ? "D" : "U",
                Place = place == "inside" ? "I" : place == "ship" ? "S" : "O",
                Dist = distance >= 0f ? distance : -1f,
                Held = heldSeconds > 0f ? heldSeconds : 0f,
            };
            Events.Add(ev);
            LatestEventBySymptom[key] = ev;
            justPlayedEvent = ev;
        }
    }

    internal static object? TakeEvent()
    {
        EventRecord? ev = justPlayedEvent;
        justPlayedEvent = null;
        return ev;
    }

    internal static void NoteEventOutcome(string key, string outcome)
    {
        if (active && outcome.Length > 0 && LatestEventBySymptom.TryGetValue(key, out EventRecord ev) && ev.Outcome.Length == 0)
        {
            ev.Outcome = ContentInfo.Clean(outcome);
            LatestEventBySymptom.Remove(key);
        }
    }

    internal static void EventReaction(object? record, bool clean, string confound, bool directional,
                                       bool turned, float turnTime, bool lookedAround, bool stopped,
                                       bool sprinted, bool scanned, bool away, bool toward,
                                       float yawDelta, float speedDelta, bool moving,
                                       bool wasMoving, bool wasSprinting,
                                       bool used = false, float rotDeltaPeak = 0f, float angleDelta = 0f,
                                       bool company = false, bool lightOn = false,
                                       int gait = 0, bool occluded = false)
    {
        if (record is not EventRecord ev)
        {
            return;
        }
        ev.HasRx = true;
        ev.RxClean = clean;
        ev.RxConfound = clean ? "" : ContentInfo.Clean(confound);
        ev.RxTurn = directional ? (turned ? 1 : 0) : -1;
        ev.RxTurnS = directional && turned ? turnTime : -1f;
        ev.RxLook = lookedAround;
        ev.RxStop = stopped;
        ev.RxSprint = sprinted;
        ev.RxScan = scanned;
        ev.RxUse = used;
        ev.RxAway = away;
        ev.RxToward = toward;
        ev.RxRotDelta = rotDeltaPeak;
        ev.RxAngleDelta = angleDelta;
        ev.RxGait = gait;
        ev.RxOccluded = occluded;
        ev.RxCompany = company;
        ev.RxLight = lightOn;
    }

    internal static void NoteSymptomHeld(string key, bool forced)
    {
        if (!active)
        {
            return;
        }
        if (forced)
        {
            forcedPlays++;
        }
        else
        {
            SymptomCounts(key)[Held]++;
        }
    }

    internal static void NoteSymptomDropped(string key)
    {
        if (active)
        {
            SymptomCounts(key)[Dropped]++;
        }
    }

    internal static void NoteSymptomFailed(string key, bool forced, string reason = "")
    {
        if (!active || forced)
        {
            return;
        }
        SymptomCounts(key)[Failed]++;
        if (reason.Length > 0)
        {
            string tag = ShortReason(reason);
            string failKey = key + ":" + tag;
            if (FailReasons.ContainsKey(failKey) || FailReasons.Count < MaxFailKeys)
            {
                Add(FailReasons, failKey);
            }
        }
    }

    internal static void NoteSymptomRejected(string key, bool forced)
    {
        if (active && !forced)
        {
            SymptomCounts(key)[Rejected]++;
        }
    }

    internal static void NoteReaction(bool real, string name, string place, bool belowCalm, bool directional,
        bool turned, bool lookedAround, bool stopped, bool sprinted, bool scanned, bool clean,
        bool away = false, bool toward = false, float yawDelta = 0f, float speedDelta = 0f, float turnTime = -1f,
        bool wasMoving = false, bool wasSprinting = false,
        bool isTwin = false, string gait = "still", bool used = false, float rotDeltaPeak = 0f, float angleDelta = 0f)
    {
        if (!active || !clean)
        {
            return;
        }
        string key = real || isTwin
            ? name
            : (!belowCalm ? "control_calm" : place == "inside" ? "control_inside" : place == "ship" ? "control_ship" : "control_outside");
        if (key.Length == 0)
        {
            return;
        }
        AccumulateReaction(ReactionCounts, ReactionExtras, key, place, directional, turned, lookedAround, stopped,
            sprinted, scanned, away, toward, turnTime, wasMoving, wasSprinting,
            used, rotDeltaPeak, angleDelta);
        if (!real && !isTwin)
        {
            string gaitKey = gait.Length > 0 ? gait : "still";
            AccumulateReaction(GaitCtrlCounts, GaitCtrlExtras, gaitKey, place, directional, turned, lookedAround, stopped,
                sprinted, scanned, away, toward, turnTime, wasMoving, wasSprinting,
                used, rotDeltaPeak, angleDelta);
        }
    }

    private static void AccumulateReaction(Dictionary<string, int[]> counts, Dictionary<string, ReactionExtra> extras,
        string key, string place, bool directional, bool turned, bool lookedAround, bool stopped,
        bool sprinted, bool scanned, bool away, bool toward, float turnTime,
        bool wasMoving, bool wasSprinting, bool used, float rotDeltaPeak, float angleDelta)
    {
        if (!counts.TryGetValue(key, out int[] r))
        {
            r = new int[RSize];
            counts[key] = r;
        }
        r[Probes]++;
        if (directional) r[Directional]++;
        if (turned) r[Turned]++;
        if (lookedAround) r[LookedAround]++;
        if (stopped) r[Stopped]++;
        if (sprinted) r[Sprinted]++;
        if (scanned) r[Scanned]++;
        r[place == "inside" ? PlaceInside : place == "ship" ? PlaceShip : PlaceOutside]++;

        if (!extras.TryGetValue(key, out ReactionExtra ex))
        {
            ex = new ReactionExtra();
            extras[key] = ex;
        }
        if (wasMoving) ex.MovingN++;
        if (!wasSprinting) ex.NotSprintingN++;
        if (away) ex.Away++;
        if (toward) ex.Toward++;
        if (used) ex.Used++;
        ex.RotDeltaSum += rotDeltaPeak;
        if (directional)
        {
            ex.AngleDeltaSum += angleDelta;
        }
        if (directional && turned && turnTime >= 0f)
        {
            ex.TurnedWithTime++;
            ex.TurnTimeSum += turnTime;
        }
    }

    internal static void NoteLostTime(float minutesAfterLanding, float tripSeconds)
    {
        if (!active)
        {
            return;
        }
        lostTimeFired = true;
        lostTimeMinutes = minutesAfterLanding;
        lostTimeTrip = tripSeconds;
    }

    internal static void NoteEligibility(string key, int seconds, string mainBlocker)
    {
        if (active && key.Length > 0)
        {
            Eligibility[key] = (seconds, ContentInfo.Clean(mainBlocker));
        }
    }

    // Called by phantom sound when one plays: the monster, selection reason, pool size, jumpiness, place, and ground.
    internal static void NoteSound(EnemyAI? example, string monster, PlayerControllerB player, string origin, int poolSize, float jumpy)
    {
        justPlayed = null;
        if (!active || Sounds.Count >= MaxSounds || SanityDirector.ForcedContext)
        {
            return;
        }
        Guard(() =>
        {
            Sound sound = new Sound
            {
                Monster = ContentInfo.Clean(monster),
                Source = ContentInfo.MonsterSource(example),
                Place = SanityMeter.PlaceOf(player),
                Ground = GroundName(player),
                Origin = origin,
                Pool = poolSize,
                Jumpy = jumpy,
            };
            Sounds.Add(sound);
            justPlayed = sound;
        });
    }

    // Called by phantom hit when one starts. Forced plays are left out, like sounds.
    internal static void NoteHit(string imitating, int damage)
    {
        if (active && Hits.Count < MaxSounds && !SanityDirector.ForcedContext)
        {
            Guard(() => Hits.Add((ContentInfo.Clean(imitating), damage)));
        }
    }

    // Reactions, opening the probe for a symptom that just played: the phantom sound's record to hand back when the
    // probe closes (null for anything else).
    internal static object? TakeSound(Symptom symptom)
    {
        if (symptom is not PhantomSoundSymptom)
        {
            return null;
        }
        Sound? sound = justPlayed;
        justPlayed = null;
        return sound;
    }

    // Reactions, when that probe closes. A probe spoiled by something else (confounded) leaves the reaction unknown.
    internal static void SoundReaction(object record, bool directional, bool turned, bool stopped, bool clean)
    {
        if (record is Sound sound && clean)
        {
            sound.Turned = directional ? (turned ? 1 : 0) : -1;
            sound.Stopped = stopped ? 1 : 0;
        }
    }

    // The day ended: build the packet and hand it to the uploader (which only sends while sharing is on).
    internal static void EndDay(string ended, float fps, float fpsMin)
    {
        if (!active)
        {
            return;
        }
        if (SanityMeter.CurrentInsideTripSeconds > 0f)
        {
            Trips.Add(SanityMeter.CurrentInsideTripSeconds);
        }
        active = false;
        string? packet = null;
        Guard(() => packet = Build(ended, fps, fpsMin));
        if (packet != null)
        {
            StatsUploader.Submit(packet);
        }
    }

    // ---- Counting ----

    private static int[] SymptomCounts(string key)
    {
        if (!Counts.TryGetValue(key, out int[] counts))
        {
            counts = new int[Size];
            Counts[key] = counts;
        }
        return counts;
    }
}
