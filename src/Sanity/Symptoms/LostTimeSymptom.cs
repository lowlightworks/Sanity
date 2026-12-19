using GameNetcodeStuff;
using UnityEngine;
using static System.FormattableString;

namespace Sanity.Symptoms;

// Lost time: you step out of the facility and it's night.
// Opportunity symptom: primes silently on the first frame of the day without occupying any lottery roll. It fires on
// the way out of the facility (at most once a day, with OpportunityChance), once both of these are true:
//   - enough real time has passed since landing: MinMinutesAfterLanding on a normal-length day, scaling in proportion
//     with day length up to a MaxMinutesAfterLanding real-time ceiling on long days, so it's reachable even with slow clocks;
//   - this visit inside lasted at least MinInsideSeconds without a break (3 real minutes normally and on long days,
//     scaling down to a 2-minute floor on shorter modded days). The visit can start before the first rule is met.
// It fires as you go through the exit (a hook on the game's entrance teleport), so the fake time is already there
// the moment you're outside; it never switches to night in front of you.
// What you see: the clock shows a time between EarliestShownHour and LatestShownHour (always before the game's own
// "ship leaving soon" warning), with the matching day icon; the sky and light (the game's sun animation) match it; and
// the game's own time-of-day music cue plays, as it does when you step out into a new part of the day. After
// FakeSeconds, the clock and sky slide back to the real time over SlideSeconds. The shown time runs on at the game's
// own pace, so mods that change the day's speed still work.
// The ship leaving early (an early-leave countdown or midnight warning): it can't fire, and one that's showing ends
// at once, so the clock never contradicts the game's "return by" message.
// Going back inside, dying or leaving also end it at once. Living teammates see nothing; dead spectators see the synced clock and sky.
internal sealed class LostTimeSymptom : OpportunitySymptom
{
    private const float MinMinutesAfterLanding = 6f;     // real minutes on a normal-length day; scaled by day length
    private const float MaxMinutesAfterLanding = 10f;    // real-time ceiling so long/slow-clock days can still trigger it
    private const float BaseInsideSeconds = 180f;        // 3 real minutes on normal and long days
    private const float MinShortDayInsideSeconds = 120f; // 2-minute floor on shorter modded days
    private const float EarliestShownHour = 21f;               // 9 PM: deep dusk
    private const float LatestShownHour = 22f + 5f / 60f;    // 10:05 PM: right before the game's own warning at about 10:12 PM
    private const float LeastLieHours = 1f;
    private const float FakeSeconds = 12f;
    private const float SlideSeconds = 1.5f;
    private const float ClockStartHour = 6f;             // the game's clock: 6 AM + day fraction x hours in a day
    private const float CueDelay = 0.5f;                 // the game's own delay for its time-of-day cue

    private static LostTimeSymptom? instance;

    private static bool dayStarted;
    private static float landedAt;
    private static bool usedToday;
    private static bool wasInside;
    private static int exitHandledFrame = -10;
    private static bool lying;
    private static float lieStarted;
    private static float lieOffset;

    internal LostTimeSymptom()
    {
        instance = this;
    }

    // For the clock and sky patches: how far ahead of the real day time to show right now (0 = the truth).
    internal static float ShownOffset { get; private set; }

    internal override string Name => "Lost time";

    internal override string ConfigKey => "LostTime";

    internal override string Family => "sight";

    internal override SanityTier MinTier => SanityTier.Uneasy;

    internal override float OpportunityChance => 0.80f;

    internal override bool UsesPacingRoll => false;

    internal override float MinGapSeconds => 5f;

    internal override float RecoverySeconds => 600f;

    internal override float MaxActiveSeconds => 30f;

    internal override string Waits => Invariant($"you leaving the facility after {MinInsideSeconds / 60f:0.#} min inside");

    protected override bool Showing => lying;

    // One continuous visit inside: 3 real minutes normally (and on long days), scaling down to a 2-minute floor on shorter modded days.
    internal static float MinInsideSeconds => DayLength.Measured && DayLength.Factor < 1f
        ? Mathf.Max(MinShortDayInsideSeconds, BaseInsideSeconds * DayLength.Factor)
        : BaseInsideSeconds;

    // Real seconds after landing before it can fire today (scales with day length, capped at 10 real minutes, or 7.5 min on >1.3x days).
    private static float MaxAfterLandingSeconds =>
        DayLength.Measured && DayLength.Factor > 1.3f ? 450f : MaxMinutesAfterLanding * 60f;

    private static float EarliestSeconds => Mathf.Min(
        MaxAfterLandingSeconds,
        MinMinutesAfterLanding * 60f * (DayLength.Measured ? DayLength.Factor : 1f));

    private static float SinceLanding => Time.time - landedAt;

    // Enough real time since landing for it to fire (also used by telemetry's opportunity count).
    internal static bool LateEnough => SinceLanding >= EarliestSeconds;

