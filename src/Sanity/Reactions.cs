using System.Collections.Generic;
using System.Text;
using GameNetcodeStuff;
using Sanity.Symptoms;
using UnityEngine;
using static System.FormattableString;

namespace Sanity;

// Reaction probes: did a symptom change what the player did, beyond chance?
//
// Method. Every symptom that plays opens a probe: an observation window (6 s; 20 s for walkie replies) with the 3 s
// before it as the baseline. The SAME detector also runs at random CONTROL moments (on average every 40 s, only after
// 10 s without any symptom, discarded if a symptom lands inside the window), each with a made-up source direction
// behind or beside you, like a phantom's. Whatever the detector catches at control moments is the base rate of random
// matches (people turn, stop and scan on their own all the time); a symptom's effect is its rate minus the control
// rate (analyze.py: the lift, with a 95% interval, by place and movement). Windows with real fear, real damage, a
// teammate's death, another symptom, the debug menu or the end of the day are flagged as confounded and left out.
//
// What each probe records (key=value, see REACTION rows):
//   turned / turn_s   directional probes: your view came within 30 degrees of the source, which started 90+ away
//   looked            all probes: within 1.5 s, turned 90+ deg from start, jerked 120+ deg in 0.5 s, or swept 150+ deg total
//   yaw_b / yaw_a     head-turn rate (deg/s) in the 3 s before / the 3 s after
//   v_b / v_a         speed (m/s) in the 3 s before / the 3 s after
//   stopped           moving at 2+ m/s before, below 0.6 m/s within 3 s
//   sprinted          not sprinting at the start, sprinting within 3 s
//   scan / use        pressed scan / use within the window
//   walkie            pressed your walkie within 20 s (only counted when you carry a powered walkie: has_walkie)
//   away / toward     directional: moved 2+ m away from / toward the source within 4 s
// Context: place, company, moving, tier, fear, light on, walkie carried.
internal static class Reactions
{
    private const float Window = 6f;
    private const float WalkieWindow = 20f;
    private const float AfterSeconds = 3f;
    private const float BinSeconds = 0.1f;
    private const int Bins = 30;                     // 3 s of history
    private const int LookBins = 15;                 // 1.5 s sliding window for peak rotation
    private const float ControlMeanGap = 40f;
    private const float ControlQuietBefore = 10f;
    private const float TwinCooldownSeconds = 30f;
    private const float SlowShipWindowSeconds = 30f;
    private const float PreConfoundSeconds = 3f;
    private const float TurnCone = 30f;
    private const float TurnStartMin = 90f;
    private const float LookAroundSeconds = 1.5f;
    private const float LookAroundAngle = 90f;
    private const float JoltSeconds = 0.5f;
    private const float JoltRotation = 120f;
    private const float LookAroundTotalRot = 150f;
    private const float StopFrom = 2f;
    private const float StopTo = 0.6f;
    private const float MoveMetres = 2f;

    private sealed class Probe
    {
        internal object? StatsSound;   // the anonymous stats' record of this phantom sound, if it is one
        internal object? StatsEvent;   // the anonymous stats' timeline event record for this symptom
        internal bool Real;
        internal bool IsTwin;
        internal string Name = "";
        internal string Gait = "still";
        internal bool Company;
        internal bool LightOn;
        internal float T0;
        internal bool Directional;
        internal bool Occluded;
        internal Vector3 Source;
        internal float StartAngle;
        internal float MinAngle;
        internal float StartYaw;
        internal float PreRot;
        internal float PeakRot;
        internal float RotShort;
        internal bool Turned;
        internal bool LookedAround;
        internal float TurnTime = -1f;
        internal float YawBefore;
        internal float SpeedBefore;
        internal float YawAfter;
        internal float DistAfter;
        internal bool Stopped;
        internal bool Sprinted;
        internal bool SprintingAtStart;
        internal bool Scan;
        internal bool Use;
        internal bool Walkie;
        internal bool HasWalkie;
        internal bool Away;
        internal bool Toward;
        internal bool Moved;
        internal Vector3 StartPos;
        internal string Place = "outside";
        internal bool BelowCalm;
        internal string Confound = "";
        internal string Context = "";
    }

    private sealed class SlowTracker
    {
        internal object? StatsEvent;
        internal float T0;
        internal float StartDist;
    }

