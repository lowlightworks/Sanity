using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.AI;
using static System.FormattableString;

namespace Sanity.Symptoms;

// The Presence: an unseen person shadowing you through the facility or outside in the dark (15-28 s).
// Purely human/environmental (never imitates monsters): floor-accurate footsteps, dragging steps, gear foley,
// 3D walkie/flashlight clicks, and real-world audio at nearby unseen doors, vents, steam valves, and powered bulbs.
//   - Immediate opening cue (0.1-0.3 s) so the first moments hook immediately.
//   - Flanking & pace-matched stalking across shifting personality waves (Cautious, Stalker, Surging).
//   - "One step too late": sudden stops trigger 1 extra step 0.25-0.45 s later, then silence.
//   - Retreating steps on turn: looking toward it triggers 4-6 brisk retreating steps around cover (max 2/episode),
//     optionally punctuated by a door creak or localized bulb flicker. Never freezes invisibly in open view.
//   - Breaking climax: 3-beat choreographed coroutine (local flicker + closing sprint -> PhantomHit or shove whiff ->
//     PhantomDread fear spike) with a single SanityDirector.Peak("presence") at the end.
internal sealed partial class PresenceSymptom : Symptom
{
    internal enum FoleyKind : byte
    {
        DragFoot = 0,
        Jump = 1,
        LandSoft = 2,
        Grab = 3,
        Shove = 4,
        SteelDoorOpen = 5,
        SteelDoorClose = 6,
        WoodDoorOpen = 7,
        WoodDoorClose = 8,
        CreakDoorMetal = 9,
        CreakDoorWood = 10,
        ShutDoorMetal = 11,
        ShutDoorWood = 12,
        WaterSplash = 13,
        VentCrawl = 14,
        ValveTwist = 15,
        ValveCrack = 16,
        FlashlightClick = 17,
        WalkieStart = 18,
        WalkieStop = 19,
        DoorRattle = 20,
    }

    private enum Personality
    {
        Cautious,
        Stalker,
        Surging,
    }

    private enum Wave
    {
        Observe,
        Stalk,
        Surge,
    }

    private enum State
    {
        Active,
        LateStepHold,
        Retreat,
        Withdraw,
        Climax,
    }

    private const float CooldownSeconds = 210f;
    private const float TeammateRadius = 8f;
    private const float SeenRange = 30f;
    private const float RepathSeconds = 0.35f;
    private const float TurnAngle = 55f;
    private const float TurnMaxDistance = 22f;
    private const int MaxTurnRetreats = 2;
    private const float RunSpeed = 6.2f;
    private const float WalkStride = 1.65f;
    private const float RunStride = 2.4f;
    private const float MinWalkStepGap = 0.38f;
    private const float MinRunStepGap = 0.22f;
    private const float FlickerRadius = 9f;
    private const float FlickerGap = 10f;
    private const int MaxFlickers = 3;

    private static PresenceSymptom? instance;

    // Player pace tracking.
    private static float playerSpeed;
    private static float recentPeakSpeed;
    private static float observedWalkSpeed = 4.6f;
    private static float observedSprintSpeed = 9.5f;
    private static Vector3 lastPlayerPosition;
    private static bool hasLastPosition;

    // Active episode state.
    private static bool active;
    private static int episodeId;
    private static float endedAt = -9999f;
    private static Personality personality;
    private static Wave wave;
    private static State state;
    private static Vector3 position;
    private static bool inside;
    private static bool navAnchored;
    private static float startedAt;
    private static float endsAt;
    private static float nextWaveAt;
    private static float nextRepath;
    private static float nextGoalAt;
    private static float nextEnvCueAt;
    private static float pauseUntil;
    private static float flankSide = 1f;
    private static Vector3 goalPoint;
    private static bool hasGoal;
    private static string withdrawReason = "";

    // Navigation & footsteps.
    private static readonly NavMeshPath Path = new NavMeshPath();
    private static Vector3[] corners = System.Array.Empty<Vector3>();
    private static int corner;
    private static float strideMoved;
    private static float lastStepAt = -9999f;
    private static int resolvedSurface;
    private static Vector3 lastSurfacePos;
    private static bool hasResolvedSurface;

