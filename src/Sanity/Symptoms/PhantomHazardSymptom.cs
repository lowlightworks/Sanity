using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using static System.FormattableString;

namespace Sanity.Symptoms;

// Phantom hazards (Disturbed+): harmless fake landmine clicks/windups and turret lock-on alerts inside the facility.
//   Landmine: the step-on metallic click (minePress) right under your feet while walking into fresh, unexplored floor
//             space inside (when not looking down at empty floor), followed by the angry step-off windup beep
//             (mineTrigger) once you step off - even after a brief pause - unless you freeze on the spot for 1.5 s
//             or look down at the empty floor before leaving it. Away from real landmines. No explosion or damage.
//   Turret:   the lock-on alert chime (detectPlayerSFX) placed closer and out of line of sight behind or beside you,
//             only in spots you haven't walked through today and haven't looked directly at recently, away from real
//             turrets. Audio-only (no fake light or firing).
// Eligibility checks ONLY whether the current moon and interior's hazard spawn pool allows landmines/turrets at all
// (indoorMapHazards + allowInMineshaft + numberToSpawn curve + compatible RandomMapObject spawners), never whether real
// instances actually spawned today, so fakes cannot be used to infer real spawns.
internal sealed class PhantomHazardSymptom : Symptom
{
    internal const byte KindLandmine = 0;
    internal const byte KindTurret = 1;
    internal const byte KindLandmineTrigger = 2;

    private const float RealMineGuardRadius = 8f;
    private const float RealTurretGuardRadius = 15f;
    private const float RealTurretPointGuardRadius = 10f;
    private const float MineMinSpeed = 0.7f;
    private const float MineStopSpeed = 0.5f;
    private const float MineTriggerRadius = 0.85f;
    private const float MineFreezeCancelSeconds = 1.5f;
    private const float MineSafetyTimeoutSeconds = 10f;
    private const float FloorLookDownDot = -0.55f;
    private const float SpotLookAngle = 38f;
    private const float DisturbedTurretMin = 3.5f;
    private const float DisturbedTurretMax = 7f;
    private const float BreakingTurretMin = 3f;
    private const float BreakingTurretMax = 5.5f;
    private const float TurretHeight = 1.4f;
    private const float TurretMinBehindAngle = 95f;
    private const int PlacementAttempts = 16;
    private const float GridCellSize = 3f;
    private const float GridCellHeight = 3.5f;
    private const float FreshVisitSeconds = 2.5f;
    private const float MinInsideSecondsForMine = 1.5f;
    private const float SeenMemorySeconds = 45f;
    private const float SightSampleInterval = 0.4f;
    private const float SightSampleRange = 16f;
    private const float SightRayAngle = 22f;
    private const int MaxTrackedCells = 2048;
    private const float PoolRetrySeconds = 5f;
    private const float LiveHazardCacheSeconds = 60f;

    // Moon/interior eligibility cache (one scan per day/interior; never inspects live instances).
    // On host/solo, RoundManager.SpawnMapObjects destroys all RandomMapObject spawners before the day starts, so
    // RoundManagerPatch captures their accepted prefabs beforehand; on non-host clients they remain in the scene.
    private static readonly HashSet<GameObject> CapturedSpawnerPrefabs = new HashSet<GameObject>();
    private static bool spawnerSnapshotValid;
    private static int spawnerSnapshotSeed;
    private static SelectableLevel? spawnerSnapshotLevel;
    private static int spawnerSnapshotDungeonType = -1;

    private static SelectableLevel? cachedLevel;
    private static int cachedDungeonType = -1;
    private static int cachedMapSeed;
    private static bool poolReady;
    private static float nextPoolRetry;
    private static bool mineAllowed;
    private static bool turretAllowed;
    private static AudioClip? minePressClip;
    private static AudioClip? mineTriggerClip;
    private static AudioSource? minePrefabAudio;
    private static AudioClip? turretDetectClip;
    private static AudioSource? turretPrefabAudio;

    // Live hazard overlap guard cache (keeps fakes clear of real hazards without per-frame scene scans).
    private static Landmine[] liveMines = System.Array.Empty<Landmine>();
    private static Turret[] liveTurrets = System.Array.Empty<Turret>();
    private static bool liveHazardsScannedThisMoon;
    private static float nextLiveScan;

    // Spatial exploration & recent-sight grid inside the facility (cleared each day in ResetDay).
    private static readonly Dictionary<Vector3Int, float> FirstVisitedAt = new Dictionary<Vector3Int, float>();
    private static readonly Dictionary<Vector3Int, float> SeenAt = new Dictionary<Vector3Int, float>();
    private static float sightSampleTimer;

    // Horizontal movement speed for landmine step-on checks.
    private static Vector3 lastPos;
    private static bool hasLastPos;
    private static float smoothSpeed;
    private static int lastKind = -1;