    private static readonly List<Probe> Open = new List<Probe>();
    private static readonly List<SlowTracker> SlowTrackers = new List<SlowTracker>();
    private static readonly float[] YawBins = new float[Bins];
    private static readonly float[] DistBins = new float[Bins];
    private static readonly float[] RotBins = new float[Bins];
    private static readonly Dictionary<string, float> LastTwinAt = new Dictionary<string, float>();
    private static int bin;
    private static float binTime;
    private static float lastYaw;
    private static bool hasYaw;
    private static Quaternion lastRot;
    private static bool hasRot;
    private static Vector3 lastPos;
    private static bool hasPos;
    private static float smoothSpeed;
    private static float nextControl = -1f;
    private static readonly StringBuilder Text = new StringBuilder(400);

    // A symptom played (natural, armed, chained): open a real probe. source = where it came from, if anywhere.
    internal static void OnSymptom(Symptom symptom, Vector3? source)
    {
        // Every open probe still in its reaction window now overlaps another symptom.
        foreach (Probe open in Open)
        {
            if (open.Confound.Length == 0 && Time.time - open.T0 <= Window)
            {
                open.Confound = "another symptom";
            }
        }
        // A control that overlaps a symptom is no control at all.
        Open.RemoveAll(p => !p.Real && !p.IsTwin);

        PlayerControllerB? player = PlayerUtil.LocalPlayer();
        if (player == null || !Telemetry.Recording)
        {
            return;
        }
        bool occluded = false;
        if (source.HasValue && StartOfRound.Instance != null)
        {
            occluded = Physics.Linecast(PlayerUtil.EyeOrigin(player), source.Value, StartOfRound.Instance.collidersAndRoomMask);
        }
        Probe probe = NewProbe(player, true, symptom.ConfigKey, source, occluded: occluded);
        probe.StatsSound = DayStats.TakeSound(symptom);
        probe.StatsEvent = DayStats.TakeEvent();
        Open.Add(probe);

        if (probe.StatsEvent != null && (symptom.ConfigKey == "LostTime" || symptom.ConfigKey == "FakeShipWarning"))
        {
            float startDist = ShipDistance(player);
            if (startDist >= 0f)
            {
                SlowTrackers.Add(new SlowTracker { StatsEvent = probe.StatsEvent, T0 = Time.time, StartDist = startDist });
            }
        }
    }

    // A vanilla twin event (real fear spike, real ship warning, real locked door): open a matched twin probe.
    internal static void OnVanillaTwin(string twinKey, PlayerControllerB? player)
    {
        if (player == null || player.isPlayerDead || !Telemetry.Recording || IsInBusyState(player) || string.IsNullOrEmpty(twinKey))
        {
            return;
        }
        if (LastTwinAt.TryGetValue(twinKey, out float lastAt) && Time.time - lastAt < TwinCooldownSeconds)
        {
            return;
        }
        for (int i = 0; i < Open.Count; i++)
        {
            if (Open[i].IsTwin && Open[i].Name == twinKey)
            {
                return;
            }
        }
        LastTwinAt[twinKey] = Time.time;
        Open.Add(NewProbe(player, false, twinKey, null, isTwin: true));
    }

    // Something that would muddy every open probe (real fear, damage, a teammate's death, the debug menu).
    internal static void NoteConfound(string why)
    {
        foreach (Probe open in Open)
        {
            if (open.Confound.Length == 0 && Time.time - open.T0 <= Window)
            {
                open.Confound = why;
            }
        }
    }

    internal static void Reset()
    {
        Open.Clear();
        SlowTrackers.Clear();
        hasYaw = false;
        hasRot = false;
        hasPos = false;
        smoothSpeed = 0f;
        bin = 0;
        binTime = 0f;
        nextControl = -1f;
        System.Array.Clear(YawBins, 0, Bins);
        System.Array.Clear(DistBins, 0, Bins);
        System.Array.Clear(RotBins, 0, Bins);
        LastTwinAt.Clear();
    }