    // Sight, turn, and stop-late tracking.
    private static bool hasPlayedAudio;
    private static float lastAudioAt = -9999f;
    private static int turnRetreats;
    private static int retreatStepsLeft;
    private static int retreatStepsTaken;
    private static float retreatEndsAt;
    private static bool retreatPunctuated;
    private static float lateStepAt = -1f;
    private static float lateStepHoldUntil = -1f;
    private static float lastLateStepAt = -9999f;
    private static bool lateStepPlayed;

    // Environmental cooldowns.
    private static int flickers;
    private static float lastFlicker = -9999f;
    private static float lastDoorAt = -9999f;
    private static int doorCues;
    private static float lastVentAt = -9999f;
    private static int ventCues;
    private static float lastValveAt = -9999f;
    private static int valveCues;

    // Audio sources & cached vanilla assets.
    private static AudioSource? feet;
    private static readonly List<GameObject> TransientAudio = new List<GameObject>();

    // Per-round cached scene fixtures & prefab clips (refreshed lazily when map seed changes).
    private static int cachedSeed = -1;
    private static DoorLock[] cachedDoors = System.Array.Empty<DoorLock>();
    private static EntranceTeleport[] cachedEntrances = System.Array.Empty<EntranceTeleport>();
    private static SteamValveHazard[] cachedValves = System.Array.Empty<SteamValveHazard>();
    private static bool cachedItemClips;
    private static AudioClip[]? flashlightClips;
    private static AudioSource? flashlightTemplate;
    private static AudioClip[]? walkieStartClips;
    private static AudioClip[]? walkieStopClips;
    private static AudioSource? walkieTemplate;

    private static GameObject? marker;
    private static Material? markerMaterial;

    internal PresenceSymptom()
    {
        instance = this;
    }

    internal override string Name => "Presence";

    internal override string ConfigKey => "Presence";

    internal override string Family => "sound";

    internal override SanityTier MinTier => SanityTier.Uneasy;

    internal override float BaseWeight => 0.55f;

    internal override float RecoverySeconds => 240f;

    internal override float MaxActiveSeconds => 45f;

    internal static bool Active => active;

    internal static Vector3 CurrentPosition => position;

    internal static float DistanceTo(Vector3 point) => Vector3.Distance(point, position);

    internal static string LastNotes { get; private set; } = "";

    internal override string RunningState(PlayerControllerB player) => active ? DebugState(player) : "";

