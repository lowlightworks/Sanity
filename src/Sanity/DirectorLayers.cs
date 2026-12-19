using System.Collections.Generic;
using UnityEngine;
using static System.FormattableString;
using Random = UnityEngine.Random;

namespace Sanity;

// Layers on top of the director's lottery. Their job is an organic, unpredictable spread at the same average rate.
//
// Why waves and not self-exciting clusters: in simulations of the director at a steady sanity, the gaps between
// symptoms had a CV (coefficient of variation: how uneven they are) of 0.73 for the plain director; self-excitation
// only reached ~0.8 and mostly added short gaps
// (piles), and a "relax after 3 in 60 s" rule turned it into regular bursts. Slow waves of activity (x1.6 for ~2 min,
// x0.4 for ~1.5 min, random lengths) reached CV ~0.9 at the same mean, mostly by adding lulls. So: waves for spread,
// chains for meaningful piles, relax windows only after peaks and bounces.

// The day's mood, rolled per player at the start of each day: tilts which kinds of symptom are likely, and a little
// the overall rate. Days differ from each other; within a day it's coherent.
internal static class DayMood
{
    private struct Mood
    {
        internal string Name;
        internal float Rate;
        internal float Sound;
        internal float Sight;
        internal float Body;
        internal float Odds;
    }

    private static readonly Mood[] Moods =
    {
        new Mood { Name = "steady", Rate = 1f, Sound = 1f, Sight = 1f, Body = 1f, Odds = 0.30f },
        new Mood { Name = "whispers", Rate = 1f, Sound = 1.5f, Sight = 0.8f, Body = 0.8f, Odds = 0.175f },
        new Mood { Name = "tricks", Rate = 1f, Sound = 0.8f, Sight = 1.5f, Body = 0.8f, Odds = 0.175f },
        new Mood { Name = "nerves", Rate = 1f, Sound = 0.8f, Sight = 0.8f, Body = 1.5f, Odds = 0.175f },
        new Mood { Name = "quiet", Rate = 0.85f, Sound = 1f, Sight = 1f, Body = 1f, Odds = 0.0875f },
        new Mood { Name = "restless", Rate = 1.15f, Sound = 1f, Sight = 1f, Body = 1f, Odds = 0.0875f },
    };

    private static int index = -1;

    internal static string Name => index >= 0 ? Moods[index].Name : "none";
    internal static float Rate => index >= 0 ? Moods[index].Rate : 1f;

    internal static string TuningSummary
    {
        get
        {
            List<string> parts = new List<string>();
            foreach (Mood mood in Moods)
            {
                parts.Add(Invariant($"{mood.Name} {mood.Odds:0.###} rate x{mood.Rate} sound/sight/body x{mood.Sound}/{mood.Sight}/{mood.Body}"));
            }
            return "moods " + string.Join(", ", parts);
        }
    }

    // A symptom's weight multiplier today, by its family ("sound", "sight", "body"; anything else x1).
    internal static float Tilt(string family)
    {
        if (index < 0)
        {
            return 1f;
        }
        Mood mood = Moods[index];
        return family == "sound" ? mood.Sound : family == "sight" ? mood.Sight : family == "body" ? mood.Body : 1f;
    }

    internal static void EnsureRolled()
    {
        if (index >= 0)
        {
            return;
        }
        float roll = Random.value;
        index = Moods.Length - 1;
        for (int i = 0; i < Moods.Length; i++)
        {
            roll -= Moods[i].Odds;
            if (roll <= 0f)
            {
                index = i;
                break;
            }
        }
        Mood chosen = Moods[index];
        Telemetry.Event("MOOD", chosen.Rate, Invariant($"{chosen.Name}: rate x{chosen.Rate} sound x{chosen.Sound} sight x{chosen.Sight} body x{chosen.Body}"));
    }

    internal static void Reset()
    {
        index = -1;
    }
}

// Slow waves of activity: the director's chance runs at x1.6 for a while (on average 2 min), then x0.4 (on average
// 1.5 min), switching at random. The average is about x1.09, which the director's base chance allows for.
internal static class Waves
{
    private const float HighMultiplier = 1.6f;
    private const float LowMultiplier = 0.4f;
    private const float HighMeanSeconds = 120f;
    private const float LowMeanSeconds = 90f;

    internal static bool High { get; private set; } = true;
    internal static float Multiplier => High ? HighMultiplier : LowMultiplier;

    internal static string TuningSummary => Invariant(
        $"waves x{HighMultiplier} ~{HighMeanSeconds}s / x{LowMultiplier} ~{LowMeanSeconds}s");

    internal static void Tick(float dt)
    {
        float mean = High ? HighMeanSeconds : LowMeanSeconds;
        if (Random.value < 1f - Mathf.Exp(-dt / mean))
        {
            High = !High;
        }
    }

    // Each day starts in a random wave state (in proportion to how long each lasts).
    internal static void Reset()
    {
        High = Random.value < HighMeanSeconds / (HighMeanSeconds + LowMeanSeconds);
    }
}