    // Every frame while alive on a moon (telemetry on).
    internal static void Tick(PlayerControllerB player)
    {
        float dt = Time.deltaTime;
        float yaw = PlayerUtil.YawOf(player);
        float yawDelta = hasYaw ? Mathf.Abs(Mathf.DeltaAngle(lastYaw, yaw)) : 0f;
        lastYaw = yaw;
        hasYaw = true;
        Vector3 here = player.transform.position;
        Vector3 step = hasPos ? here - lastPos : Vector3.zero;
        step.y = 0f;
        bool teleported = hasPos && step.magnitude >= 4f;
        float dist = step.magnitude < 4f ? step.magnitude : 0f;
        Quaternion rot = RotOf(player);
        float rotDelta = hasRot && !teleported ? Quaternion.Angle(lastRot, rot) : 0f;
        lastRot = rot;
        hasRot = true;
        lastPos = here;
        hasPos = true;
        if (dt > 0f)
        {
            smoothSpeed = Mathf.Lerp(smoothSpeed, dist / dt, 1f - Mathf.Exp(-dt / 0.3f));
        }

        // The 3 s history, in 0.1 s bins.
        binTime += dt;
        YawBins[bin] += yawDelta;
        DistBins[bin] += dist;
        RotBins[bin] += rotDelta;
        if (binTime >= BinSeconds)
        {
            binTime = 0f;
            bin = (bin + 1) % Bins;
            YawBins[bin] = 0f;
            DistBins[bin] = 0f;
            RotBins[bin] = 0f;
        }

        // Controls at random quiet moments.
        if (nextControl < 0f)
        {
            nextControl = Time.time + NextGap();
        }
        if (Time.time >= nextControl)
        {
            nextControl = Time.time + NextGap();
            if (SanityDirector.SecondsSinceLast >= ControlQuietBefore && !player.isPlayerDead && !IsInBusyState(player))
            {
                Vector3 bearing = PhantomPlacement.RandomBehindDirection(PhantomPlacement.LookDirection(player));
                Open.Add(NewProbe(player, false, "control", here + bearing * 8f));
            }
        }

        float rot15 = 0f;
        if (Open.Count > 0)
        {
            for (int i = 0; i < LookBins; i++)
            {
                rot15 += RotBins[(bin - i + Bins) % Bins];
            }
        }

        for (int i = Open.Count - 1; i >= 0; i--)
        {
            Probe probe = Open[i];
            float elapsed = Time.time - probe.T0;
            Update(player, probe, elapsed, yaw, yawDelta, rotDelta, rot15, dist);
            float window = probe.HasWalkie && probe.Name == "PhantomWalkie" ? WalkieWindow : Window;
            if (elapsed >= window)
            {
                Emit(probe);
                Open.RemoveAt(i);
            }
        }

        for (int i = SlowTrackers.Count - 1; i >= 0; i--)
        {
            SlowTracker st = SlowTrackers[i];
            if (Time.time - st.T0 >= SlowShipWindowSeconds)
            {
                float endDist = ShipDistance(player);
                if (endDist >= 0f)
                {
                    DayStats.NoteSlowShipDelta(st.StatsEvent, st.StartDist - endDist);
                }
                SlowTrackers.RemoveAt(i);
            }
        }
    }

    // The day ended or you died: open probes are cut short (logged as confounded, so nothing is silently lost).
    internal static void Flush(string why)
    {
        foreach (Probe probe in Open)
        {
            if (probe.Confound.Length == 0)
            {
                probe.Confound = why;
            }
            Emit(probe);
        }
        Open.Clear();

        PlayerControllerB? player = PlayerUtil.LocalPlayer();
        if (player != null)
        {
            for (int i = 0; i < SlowTrackers.Count; i++)
            {
                SlowTracker st = SlowTrackers[i];
                float endDist = ShipDistance(player);
                if (endDist >= 0f)
                {
                    DayStats.NoteSlowShipDelta(st.StatsEvent, st.StartDist - endDist);
                }
            }
        }
        SlowTrackers.Clear();
    }

    private static float NextGap()
    {
        return -Mathf.Log(Mathf.Max(0.0001f, Random.value)) * ControlMeanGap;
    }

    private static Probe NewProbe(PlayerControllerB player, bool real, string name, Vector3? source, bool isTwin = false, bool occluded = false)
    {
        float yawSum = 0f, distSum = 0f, preRot = 0f;
        for (int i = 0; i < Bins; i++)
        {
            yawSum += YawBins[i];
            distSum += DistBins[i];
        }
        for (int i = 0; i < LookBins; i++)
        {
            preRot += RotBins[(bin - i + Bins) % Bins];
        }
        float speedBefore = distSum / (Bins * BinSeconds);
        bool lightOn = LightOn(player);
        bool company = SanityMeter.NearTeammate;
        Probe probe = new Probe
        {
            Real = real,
            IsTwin = isTwin,
            Name = name,
            Gait = player.isSprinting ? "sprint" : speedBefore >= StopFrom ? "walk" : "still",
            Company = company,
            LightOn = lightOn,
            T0 = Time.time,
            Directional = source.HasValue,
            Occluded = occluded,
            Source = source ?? Vector3.zero,
            StartYaw = PlayerUtil.YawOf(player),
            PreRot = preRot,
            YawBefore = yawSum / (Bins * BinSeconds),
            SpeedBefore = speedBefore,
            SprintingAtStart = player.isSprinting,
            HasWalkie = PlayerUtil.CarriesWalkie(player, poweredOnly: true),
            StartPos = player.transform.position,
        };
        if (probe.Directional)
        {
            probe.StartAngle = PhantomPlacement.AngleFromLook(player, probe.Source);
            probe.MinAngle = probe.StartAngle;
        }
        string place = SanityMeter.PlaceOf(player);
        probe.Place = place;
        probe.BelowCalm = SanityMeter.Tier != SanityTier.Calm;
        probe.Context = Invariant($"place={place} company={(company ? 1 : 0)} moving={(probe.SpeedBefore >= 1f ? 1 : 0)} tier={SanityMeter.Tier} fear={SanityMeter.Fear:F2} light={(lightOn ? 1 : 0)} has_walkie={(probe.HasWalkie ? 1 : 0)}");
        return probe;
    }

