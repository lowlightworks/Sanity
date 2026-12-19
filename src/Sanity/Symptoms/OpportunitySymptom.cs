using GameNetcodeStuff;

namespace Sanity.Symptoms;

// A scare that happens at a specific player moment (looking at a closed door, walking up to scrap, leaving the
// facility late). Unlike ambient scares, opportunity symptoms never enter the director's random lottery and never
// expire unused: they watch silently for their real moment and ask the director ("Is now a good time?") using the
// same shared pacing clock, sanity tier, waves, mood, recovery, and ScareFrequency slider.
// If it fires, it resets the director's shared pacing clock so ambient scares back off cleanly; if it doesn't fire
// (or the player walks past without triggering it), zero scare turns are wasted.
internal abstract class OpportunitySymptom : Symptom
{
    internal sealed override bool IsOpportunity => true;

    // What moment it triggers on, for the debug menu ("a closed door you look at").
    internal abstract string Waits { get; }

    // Showing right now (between firing and ending)? While true, it won't trigger again.
    protected abstract bool Showing { get; }

    internal bool IsShowing => Showing;

    // Baseline chance when an eligible moment occurs (scaled by pacing unless UsesPacingRoll is false).
    internal virtual float OpportunityChance => 0.15f;

    // True = scale OpportunityChance with sanity depth, dip, tension, waves, mood, recovery, frequency, and ship damper.
    // False = independent daily rule (like Lost Time, once per day on exit).
    internal virtual bool UsesPacingRoll => true;

    // Minimum seconds since the last visible scare before this moment can fire.
    internal virtual float MinGapSeconds => 15f;

    // Debug menu readout of what the moment is doing right now.
    internal virtual string MomentStatus(PlayerControllerB player) => "";

    // Debug menu: "fire/ready" arms the next matching moment to fire immediately without randomness.
    internal bool DebugPending { get; private set; }

    internal bool DebugIgnoreConditions { get; private set; }

    // Why this opportunity couldn't trigger here (beyond being switched off, wrong tier, or already showing).
    protected abstract string CantTriggerReason(PlayerControllerB player);

    // Runs every frame on a moon (alive or dead), even when not attempting a trigger (e.g. ending/maintaining active state).
    protected virtual void WatchAlways(PlayerControllerB player)
    {
    }

    // Runs every frame while alive on a moon to watch for or stage discrete player moments.
    protected virtual void WatchMoment(PlayerControllerB player)
    {
    }

    // Called when staged from the debug menu so stale per-object cooldowns can be cleared.
    protected virtual void OnDebugArmed()
    {
    }

    // End whatever is currently showing and restore normal state (off a moon or end of day).
    protected virtual void StopShowing(string why)
    {
    }

    // Forget any per-day state (called off a moon after StopShowing).
    protected virtual void ResetDayState()
    {
    }

    internal void ArmDebugTest(bool ignoreConditions)
    {
        DebugPending = true;
        DebugIgnoreConditions = ignoreConditions;
        OnDebugArmed();
    }

    internal sealed override string CantPlayReason(PlayerControllerB player)
    {
        if (Showing)
        {
            return "already showing";
        }
        return CantTriggerReason(player);
    }

    // Opportunity symptoms never run through the ambient lottery's TryPlay path.
    internal sealed override bool TryPlay(PlayerControllerB player, SanityTier tier)
    {
        LastFailure = "opportunity symptom";
        return false;
    }

    protected bool CanAttempt(PlayerControllerB player)
    {
        return SanityDirector.CanAttemptOpportunity(this, player);
    }

    protected bool RollMoment(bool isStaging = false)
    {
        return SanityDirector.RollOpportunity(this, OpportunityChance, UsesPacingRoll, isStaging);
    }

    protected void CommitMoment(PlayerControllerB player, string extra = "")
    {
        bool forced = DebugPending;
        DebugPending = false;
        DebugIgnoreConditions = false;
        SanityTier tier = SanityMeter.Tier < MinTier ? MinTier : SanityMeter.Tier;
        SanityDirector.NoteOpportunityFired(player, this, tier, forced, extra);
    }

    internal sealed override void Watch(PlayerControllerB player)
    {
        WatchAlways(player);
        if (player.isPlayerDead)
        {
            if (DebugPending)
            {
                DebugPending = false;
                DebugIgnoreConditions = false;
            }
            return;
        }
        if (DebugPending && !Enabled && !DebugIgnoreConditions)
        {
            DebugPending = false;
            DebugIgnoreConditions = false;
        }
        WatchMoment(player);
    }

    internal sealed override void ResetDay()
    {
        DebugPending = false;
        DebugIgnoreConditions = false;
        StopShowing("day ended");
        ResetDayState();
    }
}