    internal override string Name => "Phantom hazard";

    internal override string ConfigKey => "PhantomHazard";

    internal override string Family => "sound";

    internal override SanityTier MinTier => SanityTier.Disturbed;

    internal override float BaseWeight => 0.9f;

    internal override float RecoverySeconds => 150f;

    internal override float MaxActiveSeconds => 20f;

    internal override void Watch(PlayerControllerB player)
    {
        if (player.isPlayerDead)
        {
            hasLastPos = false;
            smoothSpeed = 0f;
            return;
        }

        float dt = Time.deltaTime;
        Vector3 here = player.transform.position;
        if (hasLastPos && dt > 0f)
        {
            Vector3 step = here - lastPos;
            step.y = 0f;
            float dist = step.magnitude;
            if (dist < 4f)
            {
                smoothSpeed = Mathf.Lerp(smoothSpeed, dist / dt, 1f - Mathf.Exp(-dt / 0.15f));
            }
            else
            {
                smoothSpeed = 0f;
            }
        }
        lastPos = here;
        hasLastPos = true;

        if (player.isInsideFactory)
        {
            Vector3Int hereCell = CellOf(here);
            if (!FirstVisitedAt.ContainsKey(hereCell) && FirstVisitedAt.Count < MaxTrackedCells)
            {
                FirstVisitedAt[hereCell] = Time.time;
            }
            sightSampleTimer += dt;
            if (sightSampleTimer >= SightSampleInterval)
            {
                sightSampleTimer = 0f;
                SampleLookedAtCells(player);
            }
        }
    }

    internal override string CantPlayReason(PlayerControllerB player)
    {
        if (!player.isInsideFactory)
        {
            return "not inside";
        }
        if (PhantomAudio.IsPlaying)
        {
            return "busy: another phantom sound is playing";
        }

        StartOfRound startOfRound = StartOfRound.Instance;
        RoundManager roundManager = RoundManager.Instance;
        if (startOfRound == null || startOfRound.currentLevel == null || roundManager == null)
        {
            return "no round";
        }

        EnsurePoolChecked(startOfRound.currentLevel, roundManager, startOfRound.randomMapSeed);
        if (!mineAllowed && !turretAllowed)
        {
            return "no hazards: none in this moon/interior pool";
        }

        EnsureLiveHazards(allowRescan: false);
        bool mineReady = mineAllowed && minePressClip != null && IsWalkingOnGround(player) && IsFreshGround(player)
            && !IsLookingDownAtFloor(player) && !NearRealMine(player.transform.position);
        bool turretReady = turretAllowed && turretDetectClip != null
            && !NearRealTurret(player.transform.position, RealTurretGuardRadius) && HasTurretPlacement(player);
        if (mineReady || turretReady)
        {
            return "";
        }

        if (mineAllowed && !turretAllowed)
        {
            if (!IsWalkingOnGround(player))
            {
                return "not moving: landmine needs walking";
            }
            if (!IsFreshGround(player))
            {
                return "already explored here";
            }
            if (IsLookingDownAtFloor(player))
            {
                return "looking at floor";
            }
        }
        if (turretAllowed && !mineReady && !NearRealTurret(player.transform.position, RealTurretGuardRadius))
        {
            return "no spot for turret alert";
        }
        return "near real hazard";
    }

    internal override bool TryPlay(PlayerControllerB player, SanityTier tier)
    {
        if (PhantomAudio.IsPlaying)
        {
            LastFailure = "another phantom sound is playing";
            return false;
        }
        if (!SanityDirector.ConditionsIgnored && !player.isInsideFactory)
        {
            LastFailure = "not inside";
            return false;
        }

        StartOfRound startOfRound = StartOfRound.Instance;
        RoundManager roundManager = RoundManager.Instance;
        if (startOfRound == null || startOfRound.currentLevel == null || roundManager == null)
        {
            LastFailure = "no round";
            return false;
        }

        EnsurePoolChecked(startOfRound.currentLevel, roundManager, startOfRound.randomMapSeed);
        EnsureLiveHazards(allowRescan: true);

        bool allowAny = SanityDirector.ConditionsIgnored;
        AudioClip? mineClip = minePressClip;
        AudioClip? triggerClip = mineTriggerClip;
        AudioSource? mineSource = minePrefabAudio;
        AudioClip? turretClip = turretDetectClip;
        AudioSource? turretSource = turretPrefabAudio;
        if (allowAny)
        {
            if (mineClip == null)
            {
                TryGetHazardAudio(KindLandmine, out mineClip, out mineSource);
            }
            if (triggerClip == null)
            {
                TryGetHazardAudio(KindLandmineTrigger, out triggerClip, out _);
            }
            if (turretClip == null)
            {
                TryGetHazardAudio(KindTurret, out turretClip, out turretSource);
            }
        }

        bool canMine = mineClip != null && (allowAny || (mineAllowed && IsWalkingOnGround(player) && IsFreshGround(player)
            && !IsLookingDownAtFloor(player) && !NearRealMine(player.transform.position)));
        bool canTurret = turretClip != null && (allowAny || (turretAllowed && !NearRealTurret(player.transform.position, RealTurretGuardRadius)));
        if (!canMine && !canTurret)
        {
            LastFailure = "no eligible mine or turret here";
            return false;
        }

        // Choose which hazard to try first; prefer Landmine when walking on fresh ground so mine/turret stay balanced.
        bool tryTurretFirst;
        if (canMine && canTurret)
        {
            float mineChance = lastKind == KindLandmine ? 0.55f : 0.70f;
            tryTurretFirst = Random.value >= mineChance;
        }
        else
        {
            tryTurretFirst = canTurret;
        }

        if (tryTurretFirst)
        {
            if (TryPlayTurret(player, tier, turretClip!, turretSource))
            {
                return true;
            }
            if (canMine && TryPlayMine(player, mineClip!, triggerClip, mineSource))
            {
                return true;
            }
        }
        else
        {
            if (TryPlayMine(player, mineClip!, triggerClip, mineSource))
            {
                return true;
            }
            if (canTurret && TryPlayTurret(player, tier, turretClip!, turretSource))
            {
                return true;
            }
        }

        if (LastFailure.Length == 0)
        {
            LastFailure = "no valid placement for phantom hazard";
        }
        return false;
    }