    private static void Update(PlayerControllerB player, Probe probe, float elapsed, float yaw, float yawDelta, float rotDelta, float rot15, float dist)
    {
        if (elapsed <= Window && player.isPlayerDead)
        {
            probe.Confound = probe.Confound.Length == 0 ? "died" : probe.Confound;
            return;
        }
        if (elapsed <= Window && probe.Confound.Length == 0)
        {
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
            {
                probe.Confound = "menu";
            }
            else if (SanityMeter.SecondsSinceRealFear < elapsed)
            {
                probe.Confound = "real fear";
            }
            else if (SanityMeter.SecondsSinceRealFear < elapsed + PreConfoundSeconds)
            {
                probe.Confound = "pre fear";
            }
            else if (SanityMeter.SecondsSinceDamage < elapsed)
            {
                probe.Confound = "damage";
            }
            else if (SanityMeter.SecondsSinceDamage < elapsed + PreConfoundSeconds)
            {
                probe.Confound = "pre damage";
            }
        }
        if (probe.Real && probe.Name == "Presence" && PresenceSymptom.Active && elapsed <= Window)
        {
            probe.Source = PresenceSymptom.CurrentPosition;
        }

        if (elapsed <= LookAroundSeconds)
        {
            probe.RotShort += rotDelta;
            if (probe.RotShort > probe.PeakRot)
            {
                probe.PeakRot = probe.RotShort;
            }
            if (!probe.LookedAround && (Mathf.Abs(Mathf.DeltaAngle(probe.StartYaw, yaw)) >= LookAroundAngle
                || (elapsed <= JoltSeconds && probe.RotShort >= JoltRotation)
                || probe.RotShort >= LookAroundTotalRot))
            {
                probe.LookedAround = true;
            }
        }
        else if (elapsed <= Window && rot15 > probe.PeakRot)
        {
            probe.PeakRot = rot15;
        }
        if (elapsed <= AfterSeconds)
        {
            probe.YawAfter += yawDelta;
            probe.DistAfter += dist;
            if (probe.SpeedBefore >= StopFrom && smoothSpeed <= StopTo)
            {
                probe.Stopped = true;
            }
            if (!probe.SprintingAtStart && player.isSprinting)
            {
                probe.Sprinted = true;
            }
        }
        if (elapsed <= Window)
        {
            probe.Scan |= InputWatch.Pressed("PingScan");
            probe.Use |= InputWatch.Pressed("Interact");
            if (probe.Directional)
            {
                float curAngle = PhantomPlacement.AngleFromLook(player, probe.Source);
                if (curAngle < probe.MinAngle)
                {
                    probe.MinAngle = curAngle;
                }
                if (!probe.Turned && probe.StartAngle >= TurnStartMin && curAngle <= TurnCone)
                {
                    probe.Turned = true;
                    probe.TurnTime = elapsed;
                }
            }
            if (probe.Directional && !probe.Moved && elapsed >= 4f)
            {
                probe.Moved = true;
                Vector3 awayDir = PhantomPlacement.Flat(probe.StartPos - probe.Source);
                Vector3 moved = player.transform.position - probe.StartPos;
                moved.y = 0f;
                float along = Vector3.Dot(moved, awayDir);
                probe.Away = along >= MoveMetres;
                probe.Toward = along <= -MoveMetres;
            }
        }
        if (probe.HasWalkie && player.speakingToWalkieTalkie)
        {
            probe.Walkie = true;
        }
    }