    internal override string MomentStatus(PlayerControllerB player)
    {
        string landing = SinceLanding < EarliestSeconds
            ? Invariant($"fires from {EarliestSeconds / 60f:F1} min after landing (now {SinceLanding / 60f:F1}); ")
            : "";
        if (!player.isInsideFactory)
        {
            return landing + Invariant($"waits for you to go in, stay {MinInsideSeconds:F0} s, and come out");
        }
        float visit = SanityMeter.CurrentInsideTripSeconds;
        return landing + (visit >= MinInsideSeconds ? Invariant($"inside {visit:F0} s: fires when you step out")
            : Invariant($"inside {visit:F0} s (needs {MinInsideSeconds:F0} before an exit counts)"));
    }

    protected override string CantTriggerReason(PlayerControllerB player)
    {
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        if (timeOfDay == null || timeOfDay.currentLevel == null || !timeOfDay.currentLevel.planetHasTime || !DayLength.Measured)
        {
            return "no clock";
        }
        if (usedToday)
        {
            return "used today";
        }
        if (ShipLeaving(timeOfDay))
        {
            return "the ship is leaving (early vote or the midnight warning)";
        }
        if (FakeShipWarningSymptom.IsActive)
        {
            return "fake ship warning active";
        }
        if (SinceLanding < EarliestSeconds)
        {
            return Invariant($"too early: {SinceLanding / 60f:F1} min since landing (triggers from {EarliestSeconds / 60f:F1})");
        }
        float hour = HourOf(timeOfDay.normalizedTimeOfDay, timeOfDay.numberOfHours);
        if (hour > LatestShownHour - LeastLieHours)
        {
            return $"too late: {Clock(hour)} (nothing believable left to lose)";
        }
        return "";
    }

    // Called by the entrance hook (EntrancePatch) right after the game moves you out of the facility, in the same
    // frame, before anything outside is drawn.
    internal static void OnLeftFacility(PlayerControllerB player)
    {
        instance?.HandleExit(player);
    }

    protected override void WatchAlways(PlayerControllerB player)
    {
        if (!dayStarted)
        {
            dayStarted = true;
            landedAt = Time.time;
        }

        // Time inside on this visit, and the moment you step out. An exit the entrance hook didn't see (another mod's
        // teleport, say) is caught here instead, a frame later.
        bool inside = player.isInsideFactory && !player.isPlayerDead;
        if (wasInside && !inside && !player.isPlayerDead)
        {
            HandleExit(player);
        }
        wasInside = inside;

        TimeOfDay timeOfDay = TimeOfDay.Instance;
        if (!lying)
        {
            return;
        }

        float t = Time.time - lieStarted;
        string ended = timeOfDay == null ? "no clock"
            : player.isPlayerDead ? "died"
            : !SanityMeter.OnMoon ? "left the moon"
            : player.isInsideFactory ? "went back inside"
            : ShipLeaving(timeOfDay) ? "the ship is leaving"
            : t >= FakeSeconds + SlideSeconds ? "finished"
            : "";
        if (ended.Length > 0)
        {
            EndLie(ended);
            return;
        }

        // The lie holds, then slides back to the truth; during the slide the clock moves every frame.
        ShownOffset = t <= FakeSeconds ? lieOffset : lieOffset * (1f - (t - FakeSeconds) / SlideSeconds);
        if (t > FakeSeconds && timeOfDay != null)
        {
            timeOfDay.RefreshClockUI();
        }
    }

    protected override void StopShowing(string why)
    {
        if (lying)
        {
            EndLie(why);
        }
    }

    protected override void ResetDayState()
    {
        dayStarted = false;
        usedToday = false;
        wasInside = false;
        exitHandledFrame = -10;
    }