    internal override void ResetDay()
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || !spawnerSnapshotValid
            || startOfRound.randomMapSeed != spawnerSnapshotSeed
            || startOfRound.currentLevel != spawnerSnapshotLevel)
        {
            CapturedSpawnerPrefabs.Clear();
            spawnerSnapshotValid = false;
            spawnerSnapshotSeed = 0;
            spawnerSnapshotLevel = null;
            spawnerSnapshotDungeonType = -1;
        }
        cachedLevel = null;
        cachedDungeonType = -1;
        cachedMapSeed = 0;
        poolReady = false;
        nextPoolRetry = 0f;
        liveMines = System.Array.Empty<Landmine>();
        liveTurrets = System.Array.Empty<Turret>();
        liveHazardsScannedThisMoon = false;
        nextLiveScan = 0f;
        mineAllowed = false;
        turretAllowed = false;
        minePressClip = null;
        mineTriggerClip = null;
        minePrefabAudio = null;
        turretDetectClip = null;
        turretPrefabAudio = null;
        liveMines = System.Array.Empty<Landmine>();
        liveTurrets = System.Array.Empty<Turret>();
        nextLiveScan = 0f;
        hasLastPos = false;
        smoothSpeed = 0f;
        lastKind = -1;
        FirstVisitedAt.Clear();
        SeenAt.Clear();
        sightSampleTimer = 0f;
    }

    // Called from RoundManagerPatch right before vanilla SpawnMapObjects destroys every RandomMapObject on host/solo.
    internal static void OnBeforeSpawnMapObjects(RoundManager roundManager)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (roundManager == null || roundManager.currentLevel == null || startOfRound == null)
        {
            return;
        }

        CapturedSpawnerPrefabs.Clear();
        CollectSpawnerPrefabs(Object.FindObjectsOfType<RandomMapObject>());

        spawnerSnapshotValid = true;
        spawnerSnapshotSeed = startOfRound.randomMapSeed;
        spawnerSnapshotLevel = roundManager.currentLevel;
        spawnerSnapshotDungeonType = roundManager.currentDungeonType;
        poolReady = false;
        cachedLevel = null;
        cachedDungeonType = -1;
    }

    // Lookup for SpectatorSync (and IgnoreConditions debug preview): finds the vanilla prefab audio for a hazard kind
    // from the current level first, then any loaded level if needed.
    internal static bool TryGetHazardAudio(byte hazardKind, out AudioClip? clip, out AudioSource? template)
    {
        clip = null;
        template = null;
        if (hazardKind == KindLandmine && minePressClip != null)
        {
            clip = minePressClip;
            template = minePrefabAudio;
            return true;
        }
        if (hazardKind == KindLandmineTrigger && mineTriggerClip != null)
        {
            clip = mineTriggerClip;
            template = minePrefabAudio;
            return true;
        }
        if (hazardKind == KindTurret && turretDetectClip != null)
        {
            clip = turretDetectClip;
            template = turretPrefabAudio;
            return true;
        }

        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null)
        {
            return false;
        }
        if (startOfRound.currentLevel != null && TryFindAudioOnLevel(startOfRound.currentLevel, hazardKind, out clip, out template))
        {
            return true;
        }
        if (startOfRound.levels != null)
        {
            for (int i = 0; i < startOfRound.levels.Length; i++)
            {
                SelectableLevel level = startOfRound.levels[i];
                if (level != null && level != startOfRound.currentLevel && TryFindAudioOnLevel(level, hazardKind, out clip, out template))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private bool TryPlayMine(PlayerControllerB player, AudioClip pressClip, AudioClip? triggerClip, AudioSource? template)
    {
        Vector3 position = PhantomPlacement.TryFloorUnder(player, out Vector3 floor) ? floor : player.transform.position;
        float pitch = Random.Range(0.9f, 1.1f);
        float volume = HazardVolume();

        if (!PhantomAudio.TryClaim())
        {
            LastFailure = "phantom audio slot busy";
            return false;
        }
        if (!PhantomAudio.Run(PlayMineRoutine(this, player, pressClip, triggerClip, template, position, pitch, volume)))
        {
            PhantomAudio.Release();
            LastFailure = "nothing to run audio on";
            return false;
        }

        lastKind = KindLandmine;
        LastSource = null;
        LastSubtype = "mine";
        LastDistance = 0f;
        Telemetry.Event("PHANTOM_HAZARD", smoothSpeed, Invariant($"landmine click while moving {smoothSpeed:F1}m/s"));
        return true;
    }

    private static IEnumerator PlayMineRoutine(PhantomHazardSymptom owner, PlayerControllerB player, AudioClip pressClip, AudioClip? triggerClip,
                                               AudioSource? template, Vector3 minePos, float pitch, float volume)
    {
        GameObject? host = null;
        SymptomTracker.EndReason endReason = SymptomTracker.EndReason.Completed;
        try
        {
            AudioSource source = PhantomAudio.CreateSource("Sanity.PhantomHazard", template, minePos, louder: true);
            host = source.gameObject;
            source.pitch = pitch;
            source.PlayOneShot(pressClip, volume);
            SpectatorSync.SendHazardSound(KindLandmine, minePos, pitch, 1f);

            float pressTail = pressClip.length / Mathf.Max(0.1f, pitch) + 0.25f;
            float elapsed = 0f;
            float frozenSeconds = 0f;
            bool resolved = false;
            bool triggerPlayed = false;

            while (elapsed < MineSafetyTimeoutSeconds)
            {
                yield return null;
                float dt = Time.deltaTime;
                elapsed += dt;
                StartOfRound startOfRound = StartOfRound.Instance;
                if (player == null || player.isPlayerDead || !SanityMeter.OnMoon || !player.isInsideFactory
                    || (startOfRound != null && startOfRound.shipIsLeaving))
                {
                    endReason = player == null || player.isPlayerDead ? SymptomTracker.EndReason.InterruptedDeath
                        : !SanityMeter.OnMoon ? SymptomTracker.EndReason.Teardown
                        : !player.isInsideFactory ? SymptomTracker.EndReason.InterruptedArea
                        : SymptomTracker.EndReason.InterruptedShip;
                    yield break;
                }

                float dist = PhantomPlacement.FlatDistance(minePos, player.transform.position);
                if (dist >= MineTriggerRadius)
                {
                    resolved = true;
                    if (triggerClip != null)
                    {
                        triggerPlayed = true;
                        source.PlayOneShot(triggerClip, volume);
                        SpectatorSync.SendHazardSound(KindLandmineTrigger, minePos, pitch, 1f);
                        DayStats.NoteEventOutcome("PhantomHazard", "beeped");
                        Telemetry.Event("PHANTOM_HAZARD_END", elapsed, Invariant($"landmine beeped after step-off ({elapsed:F2}s)"));

                        float triggerTail = triggerClip.length / Mathf.Max(0.1f, pitch) + 0.25f;
                        for (float t = 0f; t < triggerTail; t += Time.deltaTime)
                        {
                            yield return null;
                            startOfRound = StartOfRound.Instance;
                            if (player == null || player.isPlayerDead || !SanityMeter.OnMoon
                                || (startOfRound != null && startOfRound.shipIsLeaving))
                            {
                                endReason = player == null || player.isPlayerDead ? SymptomTracker.EndReason.InterruptedDeath
                                    : !SanityMeter.OnMoon ? SymptomTracker.EndReason.Teardown
                                    : SymptomTracker.EndReason.InterruptedShip;
                                yield break;
                            }
                        }
                    }
                    else
                    {
                        DayStats.NoteEventOutcome("PhantomHazard", "stepped_off");
                        Telemetry.Event("PHANTOM_HAZARD_END", elapsed, Invariant($"landmine stepped off ({elapsed:F2}s, no beep clip)"));
                    }
                    break;
                }

                if (IsLookingAtSpot(player, minePos))
                {
                    resolved = true;
                    endReason = SymptomTracker.EndReason.PlayerLooked;
                    DayStats.NoteEventOutcome("PhantomHazard", "looked_down");
                    Telemetry.Event("PHANTOM_HAZARD_END", elapsed, "landmine click only (looked down)");
                    break;
                }

                bool stopped = smoothSpeed < MineStopSpeed || player.moveInputVector.sqrMagnitude < 0.04f
                    || player.thisController == null || !player.thisController.isGrounded;
                if (stopped)
                {
                    frozenSeconds += dt;
                    if (frozenSeconds >= MineFreezeCancelSeconds)
                    {
                        resolved = true;
                        endReason = SymptomTracker.EndReason.PlayerReacted;
                        DayStats.NoteEventOutcome("PhantomHazard", "frozen");
                        Telemetry.Event("PHANTOM_HAZARD_END", elapsed, "landmine click only (frozen)");
                        break;
                    }
                }
                else
                {
                    frozenSeconds = 0f;
                }
            }

            if (!resolved)
            {
                endReason = SymptomTracker.EndReason.Timeout;
                DayStats.NoteEventOutcome("PhantomHazard", "stayed");
                Telemetry.Event("PHANTOM_HAZARD_END", elapsed, "landmine click only (stayed)");
            }

            if (!triggerPlayed)
            {
                float remaining = pressTail - elapsed;
                for (float t = 0f; t < remaining; t += Time.deltaTime)
                {
                    yield return null;
                    StartOfRound startOfRound = StartOfRound.Instance;
                    if (player == null || player.isPlayerDead || !SanityMeter.OnMoon
                        || (startOfRound != null && startOfRound.shipIsLeaving))
                    {
                        endReason = player == null || player.isPlayerDead ? SymptomTracker.EndReason.InterruptedDeath
                            : !SanityMeter.OnMoon ? SymptomTracker.EndReason.Teardown
                            : SymptomTracker.EndReason.InterruptedShip;
                        yield break;
                    }
                }
            }
        }
        finally
        {
            if (host != null)
            {
                Object.Destroy(host);
            }
            PhantomAudio.Release();
            SymptomTracker.End(owner, endReason);
        }
    }

    private bool TryPlayTurret(PlayerControllerB player, SanityTier tier, AudioClip clip, AudioSource? template)
    {
        Vector3 origin = player.transform.position;
        Vector3 forward = PhantomPlacement.LookDirection(player);
        float minDist = tier >= SanityTier.Breaking ? BreakingTurretMin : DisturbedTurretMin;
        float maxDist = tier >= SanityTier.Breaking ? BreakingTurretMax : DisturbedTurretMax;

        Vector3 point = Vector3.zero;
        bool placed = false;
        for (int attempt = 0; attempt < PlacementAttempts; attempt++)
        {
            Vector3 direction = PhantomPlacement.RandomBehindDirection(forward);
            float distance = Random.Range(minDist, maxDist);
            if (!PhantomPlacement.TrySample(origin, origin + direction * distance, 2f, minDist * 0.6f, out Vector3 floor))
            {
                continue;
            }
            Vector3 candidate = floor + Vector3.up * TurretHeight;
            if (PhantomPlacement.AngleFromLook(player, candidate) < TurretMinBehindAngle)
            {
                continue;
            }
            if (!SanityDirector.ConditionsIgnored && (!IsUnknownSpot(candidate) || NearRealTurret(candidate, RealTurretPointGuardRadius)))
            {
                continue;
            }
            point = candidate;
            placed = true;
            break;
        }

        if (!placed)
        {
            LastFailure = "no walkable out-of-sight spot for turret alert";
            return false;
        }

        float volume = HazardVolume();
        if (!StartHazardAudio(player, KindTurret, clip, template, point, 1f, volume))
        {
            return false;
        }

        lastKind = KindTurret;
        LastSource = point;
        LastSubtype = "turret";
        float actualDist = PhantomPlacement.FlatDistance(origin, point);
        LastDistance = actualDist;
        Telemetry.Event("PHANTOM_HAZARD", actualDist, Invariant($"turret alert {actualDist:F1}m {PhantomPlacement.Side(player, point)}"));
        return true;
    }

    private bool StartHazardAudio(PlayerControllerB player, byte hazardKind, AudioClip clip, AudioSource? template,
                                  Vector3 position, float pitch, float volume)
    {
        if (!PhantomAudio.TryClaim())
        {
            LastFailure = "phantom audio slot busy";
            return false;
        }
        if (!PhantomAudio.Run(PlayHazardRoutine(this, player, hazardKind, clip, template, position, pitch, volume)))
        {
            PhantomAudio.Release();
            LastFailure = "nothing to run audio on";
            return false;
        }
        return true;
    }

    private static IEnumerator PlayHazardRoutine(PhantomHazardSymptom owner, PlayerControllerB player, byte hazardKind, AudioClip clip,
                                                 AudioSource? template, Vector3 position, float pitch, float volume)
    {
        GameObject? host = null;
        SymptomTracker.EndReason endReason = SymptomTracker.EndReason.Completed;
        try
        {
            AudioSource source = PhantomAudio.CreateSource("Sanity.PhantomHazard", template, position, louder: true);
            host = source.gameObject;
            source.pitch = pitch;
            source.PlayOneShot(clip, volume);
            SpectatorSync.SendHazardSound(hazardKind, position, pitch, 1f);

            float tail = clip.length / Mathf.Max(0.1f, pitch) + 0.25f;
            for (float t = 0f; t < tail; t += Time.deltaTime)
            {
                yield return null;
                StartOfRound startOfRound = StartOfRound.Instance;
                if (player == null || player.isPlayerDead || !SanityMeter.OnMoon
                    || (startOfRound != null && startOfRound.shipIsLeaving))
                {
                    endReason = player == null || player.isPlayerDead ? SymptomTracker.EndReason.InterruptedDeath
                        : !SanityMeter.OnMoon ? SymptomTracker.EndReason.Teardown
                        : SymptomTracker.EndReason.InterruptedShip;
                    yield break;
                }
            }
        }
        finally
        {
            if (host != null)
            {
                Object.Destroy(host);
            }
            PhantomAudio.Release();
            SymptomTracker.End(owner, endReason);
        }
    }

    // Scaling volume down when PhantomLoudness < 1 ensures close landmine clicks right at the player's feet get
    // quieter too; values above 1 stretch distance falloff through PhantomAudio.CreateSource(..., louder: true).
    internal static float HazardVolume()
    {
        float loudness = PhantomAudio.Loudness != null ? Mathf.Clamp(PhantomAudio.Loudness.Value, 0.25f, 4f) : 1f;
        return Mathf.Clamp(loudness, 0.25f, 1f);
    }

    private static Vector3Int CellOf(Vector3 pos)
    {
        return new Vector3Int(
            Mathf.FloorToInt(pos.x / GridCellSize),
            Mathf.FloorToInt(pos.y / GridCellHeight),
            Mathf.FloorToInt(pos.z / GridCellSize));
    }

    private static void SampleLookedAtCells(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null)
        {
            return;
        }
        Vector3 eyePos = PlayerUtil.EyeOrigin(player);
        Vector3 forward = PlayerUtil.EyeForward(player);
        int walls = startOfRound.collidersAndRoomMask;

        StampLookRay(eyePos, forward, walls);
        StampLookRay(eyePos, Quaternion.AngleAxis(-SightRayAngle, Vector3.up) * forward, walls);
        StampLookRay(eyePos, Quaternion.AngleAxis(SightRayAngle, Vector3.up) * forward, walls);
    }

    private static void StampLookRay(Vector3 origin, Vector3 direction, int walls)
    {
        float maxDist = Physics.Raycast(origin, direction, out RaycastHit hit, SightSampleRange, walls, QueryTriggerInteraction.Ignore)
            ? hit.distance
            : SightSampleRange;
        for (float d = 2f; d <= maxDist; d += 2.5f)
        {
            Vector3Int cell = CellOf(origin + direction * d);
            if (SeenAt.ContainsKey(cell) || SeenAt.Count < MaxTrackedCells)
            {
                SeenAt[cell] = Time.time;
            }
        }
    }

    private static bool IsFreshGround(PlayerControllerB player)
    {
        if (SanityMeter.CurrentInsideTripSeconds < MinInsideSecondsForMine)
        {
            return false;
        }
        return FirstVisitedAt.TryGetValue(CellOf(player.transform.position), out float firstVisited)
            && Time.time - firstVisited <= FreshVisitSeconds;
    }

    private static bool IsUnknownSpot(Vector3 point)
    {
        Vector3Int cell = CellOf(point);
        if (FirstVisitedAt.ContainsKey(cell))
        {
            return false;
        }
        return !SeenAt.TryGetValue(cell, out float seen) || Time.time - seen > SeenMemorySeconds;
    }

    private static bool IsLookingDownAtFloor(PlayerControllerB player)
    {
        return PlayerUtil.EyeForward(player).y <= FloorLookDownDot;
    }

    private static bool IsLookingAtSpot(PlayerControllerB player, Vector3 spot)
    {
        Vector3 eyePos = PlayerUtil.EyeOrigin(player);
        Vector3 forward = PlayerUtil.EyeForward(player);
        if (forward.y <= FloorLookDownDot)
        {
            return true;
        }
        Vector3 toSpot = spot - eyePos;
        return toSpot.sqrMagnitude < 0.04f || Vector3.Angle(forward, toSpot.normalized) <= SpotLookAngle;
    }

    private static bool IsWalkingOnGround(PlayerControllerB player)
    {
        if (player.isClimbingLadder || player.inSpecialInteractAnimation)
        {
            return false;
        }
        if (player.thisController == null || !player.thisController.isGrounded)
        {
            return false;
        }
        return player.moveInputVector.sqrMagnitude > 0.04f && smoothSpeed >= MineMinSpeed;
    }

    // ---- Moon & interior pool check (matches RoundManager.SpawnMapObjects, never checks live instances) ----

    private static void EnsurePoolChecked(SelectableLevel level, RoundManager roundManager, int mapSeed)
    {
        int dungeonType = roundManager.currentDungeonType;
        if (cachedLevel == level && cachedDungeonType == dungeonType && cachedMapSeed == mapSeed
            && (poolReady || Time.time < nextPoolRetry))
        {
            return;
        }

        cachedLevel = level;
        cachedDungeonType = dungeonType;
        cachedMapSeed = mapSeed;
        mineAllowed = false;
        turretAllowed = false;
        minePressClip = null;
        mineTriggerClip = null;
        minePrefabAudio = null;
        turretDetectClip = null;
        turretPrefabAudio = null;

        bool hasSnapshot = spawnerSnapshotValid
            && spawnerSnapshotSeed == mapSeed
            && spawnerSnapshotLevel == level
            && spawnerSnapshotDungeonType == dungeonType;

        if (!hasSnapshot)
        {
            // Non-host client path: RoundManager.SpawnMapObjects only runs on the server, so RandomMapObject
            // spawners remain in the scene on clients.
            RandomMapObject[] spawners = Object.FindObjectsOfType<RandomMapObject>();
            if (spawners == null || spawners.Length == 0)
            {
                if (roundManager.dungeonCompletedGenerating)
                {
                    poolReady = true;
                }
                else
                {
                    poolReady = false;
                    nextPoolRetry = Time.time + PoolRetrySeconds;
                }
                return;
            }

            CapturedSpawnerPrefabs.Clear();
            CollectSpawnerPrefabs(spawners);
            spawnerSnapshotValid = true;
            spawnerSnapshotSeed = mapSeed;
            spawnerSnapshotLevel = level;
            spawnerSnapshotDungeonType = dungeonType;
        }

        poolReady = true;
        if (CapturedSpawnerPrefabs.Count == 0)
        {
            return;
        }

        if (level.indoorMapHazards != null && level.indoorMapHazards.Length > 0)
        {
            for (int i = 0; i < level.indoorMapHazards.Length; i++)
            {
                IndoorMapHazard hazard = level.indoorMapHazards[i];
                if (hazard == null || hazard.hazardType == null || hazard.hazardType.prefabToSpawn == null)
                {
                    continue;
                }
                if (dungeonType == 4 && !hazard.hazardType.allowInMineshaft)
                {
                    continue;
                }
                if (!CanCurveSpawn(hazard.numberToSpawn) || !CapturedSpawnerPrefabs.Contains(hazard.hazardType.prefabToSpawn))
                {
                    continue;
                }
                RegisterPrefab(hazard.hazardType.prefabToSpawn);
            }
            return;
        }

        // Legacy fallback only when indoorMapHazards is empty (older custom moons).
        if (level.spawnableMapObjects != null)
        {
            for (int i = 0; i < level.spawnableMapObjects.Length; i++)
            {
                SpawnableMapObject mapObj = level.spawnableMapObjects[i];
                if (mapObj == null || mapObj.prefabToSpawn == null)
                {
                    continue;
                }
                if (!CanCurveSpawn(mapObj.numberToSpawn) || !CapturedSpawnerPrefabs.Contains(mapObj.prefabToSpawn))
                {
                    continue;
                }
                RegisterPrefab(mapObj.prefabToSpawn);
            }
        }
    }

    private static void RegisterPrefab(GameObject prefab)
    {
        Landmine mine = prefab.GetComponentInChildren<Landmine>(true);
        if (mine != null && mine.minePress != null)
        {
            mineAllowed = true;
            minePressClip = mine.minePress;
            mineTriggerClip = mine.mineTrigger;
            minePrefabAudio = mine.mineAudio;
        }
        Turret turret = prefab.GetComponentInChildren<Turret>(true);
        if (turret != null && turret.detectPlayerSFX != null)
        {
            turretAllowed = true;
            turretDetectClip = turret.detectPlayerSFX;
            turretPrefabAudio = turret.mainAudio;
        }
    }

    private static bool TryFindAudioOnLevel(SelectableLevel level, byte hazardKind, out AudioClip? clip, out AudioSource? template)
    {
        clip = null;
        template = null;
        if (level.indoorMapHazards != null)
        {
            for (int i = 0; i < level.indoorMapHazards.Length; i++)
            {
                IndoorMapHazard hazard = level.indoorMapHazards[i];
                if (hazard != null && hazard.hazardType != null && hazard.hazardType.prefabToSpawn != null
                    && ExtractAudio(hazard.hazardType.prefabToSpawn, hazardKind, out clip, out template))
                {
                    return true;
                }
            }
        }
        if (level.spawnableMapObjects != null)
        {
            for (int i = 0; i < level.spawnableMapObjects.Length; i++)
            {
                SpawnableMapObject mapObj = level.spawnableMapObjects[i];
                if (mapObj != null && mapObj.prefabToSpawn != null
                    && ExtractAudio(mapObj.prefabToSpawn, hazardKind, out clip, out template))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool ExtractAudio(GameObject prefab, byte hazardKind, out AudioClip? clip, out AudioSource? template)
    {
        clip = null;
        template = null;
        if (hazardKind == KindLandmine)
        {
            Landmine mine = prefab.GetComponentInChildren<Landmine>(true);
            if (mine != null && mine.minePress != null)
            {
                clip = mine.minePress;
                template = mine.mineAudio;
                return true;
            }
        }
        else if (hazardKind == KindLandmineTrigger)
        {
            Landmine mine = prefab.GetComponentInChildren<Landmine>(true);
            if (mine != null && mine.mineTrigger != null)
            {
                clip = mine.mineTrigger;
                template = mine.mineAudio;
                return true;
            }
        }
        else if (hazardKind == KindTurret)
        {
            Turret turret = prefab.GetComponentInChildren<Turret>(true);
            if (turret != null && turret.detectPlayerSFX != null)
            {
                clip = turret.detectPlayerSFX;
                template = turret.mainAudio;
                return true;
            }
        }
        return false;
    }

    // Vanilla casts (int)numberToSpawn.Evaluate(u) for u in [0, 1); spawning is possible iff any value reaches >= 1.
    private static bool CanCurveSpawn(AnimationCurve? curve)
    {
        if (curve == null || curve.length == 0)
        {
            return false;
        }
        Keyframe[] keys = curve.keys;
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i].time >= 0f && keys[i].time <= 1f && keys[i].value >= 1f)
            {
                return true;
            }
        }
        for (int i = 0; i <= 10; i++)
        {
            if (curve.Evaluate(i * 0.1f) >= 1f)
            {
                return true;
            }
        }
        return false;
    }

    private static void CollectSpawnerPrefabs(RandomMapObject[]? spawners)
    {
        if (spawners == null)
        {
            return;
        }
        for (int i = 0; i < spawners.Length; i++)
        {
            RandomMapObject spawner = spawners[i];
            if (spawner == null || spawner.spawnablePrefabs == null)
            {
                continue;
            }
            for (int j = 0; j < spawner.spawnablePrefabs.Count; j++)
            {
                GameObject prefab = spawner.spawnablePrefabs[j];
                if (prefab != null)
                {
                    CapturedSpawnerPrefabs.Add(prefab);
                }
            }
        }
    }

    // ---- Overlap guard against real spawned hazards (never used for eligibility) ----

    private static bool HasTurretPlacement(PlayerControllerB player)
    {
        Vector3 origin = player.transform.position;
        Vector3 forward = PhantomPlacement.LookDirection(player);
        for (int i = -1; i <= 1; i++)
        {
            Vector3 dir = Quaternion.AngleAxis(180f + i * 45f, Vector3.up) * forward;
            if (!PhantomPlacement.TrySample(origin, origin + dir * 4.5f, 2f, 2.5f, out Vector3 floor))
            {
                continue;
            }
            Vector3 candidate = floor + Vector3.up * TurretHeight;
            if (PhantomPlacement.AngleFromLook(player, candidate) >= TurretMinBehindAngle
                && IsUnknownSpot(candidate) && !NearRealTurret(candidate, RealTurretPointGuardRadius))
            {
                return true;
            }
        }
        return false;
    }

    private static void EnsureLiveHazards(bool allowRescan)
    {
        if (liveHazardsScannedThisMoon && (!allowRescan || Time.time < nextLiveScan))
        {
            return;
        }
        liveHazardsScannedThisMoon = true;
        nextLiveScan = Time.time + LiveHazardCacheSeconds;
        liveMines = Object.FindObjectsOfType<Landmine>();
        liveTurrets = Object.FindObjectsOfType<Turret>();
    }

    private static bool NearRealMine(Vector3 point)
    {
        for (int i = 0; i < liveMines.Length; i++)
        {
            Landmine mine = liveMines[i];
            if (mine != null && !mine.hasExploded && Vector3.Distance(point, mine.transform.position) <= RealMineGuardRadius)
            {
                return true;
            }
        }
        return false;
    }

    private static bool NearRealTurret(Vector3 point, float radius)
    {
        for (int i = 0; i < liveTurrets.Length; i++)
        {
            Turret turret = liveTurrets[i];
            if (turret != null && turret.turretActive && Vector3.Distance(point, turret.transform.position) <= radius)
            {
                return true;
            }
        }
        return false;
    }
}