    private static void Emit(Probe probe)
    {
        float rotDeltaPeak = probe.PeakRot - probe.PreRot;
        float angleDelta = probe.Directional ? Mathf.Max(0f, probe.StartAngle - probe.MinAngle) : 0f;
        Text.Clear();
        Text.Append("kind=").Append(probe.Real ? "real" : probe.IsTwin ? "twin" : "control").Append(" name=").Append(probe.Name)
            .Append(" dir=").Append(probe.Directional ? 1 : 0);
        if (probe.Directional)
        {
            Text.Append(Invariant($" start_angle={probe.StartAngle:F0} turned={(probe.Turned ? 1 : 0)} turn_s={probe.TurnTime:F1} ang_d={angleDelta:F0} away={(probe.Away ? 1 : 0)} toward={(probe.Toward ? 1 : 0)}"));
        }
        Text.Append(Invariant($" yaw_b={probe.YawBefore:F0} yaw_a={probe.YawAfter / AfterSeconds:F0} rot_d={rotDeltaPeak:F0} v_b={probe.SpeedBefore:F1} v_a={probe.DistAfter / AfterSeconds:F1} gait={probe.Gait}"))
            .Append(Invariant($" looked={(probe.LookedAround ? 1 : 0)} stopped={(probe.Stopped ? 1 : 0)} sprinted={(probe.Sprinted ? 1 : 0)} scan={(probe.Scan ? 1 : 0)} use={(probe.Use ? 1 : 0)} walkie={(probe.Walkie ? 1 : 0)}"))
            .Append(' ').Append(probe.Context)
            .Append(" confound=").Append(probe.Confound.Length == 0 ? "none" : probe.Confound.Replace(' ', '_'));
        Telemetry.Event("REACTION", probe.Real ? 1f : 0f, Text.ToString());
        bool clean = probe.Confound.Length == 0;
        bool wasMoving = probe.SpeedBefore >= StopFrom;
        bool wasSprinting = probe.SprintingAtStart;
        float yawDelta = probe.YawAfter / AfterSeconds - probe.YawBefore;
        float speedDelta = probe.DistAfter / AfterSeconds - probe.SpeedBefore;
        DayStats.NoteReaction(probe.Real, probe.Name, probe.Place, probe.BelowCalm, probe.Directional,
            probe.Turned, probe.LookedAround, probe.Stopped, probe.Sprinted, probe.Scan, clean,
            probe.Away, probe.Toward, yawDelta, speedDelta, probe.TurnTime, wasMoving, wasSprinting,
            probe.IsTwin, probe.Gait, probe.Use, rotDeltaPeak, angleDelta);
        if (probe.StatsEvent != null)
        {
            int gaitCode = probe.Gait == "sprint" ? 2 : probe.Gait == "walk" ? 1 : 0;
            DayStats.EventReaction(probe.StatsEvent, clean, probe.Confound, probe.Directional, probe.Turned,
                probe.TurnTime, probe.LookedAround, probe.Stopped, probe.Sprinted, probe.Scan,
                probe.Away, probe.Toward, yawDelta, speedDelta, probe.SpeedBefore >= 1f, wasMoving, wasSprinting,
                probe.Use, rotDeltaPeak, angleDelta, probe.Company, probe.LightOn, gaitCode, probe.Occluded);
        }
        if (probe.StatsSound != null)
        {
            DayStats.SoundReaction(probe.StatsSound, probe.Directional, probe.Turned, probe.Stopped, clean);
        }
    }

    private static float ShipDistance(PlayerControllerB player)
    {
        StartOfRound sor = StartOfRound.Instance;
        if (sor == null)
        {
            return -1f;
        }
        if (sor.elevatorTransform != null)
        {
            return Vector3.Distance(player.transform.position, sor.elevatorTransform.position);
        }
        if (sor.shipBounds != null)
        {
            return Vector3.Distance(player.transform.position, sor.shipBounds.bounds.center);
        }
        return -1f;
    }

    private static bool IsInBusyState(PlayerControllerB player)
    {
        return player.inTerminalMenu
            || player.isClimbingLadder
            || player.inSpecialInteractAnimation
            || (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen);
    }

    internal static bool LightOn(PlayerControllerB player)
    {
        if (player.helmetLight != null && player.helmetLight.enabled)
        {
            return true;
        }
        return player.currentlyHeldObjectServer is FlashlightItem flashlight && flashlight.isBeingUsed;
    }

    private static Quaternion RotOf(PlayerControllerB player)
    {
        return player.gameplayCamera != null ? player.gameplayCamera.transform.rotation : player.transform.rotation;
    }
}
