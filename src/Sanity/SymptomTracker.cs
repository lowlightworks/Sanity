using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Sanity.Symptoms;
using UnityEngine;

namespace Sanity;

// Generic symptom QA layer: validates preconditions, detects ghost-fires (no observable output or premature
// completion), watches for stuck active symptoms, audits teardown state on transitions, and tracks frame hitches.
internal static class SymptomTracker
{
    internal enum EndReason
    {
        Completed,
        PlayerLooked,
        PlayerReacted,
        InterruptedDeath,
        InterruptedArea,
        InterruptedShip,
        InterruptedRealEvent,
        Timeout,
        Teardown,
        Error,
    }

    [Flags]
    internal enum OutputFlag : byte
    {
        None = 0,
        Audio = 1,
        Fear = 2,
        Hud = 4,
        Visual = 8,
        Net = 16,
    }

    private const float RecentOutputLatchSeconds = 0.25f;
    private const float MinDurationSeconds = 0.1f;

    private sealed class ActiveEntry
    {
        internal Symptom Symptom = null!;
        internal float StartTime;
        internal bool Forced;
        internal OutputFlag Outputs;
        internal bool StuckReported;
    }

    private static readonly Dictionary<string, ActiveEntry> Active = new Dictionary<string, ActiveEntry>();
    private static OutputFlag recentOutput;
    private static float recentOutputAt = -10f;

    internal static void Begin(Symptom symptom, PlayerControllerB? player, bool forced)
    {
        if (!forced)
        {
            if (!symptom.Enabled)
            {
                DayStats.NoteQaAnomaly("contract", $"101:{symptom.ConfigKey}");
            }
            if (player == null || player.isPlayerDead)
            {
                DayStats.NoteQaAnomaly("contract", $"102:{symptom.ConfigKey}");
            }
            if (SanityMeter.Tier < symptom.MinTier)
            {
                DayStats.NoteQaAnomaly("contract", $"103:{symptom.ConfigKey}");
            }
            if (SanityMeter.InShip && !symptom.AllowInShip)
            {
                DayStats.NoteQaAnomaly("contract", $"104:{symptom.ConfigKey}");
            }
        }

        OutputFlag latched = Time.time - recentOutputAt <= RecentOutputLatchSeconds ? recentOutput : OutputFlag.None;
        recentOutput = OutputFlag.None;
        recentOutputAt = -10f;

        if (!Active.TryGetValue(symptom.ConfigKey, out ActiveEntry entry))
        {
            entry = new ActiveEntry();
            Active[symptom.ConfigKey] = entry;
        }
        entry.Symptom = symptom;
        entry.StartTime = Time.time;
        entry.Forced = forced;
        entry.Outputs = latched;
        entry.StuckReported = false;
    }

    internal static void NoteOutput(OutputFlag flag)
    {
        if (flag == OutputFlag.None)
        {
            return;
        }

        if (Active.Count > 0)
        {
            foreach (KeyValuePair<string, ActiveEntry> pair in Active)
            {
                pair.Value.Outputs |= flag;
            }
            return;
        }

        if (Time.time - recentOutputAt > RecentOutputLatchSeconds)
        {
            recentOutput = flag;
        }
        else
        {
            recentOutput |= flag;
        }
        recentOutputAt = Time.time;
    }

    internal static void End(Symptom symptom, EndReason reason)
    {
        if (!Active.TryGetValue(symptom.ConfigKey, out ActiveEntry entry))
        {
            return;
        }
        Active.Remove(symptom.ConfigKey);

        if (entry.Forced)
        {
            return;
        }

        float duration = Time.time - entry.StartTime;
        if (entry.Outputs == OutputFlag.None)
        {
            DayStats.NoteQaAnomaly("ghost", $"201:{symptom.ConfigKey}");
        }
        else if (!symptom.InstantEffect && duration < MinDurationSeconds && reason == EndReason.Completed)
        {
            DayStats.NoteQaAnomaly("ghost", $"202:{symptom.ConfigKey}");
        }
    }

    internal static void TickWatchdog(PlayerControllerB? player)
    {
        if (Active.Count == 0)
        {
            return;
        }

        float now = Time.time;
        foreach (KeyValuePair<string, ActiveEntry> pair in Active)
        {
            ActiveEntry entry = pair.Value;
            if (!entry.StuckReported && now - entry.StartTime > entry.Symptom.MaxActiveSeconds)
            {
                entry.StuckReported = true;
                DayStats.NoteQaAnomaly("stuck", $"301:{entry.Symptom.ConfigKey}");
            }
        }
    }

    internal static void AuditCleanState(PlayerControllerB? player, string phase)
    {
        if (PhantomHitSymptom.Lost > 0)
        {
            DayStats.NoteQaAnomaly("leak", $"401:{phase}");
        }
        if (LostTimeSymptom.ShownOffset != 0f)
        {
            DayStats.NoteQaAnomaly("leak", $"402:{phase}");
        }
        if (FakeShipWarningSymptom.IsActive)
        {
            DayStats.NoteQaAnomaly("leak", $"403:{phase}");
        }
        if (!SanityMeter.OnMoon && PhantomAudio.IsPlaying)
        {
            DayStats.NoteQaAnomaly("leak", $"404:{phase}");
        }
        if (VanishingItemSymptom.IsShowingAny)
        {
            DayStats.NoteQaAnomaly("leak", $"405:{phase}");
        }
        if (FakeLockedDoorSymptom.IsShowingAny)
        {
            DayStats.NoteQaAnomaly("leak", $"406:{phase}");
        }
        if ((!SanityMeter.OnMoon || (player != null && !player.isPlayerDead)) && !SpectatorSync.IsCleanForTeardown)
        {
            DayStats.NoteQaAnomaly("leak", $"407:{phase}");
        }
    }

    internal static void ResetDay()
    {
        Active.Clear();
        recentOutput = OutputFlag.None;
        recentOutputAt = -10f;
    }

    internal static void NoteHitchMs(float ms)
    {
        DayStats.NoteHitchMs(ms);
    }
}