    // One exit, seen by the entrance hook or (a frame later) by the per-frame watch: handled once.
    private void HandleExit(PlayerControllerB player)
    {
        if (Time.frameCount - exitHandledFrame <= 2)
        {
            return;
        }
        exitHandledFrame = Time.frameCount;
        float exitVisitSeconds = SanityMeter.CurrentInsideTripSeconds > 0f
            ? SanityMeter.CurrentInsideTripSeconds
            : SanityMeter.LastCompletedInsideTripSeconds;

        TimeOfDay timeOfDay = TimeOfDay.Instance;
        if (usedToday || lying || timeOfDay == null || timeOfDay.currentLevel == null || !timeOfDay.currentLevel.planetHasTime
            || !DayLength.Measured || !CanAttempt(player))
        {
            return;
        }
        if (!DebugIgnoreConditions)
        {
            if (exitVisitSeconds < MinInsideSeconds || SinceLanding < EarliestSeconds || ShipLeaving(timeOfDay)
                || FakeShipWarningSymptom.IsActive)
            {
                return;
            }
        }

        float hourNow = HourOf(timeOfDay.normalizedTimeOfDay, timeOfDay.numberOfHours);
        float shownHour = Random.Range(EarliestShownHour, LatestShownHour);
        if (shownHour - hourNow < LeastLieHours)
        {
            return;
        }
        if (!RollMoment())
        {
            return;
        }

        float hours = Mathf.Max(1f, timeOfDay.numberOfHours);
        lieOffset = (shownHour - hourNow) / hours;
        ShownOffset = lieOffset;
        lying = true;
        usedToday = true;
        lieStarted = Time.time;
        SymptomTracker.NoteOutput(SymptomTracker.OutputFlag.Hud | SymptomTracker.OutputFlag.Visual);
        timeOfDay.RefreshClockUI();   // the clock and its icon show the lie at once
        float shownFraction = Mathf.Clamp(timeOfDay.normalizedTimeOfDay + lieOffset, 0f, 0.99f);
        if (timeOfDay.sunAnimator != null)
        {
            timeOfDay.sunAnimator.SetFloat("timeOfDay", shownFraction);   // the sky, before this frame is drawn
        }
        PlayCue(timeOfDay, shownFraction);
        SpectatorSync.SendLostTimeStart(lieOffset, FakeSeconds, SlideSeconds, (int)timeOfDay.GetDayPhase(shownFraction));

        Telemetry.Event("LOST_TIME", shownHour - hourNow, Invariant(
            $"real {Clock(hourNow)} shown {Clock(shownHour)} (+{shownHour - hourNow:F1} h) after {exitVisitSeconds:F0} s inside, {SinceLanding / 60f:F1} min after landing"));
        LastSubtype = Invariant($"trip{(int)Mathf.Round(exitVisitSeconds)}s");
        DayStats.NoteLostTime(SinceLanding / 60f, exitVisitSeconds);
        CommitMoment(player);
    }

    private static void EndLie(string ended)
    {
        lying = false;
        ShownOffset = 0f;
        SpectatorSync.SendLostTimeEnd();
        if (instance != null)
        {
            SymptomTracker.EndReason endReason = ended == "died" ? SymptomTracker.EndReason.InterruptedDeath
                : ended == "left the moon" ? SymptomTracker.EndReason.Teardown
                : ended.Contains("inside") ? SymptomTracker.EndReason.InterruptedArea
                : ended.Contains("leaving") ? SymptomTracker.EndReason.InterruptedShip
                : ended == "finished" ? SymptomTracker.EndReason.Completed
                : SymptomTracker.EndReason.Teardown;
            SymptomTracker.End(instance, endReason);
        }
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        if (timeOfDay != null && HUDManager.Instance != null)
        {
            timeOfDay.RefreshClockUI();   // the real time and icon (the sky follows on the game's next frame)
        }
        float lasted = Time.time - lieStarted;
        string shortOut = ended == "finished" ? "slid_back"
            : ended.Contains("inside") ? "went_inside"
            : ended.Contains("leaving") ? "ship_leaving"
            : ended == "died" ? "died"
            : "ended";
        DayStats.NoteEventOutcome("LostTime", shortOut);
        Telemetry.Event("LOST_TIME_END", lasted, Invariant($"{ended} after {lasted:F1}s"));
    }

    // The game's own music cue for that part of the day, as it plays when you step out into a new one.
    private static void PlayCue(TimeOfDay timeOfDay, float shownFraction)
    {
        int phase = (int)timeOfDay.GetDayPhase(shownFraction);
        AudioClip[]? cues = timeOfDay.timeOfDayCues;
        if (cues == null || phase < 0 || phase >= cues.Length || cues[phase] == null || timeOfDay.TimeOfDayMusic == null)
        {
            return;
        }
        timeOfDay.PlayTimeMusicDelayed(cues[phase], CueDelay);
    }

    // The ship is about to leave: the early-leave countdown started or the game's midnight warning came.
    private static bool ShipLeaving(TimeOfDay timeOfDay)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        return startOfRound != null
            ? FakeShipWarningSymptom.RealShipLeaving(timeOfDay, startOfRound)
            : timeOfDay.shipLeavingAlertCalled || timeOfDay.votesForShipToLeaveEarly > 0 || timeOfDay.shipLeaveAutomaticallyTime < 0.99f;
    }

    // The game's clock: 6 AM plus the day fraction times the hours in a day (HUDManager.SetClock).
    private static float HourOf(float dayFraction, float hoursInDay)
    {
        return ClockStartHour + dayFraction * hoursInDay;
    }

    // For telemetry and the debug menu: 24-hour "15:05".
    private static string Clock(float hour)
    {
        int minutes = Mathf.FloorToInt(hour * 60f);
        return Invariant($"{minutes / 60 % 24:00}:{minutes % 60:00}");
    }
}