    internal override string CantPlayReason(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.footstepSurfaces == null || RoundManager.Instance == null)
        {
            return "no round";
        }
        if (active)
        {
            return "already here";
        }
        if (Time.time - endedAt < CooldownSeconds)
        {
            return Invariant($"cooldown: {CooldownSeconds - (Time.time - endedAt):F0} s left");
        }
        if (!player.isInsideFactory)
        {
            return "not inside";
        }
        if (player.isInHangarShipRoom)
        {
            return "in ship";
        }
        if (PhantomAudio.IsPlaying)
        {
            return "already playing";
        }
        float teammate = NearestTeammate(player, startOfRound);
        if (teammate >= 0f && teammate <= TeammateRadius * 1.5f)
        {
            return Invariant($"teammate close: {teammate:F0} m (needs over {TeammateRadius * 1.5f:F0})");
        }
        return "";
    }

    internal override bool TryPlay(PlayerControllerB player, SanityTier tier)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || active)
        {
            LastFailure = "not now";
            return false;
        }

        EnsureSceneCaches(startOfRound);

        if (!TrySpawnPoint(player, startOfRound, tier, out Vector3 start, out bool isNav))
        {
            LastFailure = "no hidden floor near you";
            return false;
        }
        if (!PhantomAudio.TryClaim())
        {
            LastFailure = "a phantom sound is playing";
            return false;
        }

        active = true;
        episodeId++;
        position = start;
        navAnchored = isNav;
        inside = player.isInsideFactory;
        startedAt = Time.time;
        float duration = tier == SanityTier.Breaking ? Random.Range(20f, 28f)
            : tier == SanityTier.Disturbed ? Random.Range(18f, 25f)
            : Random.Range(15f, 21f);
        endsAt = Time.time + duration;

        personality = PickPersonality(tier);
        wave = personality == Personality.Cautious ? Wave.Observe : Wave.Stalk;
        state = State.Active;
        nextWaveAt = Time.time + Random.Range(4.5f, 7.5f);
        nextRepath = 0f;
        nextGoalAt = 0f;
        nextEnvCueAt = Time.time + Random.Range(2.5f, 4.5f);
        pauseUntil = 0f;
        flankSide = Random.value < 0.5f ? 1f : -1f;
        hasGoal = false;
        withdrawReason = "";

        corners = System.Array.Empty<Vector3>();
        corner = 0;
        strideMoved = 0f;
        lastStepAt = -9999f;
        hasResolvedSurface = false;

        hasPlayedAudio = false;
        lastAudioAt = -9999f;
        turnRetreats = 0;
        retreatStepsLeft = 0;
        retreatStepsTaken = 0;
        retreatEndsAt = 0f;
        retreatPunctuated = false;
        lateStepAt = -1f;
        lateStepHoldUntil = -1f;
        lastLateStepAt = -9999f;
        lateStepPlayed = false;

        flickers = 0;
        lastFlicker = -9999f;
        lastDoorAt = -9999f;
        doorCues = 0;
        lastVentAt = -9999f;
        ventCues = 0;
        lastValveAt = -9999f;
        valveCues = 0;

        LastNotes = "";

        AudioSource? feetTemplate = PhantomStepsSymptom.FootstepTemplate(player, startOfRound);
        feet = PhantomAudio.CreateSource("Sanity.Presence", feetTemplate, position);
        LastSource = position;
        LastSubtype = personality.ToString().ToLowerInvariant();

        int id = episodeId;
        if (!PhantomAudio.Run(OpeningBeatCoroutine(player, id)))
        {
            End("no audio host");
            LastFailure = "nothing to run it on";
            return false;
        }

        float dist = Vector3.Distance(player.transform.position, position);
        Telemetry.Event("PRESENCE", dist, Invariant(
            $"person ({personality}/{wave}) {dist:F0}m {PhantomPlacement.Side(player, position)} nav={(navAnchored ? 1 : 0)} for {duration:F0}s"));
        return true;
    }

    internal override void Watch(PlayerControllerB player)
    {
        Vector3 here = player.transform.position;
        if (hasLastPosition && Time.deltaTime > 0f)
        {
            Vector3 delta = here - lastPlayerPosition;
            delta.y = 0f;
            float instant = delta.magnitude < 4f ? delta.magnitude / Time.deltaTime : playerSpeed;
            if (delta.magnitude < 4f)
            {
                if (!player.isSprinting && instant > 1.8f && instant < 9f)
                {
                    observedWalkSpeed = Mathf.Clamp(Mathf.Lerp(observedWalkSpeed, instant, 1f - Mathf.Exp(-Time.deltaTime / 2f)), 3.8f, 8.0f);
                }
                else if (player.isSprinting && instant > 5.0f && instant < 18f)
                {
                    observedSprintSpeed = Mathf.Clamp(Mathf.Lerp(observedSprintSpeed, instant, 1f - Mathf.Exp(-Time.deltaTime / 1.5f)), 7.5f, 16.0f);
                }
            }
            playerSpeed = Mathf.Lerp(playerSpeed, instant, 1f - Mathf.Exp(-Time.deltaTime / 0.25f));
            if (instant >= recentPeakSpeed)
            {
                recentPeakSpeed = instant;
            }
            else
            {
                recentPeakSpeed = Mathf.Lerp(recentPeakSpeed, instant, 1f - Mathf.Exp(-Time.deltaTime / 0.45f));
            }
        }
        lastPlayerPosition = here;
        hasLastPosition = true;

        if (active)
        {
            Run(player);
        }
        UpdateMarker();
    }

    internal override void ResetDay()
    {
        if (active)
        {
            End("day ended");
        }
        hasLastPosition = false;
        playerSpeed = 0f;
        recentPeakSpeed = 0f;
        observedWalkSpeed = 4.6f;
        observedSprintSpeed = 9.5f;
        endedAt = -9999f;
        cachedSeed = -1;
        cachedDoors = System.Array.Empty<DoorLock>();
        cachedEntrances = System.Array.Empty<EntranceTeleport>();
        cachedValves = System.Array.Empty<SteamValveHazard>();
    }

    internal static string DebugState(PlayerControllerB player)
    {
        if (!active)
        {
            float cool = CooldownSeconds - (Time.time - endedAt);
            return cool > 0f ? Invariant($"gone (cooldown {cool:F0} s)") : "gone";
        }
        return Invariant($"{personality}/{wave}/{state}, {Vector3.Distance(player.transform.position, position):F1} m {PhantomPlacement.Side(player, position)}, {Mathf.Max(0f, endsAt - Time.time):F0} s left");
    }

    // ---- Main update loop ----

    private static void Run(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        string why = player.isPlayerDead ? "died"
            : !SanityMeter.OnMoon ? "left the moon"
            : player.isInHangarShipRoom ? "entered ship"
            : player.isInsideFactory != inside ? "changed area"
            : startOfRound == null ? "no round"
            : "";
        if (why.Length > 0)
        {
            End(why);
            return;
        }

        if (state == State.Climax)
        {
            return;
        }

        float teammate = NearestTeammate(player, startOfRound!);
        if (state != State.Withdraw && teammate >= 0f && teammate <= TeammateRadius)
        {
            BeginWithdraw("company came");
        }
        if (state != State.Withdraw && (Time.time >= endsAt || SanityMeter.Tier == SanityTier.Calm))
        {
            BeginWithdraw("time's up");
        }

        float distance = Vector3.Distance(player.transform.position, position);
        if (state == State.Withdraw)
        {
            if (distance > 22f || Time.time >= endsAt + 12f)
            {
                End("withdrew");
                return;
            }
            MoveAlongPath(player, distance, walk: true);
            return;
        }

        // Dynamic wave shifts + two-way Breaking adaptation (never a one-way ratchet).
        UpdateWave(SanityMeter.Tier);

        // Breaking climax trigger: once at Breaking after 6.5 s and close enough (or late in episode).
        if (SanityMeter.Tier == SanityTier.Breaking && Time.time - startedAt >= 6.5f
            && (distance <= 6.5f || Time.time >= endsAt - 4.5f))
        {
            int id = episodeId;
            if (PhantomAudio.Run(ClimaxCoroutine(player, id)))
            {
                state = State.Climax;
                Note("breaking climax started");
                return;
            }
        }

        // Turn toward it after hearing it: 4-6 retreating steps toward unseen cover (max 2 turns).
        if (state == State.Active && hasPlayedAudio && Time.time - lastAudioAt <= 3.0f
            && PhantomPlacement.AngleFromLook(player, position) < TurnAngle && distance < TurnMaxDistance)
        {
            if (turnRetreats < MaxTurnRetreats)
            {
                StartTurnRetreat(player, distance);
            }
            else if (Seen(player, distance))
            {
                BreakLosOrEnd(player, distance);
                return;
            }
        }

        // Active retreat on turn.
        if (state == State.Retreat)
        {
            RunRetreat(player, distance);
            return;
        }

        // Never freeze invisibly in open sight.
        if (Seen(player, distance))
        {
            BreakLosOrEnd(player, distance);
            return;
        }

        // "One step too late" when player stops abruptly from >1.5 m/s to <0.5 m/s.
        if (state == State.Active && hasPlayedAudio && Time.time - lastAudioAt <= 2.2f
            && Time.time - lastLateStepAt >= 5f && recentPeakSpeed > 1.5f && playerSpeed < 0.5f)
        {
            state = State.LateStepHold;
            lateStepAt = Time.time + Random.Range(0.25f, 0.45f);
            lateStepHoldUntil = lateStepAt + Random.Range(1.2f, 2.2f);
            lateStepPlayed = false;
            recentPeakSpeed = 0f;
            lastLateStepAt = Time.time;
            return;
        }

        if (state == State.LateStepHold)
        {
            if (!lateStepPlayed && Time.time >= lateStepAt)
            {
                lateStepPlayed = true;
                PlaySingleStep(player, sprinting: false);
                Note("one step too late");
            }
            if (Time.time >= lateStepHoldUntil)
            {
                state = State.Active;
                hasGoal = false;
            }
            return;
        }

        // Periodic environmental & human foley cues while unseen.
        if (Time.time >= nextEnvCueAt)
        {
            nextEnvCueAt = Time.time + Random.Range(3.0f, 5.5f);
            TryEnvironmentOrFoley(player, distance);
        }

        if (Time.time >= pauseUntil)
        {
            MoveAlongPath(player, distance, walk: wave != Wave.Surge);
        }
    }

    private static void UpdateWave(SanityTier tier)
    {
        if (tier == SanityTier.Breaking && Time.time - startedAt >= 6.5f)
        {
            wave = Wave.Surge;
            return;
        }
        if (wave == Wave.Surge && tier < SanityTier.Breaking && personality != Personality.Surging)
        {
            wave = Wave.Stalk;
        }
        if (Time.time < nextWaveAt)
        {
            return;
        }

        if (personality == Personality.Cautious)
        {
            wave = wave == Wave.Observe ? Wave.Stalk : Wave.Observe;
            nextWaveAt = Time.time + Random.Range(4.5f, 7.5f);
        }
        else if (personality == Personality.Stalker)
        {
            wave = wave == Wave.Stalk ? Wave.Observe : Wave.Stalk;
            nextWaveAt = Time.time + Random.Range(4.5f, 7f);
        }
        else
        {
            if (wave == Wave.Surge)
            {
                wave = Wave.Observe;
                nextWaveAt = Time.time + Random.Range(3.5f, 5.5f);
            }
            else
            {
                wave = tier >= SanityTier.Disturbed ? Wave.Surge : Wave.Stalk;
                nextWaveAt = Time.time + (wave == Wave.Surge ? Random.Range(1.8f, 3.2f) : Random.Range(3.5f, 5.5f));
            }
        }
        Note("wave: " + wave);
    }

    // ---- Opening beat & retreating / sight ----

    private static IEnumerator OpeningBeatCoroutine(PlayerControllerB player, int id)
    {
        float delay = Random.Range(0.1f, 0.3f);
        for (float t = 0f; t < delay; t += Time.deltaTime)
        {
            yield return null;
            if (!active || id != episodeId || player == null || player.isPlayerDead || !SanityMeter.OnMoon)
            {
                yield break;
            }
        }
        if (state != State.Active)
        {
            yield break;
        }

        bool playedEnv = false;
        if (!navAnchored || Random.value < 0.35f)
        {
            playedEnv = TryOpeningEnvCue(player);
        }
        if (!playedEnv)
        {
            PlaySingleStep(player, sprinting: false);
            for (int i = 0; i < 2; i++)
            {
                float stepGap = Random.Range(0.36f, 0.48f);
                for (float t = 0f; t < stepGap; t += Time.deltaTime)
                {
                    yield return null;
                    if (!active || id != episodeId || state != State.Active || player == null || player.isPlayerDead)
                    {
                        yield break;
                    }
                }
                NudgeTowardCoverOrSide(player, 0.7f);
                PlaySingleStep(player, sprinting: false);
            }
            Note("opening steps");
        }
    }

    private static void StartTurnRetreat(PlayerControllerB player, float distance)
    {
        turnRetreats++;
        state = State.Retreat;
        retreatStepsLeft = Random.Range(4, 7);
        retreatStepsTaken = 0;
        retreatEndsAt = Time.time + 2.6f;
        retreatPunctuated = false;
        flankSide = -flankSide;

        if (TryPickRetreatPoint(player, out Vector3 target))
        {
            goalPoint = target;
            hasGoal = true;
            ComputePath(target);
        }
        else
        {
            Vector3 away = PhantomPlacement.Flat(position - player.transform.position);
            if (away == Vector3.zero)
            {
                away = -PhantomPlacement.LookDirection(player);
            }
            goalPoint = position + away * 10f;
            hasGoal = true;
            ComputePath(goalPoint);
        }
        PlaySingleStep(player, sprinting: true);
        retreatStepsLeft--;
        retreatStepsTaken++;
        Note(Invariant($"retreating on turn ({turnRetreats}/{MaxTurnRetreats}, {distance:F1}m)"));
    }

    private static void RunRetreat(PlayerControllerB player, float distance)
    {
        if (!retreatPunctuated && Time.time >= retreatEndsAt - 1.8f)
        {
            retreatPunctuated = true;
            if (Random.value < 0.55f)
            {
                if (!TryDoorOrEntranceCue(player, nearbyOnly: true) && inside)
                {
                    TryLocalFlicker(player);
                }
            }
        }

        MoveAlongPath(player, distance, walk: false, forceRetreat: true);
        if (retreatStepsLeft <= 0 || Time.time >= retreatEndsAt
            || (!Seen(player, distance) && retreatStepsTaken >= 2 && (distance > 8.5f || Vector3.Distance(position, goalPoint) <= 1.2f)))
        {
            if (Seen(player, distance))
            {
                BreakLosOrEnd(player, distance);
                return;
            }
            if (personality == Personality.Cautious && turnRetreats >= MaxTurnRetreats && Random.value < 0.5f)
            {
                BeginWithdraw("retreated off");
                return;
            }
            state = State.Active;
            hasGoal = false;
            pauseUntil = Time.time + Random.Range(0.8f, 1.5f);
        }
    }

    private static void BreakLosOrEnd(PlayerControllerB player, float distance)
    {
        if (distance < 15f && TryPickRetreatPoint(player, out Vector3 cover))
        {
            position = cover;
            corners = System.Array.Empty<Vector3>();
            hasGoal = false;
            PlaySingleStep(player, sprinting: true);
            pauseUntil = Time.time + Random.Range(1.0f, 1.8f);
            Note("ducked out of sight");
            return;
        }
        End("spotted in open");
    }

    // ---- Breaking 3-beat climax coroutine ----

    private static IEnumerator ClimaxCoroutine(PlayerControllerB player, int id)
    {
        // Beat 1 (0.0-1.3 s): Localized light flicker + closing sprint behind you.
        if (player == null || player.isPlayerDead || !SanityMeter.OnMoon)
        {
            End("aborted climax");
            yield break;
        }

        if (player.isInsideFactory)
        {
            string flick = FlickerSymptom.FlickNow(player, SanityTier.Breaking);
            if (flick.Length > 0)
            {
                TryLocalFlicker(player, force: true);
            }
        }

        float startDist = Mathf.Clamp(Vector3.Distance(player.transform.position, position), 3.5f, 6.5f);
        const int sprintSteps = 4;
        for (int i = 0; i < sprintSteps; i++)
        {
            if (!active || id != episodeId || player == null || player.isPlayerDead || !SanityMeter.OnMoon || player.isInHangarShipRoom)
            {
                End("aborted climax");
                yield break;
            }
            float tFrac = (float)(i + 1) / sprintSteps;
            float dist = Mathf.Lerp(startDist, 1.4f, tFrac);
            Vector3 look = PhantomPlacement.LookDirection(player);
            Vector3 stepPos = player.transform.position - look * dist;
            if (NavMesh.SamplePosition(stepPos, out NavMeshHit hit, 1.5f, NavMesh.AllAreas))
            {
                stepPos = hit.position;
            }
            position = stepPos;
            PlaySingleStep(player, sprinting: true);

            for (float t = 0f; t < 0.28f; t += Time.deltaTime)
            {
                yield return null;
                if (!active || id != episodeId || player == null || player.isPlayerDead || !SanityMeter.OnMoon)
                {
                    End("aborted climax");
                    yield break;
                }
            }
        }

        // Beat 2 (~1.4 s): PhantomHit as "a person", or shove-whiff + camera shake fallback.
        bool hitLanded = false;
        if (SanityDirector.Find("PhantomHit") is PhantomHitSymptom hitSymptom && hitSymptom.CanHitAs(player, PhantomHitSymptom.Person))
        {
            hitLanded = hitSymptom.Start(player, SanityTier.Breaking, withCause: false, why: "the presence, right behind you", PhantomHitSymptom.Person);
        }
        if (!hitLanded)
        {
            Vector3 shovePos = player.transform.position - PhantomPlacement.LookDirection(player) * 1.2f + Vector3.up * 1.2f;
            PlayFoley(FoleyKind.Shove, shovePos, Random.Range(0.92f, 1.06f), 0.95f);
            HUDManager hud = HUDManager.Instance;
            if (hud != null)
            {
                hud.ShakeCamera(ScreenShakeType.Small);
            }
        }

        // Beat 3 (~1.65 s): Dread fear spike (bypassing Peak("dread")) + audio tail -> single Peak("presence").
        for (float t = 0f; t < 0.25f; t += Time.deltaTime)
        {
            yield return null;
            if (!active || id != episodeId || player == null || player.isPlayerDead || !SanityMeter.OnMoon)
            {
                End("aborted climax");
                yield break;
            }
        }

        if (SanityDirector.Find("PhantomDread") is PhantomDreadSymptom dread && dread.Enabled)
        {
            dread.TriggerFromPresence(player);
        }

        for (float t = 0f; t < 1.2f; t += Time.deltaTime)
        {
            yield return null;
            if (!active || id != episodeId)
            {
                yield break;
            }
            if (player == null || player.isPlayerDead || !SanityMeter.OnMoon || !Plugin.ModEnabled.Value)
            {
                End("aborted climax");
                yield break;
            }
        }

        Note(hitLanded ? "climax: flicker+sprint+hit+dread" : "climax: flicker+sprint+shove+dread");
        SanityDirector.Peak("presence");
        End("climax");
    }

    // ---- Bookkeeping & cleanup ----

    private static Personality PickPersonality(SanityTier tier)
    {
        float r = Random.value;
        if (tier == SanityTier.Uneasy)
        {
            return r < 0.6f ? Personality.Cautious : Personality.Stalker;
        }
        if (tier == SanityTier.Disturbed)
        {
            return r < 0.25f ? Personality.Cautious : r < 0.80f ? Personality.Stalker : Personality.Surging;
        }
        return r < 0.10f ? Personality.Cautious : r < 0.45f ? Personality.Stalker : Personality.Surging;
    }

    private static float WalkPace(PlayerControllerB player)
    {
        return Mathf.Clamp(Mathf.Max(player.movementSpeed, observedWalkSpeed), 3.8f, 8.0f);
    }

    private static float SprintPace(PlayerControllerB player)
    {
        return Mathf.Clamp(Mathf.Max(WalkPace(player) * 1.9f, observedSprintSpeed * 0.92f), 7.5f, 15.0f);
    }

    private static void BeginWithdraw(string why)
    {
        if (state == State.Withdraw)
        {
            return;
        }
        state = State.Withdraw;
        withdrawReason = why;
        endsAt = Time.time;
        hasGoal = false;
        Note("withdraw (" + why + ")");
    }

    private static void Note(string what)
    {
        Telemetry.Event("PRESENCE_EVENT", Time.time - startedAt, what);
        LastNotes = Invariant($"{Time.time - startedAt:F0}s {what}") + (LastNotes.Length > 0 ? " | " + LastNotes : "");
        if (LastNotes.Length > 160)
        {
            LastNotes = LastNotes.Substring(0, 160);
        }
    }

    private static void End(string why)
    {
        if (!active)
        {
            return;
        }
        active = false;
        episodeId++;
        endedAt = Time.time;
        UpdateMarker();

        if (feet != null)
        {
            Object.Destroy(feet.gameObject);
            feet = null;
        }
        for (int i = TransientAudio.Count - 1; i >= 0; i--)
        {
            if (TransientAudio[i] != null)
            {
                Object.Destroy(TransientAudio[i]);
            }
        }
        TransientAudio.Clear();

        PhantomAudio.Release();
        if (instance != null)
        {
            instance.SecondsSincePlayed = 0f;
            SymptomTracker.EndReason endReason = why.Contains("died") ? SymptomTracker.EndReason.InterruptedDeath
                : why.Contains("area") ? SymptomTracker.EndReason.InterruptedArea
                : why.Contains("ship") ? SymptomTracker.EndReason.InterruptedShip
                : why.Contains("spotted") ? SymptomTracker.EndReason.PlayerLooked
                : why == "climax" || why == "withdrew" ? SymptomTracker.EndReason.Completed
                : SymptomTracker.EndReason.Teardown;
            SymptomTracker.End(instance, endReason);
        }
        string shortOut = why == "climax" ? (LastNotes.Contains("hit+dread") ? "climax_hit" : "climax_shove")
            : why.Contains("climax") ? "climax_abort"
            : why.Contains("spotted") ? "spotted"
            : why == "withdrew" ? (withdrawReason.Contains("company") ? "company" : withdrawReason.Contains("retreat") ? "retreated" : "timeout")
            : why.Contains("died") ? "died"
            : why.Contains("area") ? "area"
            : why.Contains("ship") ? "ship"
            : "ended";
        DayStats.NoteEventOutcome("Presence", Invariant($"{shortOut}:t{turnRetreats}:d{(int)(Time.time - startedAt)}"));
        Telemetry.Event("PRESENCE_END", Time.time - startedAt, Invariant($"{why} after {Time.time - startedAt:F1}s, turns={turnRetreats}"));
    }

    private static float NearestTeammate(PlayerControllerB player, StartOfRound startOfRound)
    {
        float best = -1f;
        if (startOfRound.allPlayerScripts == null)
        {
            return best;
        }
        for (int i = 0; i < startOfRound.allPlayerScripts.Length; i++)
        {
            PlayerControllerB other = startOfRound.allPlayerScripts[i];
            if (other == null || other == player || !other.isPlayerControlled || other.isPlayerDead)
            {
                continue;
            }
            float distance = Vector3.Distance(player.transform.position, other.transform.position);
            if (best < 0f || distance < best)
            {
                best = distance;
            }
        }
        return best;
    }
}
