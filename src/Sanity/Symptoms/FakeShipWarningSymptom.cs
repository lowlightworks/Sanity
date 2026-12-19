using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using static System.FormattableString;

namespace Sanity.Symptoms;

// Fake ship warning (Disturbed+, max once per day, never if a real ship warning or early vote happened).
// Two distinct variants that leave LostTime (9:00-10:05 PM) untouched:
//   1. Fake Midnight Warning (solo or multiplayer): after 5+ continuous minutes inside while real time is still early
//      enough for a clear fakeout, plays the vanilla midnight ship-leaving dialogue and warning icon; clears when you
//      step outside (where real time is normal) or after a timeout.
//   2. Fake Early Vote (multiplayer, 1+ living teammate, outside the ship): after 60+ seconds with zero contact with
//      other players (no sight, proximity, walkie, or voice), plays the vanilla "vote cast for ship to leave early"
//      dialogue and warning icon; clears cleanly on teammate contact, stepping onto the ship, or after a timeout.
// Never mutates real TimeOfDay voting/leaving flags, never fakes the terminal or ship monitor, and yields immediately
// if a real warning or ship departure happens.
internal sealed class FakeShipWarningSymptom : Symptom
{
    internal const byte VariantMidnight = 1;
    internal const byte VariantEarlyVote = 2;

    private const float MinInsideSeconds = 300f;           // 5+ continuous minutes inside for Fake Midnight
    private const float MaxMidnightDayFraction = 0.78f;    // ~8:00 PM: >2 game hours before real 10:12 PM warning (0.90)
    private const float MinNoContactSeconds = 60f;         // 60+ s without sight, proximity, walkie, or voice
    private const float MaxEarlyVoteDayFraction = 0.80f;   // fake leave time (+0.10) stays at or before 10:12 PM
    private const float FakeLeaveLead = 0.10f;             // matches vanilla TimeOfDay.SetShipLeaveEarlyServerRpc
    private const float TimeoutSeconds = 90f;
    private const float ContactCheckInterval = 0.25f;
    private const float ProximityContactRadius = 18f;
    private const float SightContactRange = 45f;
    private const float SightHalfAngle = 60f;
    private const float DefaultVoiceRange = 35f;

    private static FakeShipWarningSymptom? instance;

    private static bool usedToday;
    private static bool showing;
    private static byte activeVariant;
    private static float shownAt;
    private static float secondsWithoutContact;
    private static float contactCheckTimer;
    private static bool lastHadContact;
    private static bool lastRealWarningShown;
    private static readonly List<string> ActiveTexts = new List<string>();

    internal FakeShipWarningSymptom()
    {
        instance = this;
    }

    internal static bool IsActive => showing;

    internal override string Name => "Fake ship warning";

    internal override string ConfigKey => "FakeShipWarning";

    internal override string Family => "sight";

    internal override SanityTier MinTier => SanityTier.Disturbed;

    internal override float BaseWeight => 0.45f;

    internal override float RecoverySeconds => 600f;

    internal override float MaxActiveSeconds => 110f;

    internal override string RunningState(PlayerControllerB player)
    {
        if (!showing)
        {
            return "";
        }
        float left = Mathf.Max(0f, TimeoutSeconds - (Time.time - shownAt));
        string kind = activeVariant == VariantMidnight ? "fake midnight" : "fake early vote";
        return Invariant($"{kind} ({left:F0} s left)");
    }

    // Called from EntrancePatch the instant the player exits the facility, before the next frame renders outside.
    internal static void OnLeftFacility(PlayerControllerB player)
    {
        if (instance != null && showing && activeVariant == VariantMidnight && !player.isInsideFactory)
        {
            ClearWarning("stepped outside", realWarningArrived: false);
        }
    }

    internal override void Watch(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        if (startOfRound == null || timeOfDay == null)
        {
            return;
        }

        if (player.isPlayerDead)
        {
            secondsWithoutContact = 0f;
            if (showing)
            {
                ClearWarning("died", realWarningArrived: RealWarningShown(timeOfDay, startOfRound));
            }
            return;
        }

        // Throttled teammate contact tracking (sight, proximity, walkie, voice).
        contactCheckTimer += Time.deltaTime;
        if (contactCheckTimer >= ContactCheckInterval)
        {
            float elapsed = contactCheckTimer;
            contactCheckTimer = 0f;
            int livingTeammates = CountLivingTeammates(player, startOfRound);
            if (livingTeammates <= 0)
            {
                lastHadContact = false;
                secondsWithoutContact = 0f;
            }
            else
            {
                lastHadContact = HasTeammateContact(player, startOfRound);
                secondsWithoutContact = lastHadContact ? 0f : secondsWithoutContact + elapsed;
            }
        }

        bool realWarningNow = RealWarningShown(timeOfDay, startOfRound);
        if (realWarningNow && !lastRealWarningShown && !showing)
        {
            Reactions.OnVanillaTwin("twin_ship_warn", player);
        }
        lastRealWarningShown = realWarningNow;

        if (!showing)
        {
            return;
        }

        if (RealShipLeaving(timeOfDay, startOfRound))
        {
            ClearWarning("real ship warning", realWarningArrived: RealWarningShown(timeOfDay, startOfRound));
            return;
        }

        if (Time.time - shownAt >= TimeoutSeconds)
        {
            ClearWarning("timeout", realWarningArrived: false);
            return;
        }

        if (activeVariant == VariantMidnight && !player.isInsideFactory)
        {
            ClearWarning("stepped outside", realWarningArrived: false);
            return;
        }

        if (activeVariant == VariantEarlyVote)
        {
            if (player.isInHangarShipRoom)
            {
                ClearWarning("stepped onto ship", realWarningArrived: false);
            }
            else if (lastHadContact)
            {
                ClearWarning("teammate contact", realWarningArrived: false);
            }
        }
    }

    internal override string CantPlayReason(PlayerControllerB player)
    {
        if (showing)
        {
            return "already showing";
        }
        if (usedToday)
        {
            return "used today";
        }

        StartOfRound startOfRound = StartOfRound.Instance;
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        HUDManager hud = HUDManager.Instance;
        if (startOfRound == null || timeOfDay == null || hud == null || timeOfDay.currentLevel == null
            || !timeOfDay.currentLevel.planetHasTime)
        {
            return "no clock";
        }
        if (!CanReadDialogue(hud))
        {
            return "no dialogue UI";
        }
        if (RealShipLeaving(timeOfDay, startOfRound))
        {
            return "ship already leaving";
        }
        if (LostTimeSymptom.ShownOffset != 0f)
        {
            return "lost time active";
        }

        bool midnightReady = CanFireMidnight(player, timeOfDay);
        bool earlyVoteReady = CanFireEarlyVote(player, startOfRound, timeOfDay);
        if (midnightReady || earlyVoteReady)
        {
            return "";
        }

        if (player.isInHangarShipRoom)
        {
            return "in ship";
        }
        if (timeOfDay.normalizedTimeOfDay > MaxEarlyVoteDayFraction)
        {
            return "too late in day";
        }
        if (player.isInsideFactory && SanityMeter.CurrentInsideTripSeconds < MinInsideSeconds)
        {
            int living = CountLivingTeammates(player, startOfRound);
            if (living > 0)
            {
                return Invariant($"waiting: inside {SanityMeter.CurrentInsideTripSeconds:F0}/{MinInsideSeconds:F0}s, no-contact {secondsWithoutContact:F0}/{MinNoContactSeconds:F0}s");
            }
            return Invariant($"waiting: inside {SanityMeter.CurrentInsideTripSeconds:F0}/{MinInsideSeconds:F0}s");
        }
        if (CountLivingTeammates(player, startOfRound) > 0 && secondsWithoutContact < MinNoContactSeconds)
        {
            return Invariant($"teammate contact: {secondsWithoutContact:F0}/{MinNoContactSeconds:F0}s alone");
        }
        return "conditions not met";
    }

    internal override bool TryPlay(PlayerControllerB player, SanityTier tier)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        HUDManager hud = HUDManager.Instance;
        if (startOfRound == null || timeOfDay == null || hud == null || timeOfDay.currentLevel == null
            || !timeOfDay.currentLevel.planetHasTime)
        {
            LastFailure = "no clock";
            return false;
        }
        if (!CanReadDialogue(hud))
        {
            LastFailure = "HUD dialogue box unavailable";
            return false;
        }
        if (RealShipLeaving(timeOfDay, startOfRound))
        {
            LastFailure = "real ship warning or departure already active";
            return false;
        }
        if (showing)
        {
            LastFailure = "already showing";
            return false;
        }

        bool ignore = SanityDirector.ConditionsIgnored;
        if (!ignore && (usedToday || LostTimeSymptom.ShownOffset != 0f))
        {
            LastFailure = usedToday ? "already used today" : "lost time active";
            return false;
        }

        bool canMidnight = CanFireMidnight(player, timeOfDay);
        bool canEarlyVote = CanFireEarlyVote(player, startOfRound, timeOfDay);
        if (canEarlyVote && !ignore && HasTeammateContact(player, startOfRound))
        {
            lastHadContact = true;
            secondsWithoutContact = 0f;
            canEarlyVote = false;
        }

        byte chosen;
        if (canMidnight && canEarlyVote)
        {
            chosen = Random.value < 0.5f ? VariantMidnight : VariantEarlyVote;
        }
        else if (canMidnight)
        {
            chosen = VariantMidnight;
        }
        else if (canEarlyVote)
        {
            chosen = VariantEarlyVote;
        }
        else if (ignore)
        {
            // Debug preview with IgnoreConditions: allow testing either variant cleanly.
            bool hasTeammate = CountLivingTeammates(player, startOfRound) > 0;
            bool hasMidnightDialogue = timeOfDay.shipLeavingSoonDialogue != null && timeOfDay.shipLeavingSoonDialogue.Length > 0;
            if (hasTeammate && !player.isInsideFactory)
            {
                chosen = VariantEarlyVote;
            }
            else if (hasMidnightDialogue && (!hasTeammate || Random.value < 0.5f))
            {
                chosen = VariantMidnight;
            }
            else
            {
                chosen = hasTeammate ? VariantEarlyVote : VariantMidnight;
            }
        }
        else
        {
            LastFailure = "neither fake midnight nor fake early vote conditions are met";
            return false;
        }

        float fakeLeaveTime = Mathf.Clamp(timeOfDay.normalizedTimeOfDay + FakeLeaveLead, 0f, 0.99f);
        DialogueSegment[]? segments = BuildSegments(chosen, fakeLeaveTime, timeOfDay, hud);
        if (segments == null || segments.Length == 0)
        {
            LastFailure = "vanilla warning dialogue unavailable";
            return false;
        }

        ActiveTexts.Clear();
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] != null && segments[i].bodyText != null)
            {
                ActiveTexts.Add(segments[i].bodyText);
            }
        }

        showing = true;
        activeVariant = chosen;
        shownAt = Time.time;
        if (!ignore)
        {
            usedToday = true;
        }
        LastSource = null;
        LastSubtype = chosen == VariantMidnight ? "midnight" : "early_vote";

        hud.ReadDialogue(segments);
        SymptomTracker.NoteOutput(SymptomTracker.OutputFlag.Hud | SymptomTracker.OutputFlag.Audio);
        if (hud.shipLeavingEarlyIcon != null)
        {
            hud.shipLeavingEarlyIcon.enabled = true;
        }
        SpectatorSync.SendFakeShipWarningStart(chosen, fakeLeaveTime);

        string detail = chosen == VariantMidnight
            ? Invariant($"midnight after {SanityMeter.CurrentInsideTripSeconds:F0}s inside (dayFrac {timeOfDay.normalizedTimeOfDay:F2})")
            : Invariant($"early_vote after {secondsWithoutContact:F0}s without contact (fake return {hud.GetClockTimeFormatted(fakeLeaveTime, timeOfDay.numberOfHours, createNewLine: false)})");
        Telemetry.Event("FAKE_SHIP_WARNING", chosen, detail);
        return true;
    }

    internal override void ResetDay()
    {
        if (showing)
        {
            TimeOfDay timeOfDay = TimeOfDay.Instance;
            StartOfRound startOfRound = StartOfRound.Instance;
            ClearWarning("day ended", realWarningArrived: RealWarningShown(timeOfDay, startOfRound));
        }
        usedToday = false;
        secondsWithoutContact = 0f;
        contactCheckTimer = 0f;
        lastHadContact = false;
        lastRealWarningShown = false;
        ActiveTexts.Clear();
    }

    // Builds fresh vanilla-identical DialogueSegment copies without ever mutating TimeOfDay's own arrays.
    internal static DialogueSegment[]? BuildSegments(byte variant, float fakeLeaveTime, TimeOfDay timeOfDay, HUDManager hud)
    {
        if (variant == VariantMidnight)
        {
            DialogueSegment[]? src = timeOfDay.shipLeavingSoonDialogue;
            if (src == null || src.Length == 0)
            {
                return null;
            }
            DialogueSegment[] copy = new DialogueSegment[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                DialogueSegment s = src[i];
                copy[i] = new DialogueSegment
                {
                    speakerText = s != null ? s.speakerText : "PILOT COMPUTER",
                    bodyText = s != null ? s.bodyText : "",
                    waitTime = s != null && s.waitTime > 0f ? s.waitTime : 4f,
                };
            }
            return copy;
        }

        if (variant == VariantEarlyVote)
        {
            string speaker = "PILOT COMPUTER";
            float wait = 5f;
            if (timeOfDay.shipLeavingEarlyDialogue != null && timeOfDay.shipLeavingEarlyDialogue.Length > 0
                && timeOfDay.shipLeavingEarlyDialogue[0] != null)
            {
                DialogueSegment template = timeOfDay.shipLeavingEarlyDialogue[0];
                if (!string.IsNullOrEmpty(template.speakerText))
                {
                    speaker = template.speakerText;
                }
                if (template.waitTime > 0f)
                {
                    wait = template.waitTime;
                }
            }
            string clock = hud.GetClockTimeFormatted(Mathf.Clamp(fakeLeaveTime, 0f, 0.99f), timeOfDay.numberOfHours, createNewLine: false);
            return new[]
            {
                new DialogueSegment
                {
                    speakerText = speaker,
                    bodyText = "WARNING! Please return by " + clock + ". A vote has been cast, and the autopilot ship will leave early.",
                    waitTime = wait,
                },
            };
        }

        return null;
    }

    internal static bool CanReadDialogue(HUDManager hud)
    {
        return hud != null
            && hud.dialogueBoxAnimator != null
            && hud.dialogeBoxHeaderText != null
            && hud.dialogeBoxText != null
            && hud.dialogueBoxSFX != null
            && hud.dialogueBleeps != null
            && hud.dialogueBleeps.Length > 0;
    }

    internal static void CloseOwnDialogue(HUDManager hud, List<string> ownedTexts)
    {
        if (hud == null || hud.dialogueBoxAnimator == null || hud.dialogeBoxText == null || ownedTexts.Count == 0)
        {
            return;
        }
        string currentText = hud.dialogeBoxText.text;
        bool ours = false;
        for (int i = 0; i < ownedTexts.Count; i++)
        {
            if (currentText == ownedTexts[i])
            {
                ours = true;
                break;
            }
        }
        if (!ours)
        {
            return;
        }
        if (hud.readDialogueCoroutine != null)
        {
            hud.StopCoroutine(hud.readDialogueCoroutine);
            hud.readDialogueCoroutine = null;
        }
        hud.dialogueBoxAnimator.SetBool("Open", false);
    }

    private static void ClearWarning(string why, bool realWarningArrived)
    {
        float lasted = Time.time - shownAt;
        byte variant = activeVariant;
        showing = false;
        activeVariant = 0;

        if (!realWarningArrived)
        {
            HUDManager hud = HUDManager.Instance;
            TimeOfDay timeOfDay = TimeOfDay.Instance;
            StartOfRound startOfRound = StartOfRound.Instance;
            if (hud != null)
            {
                if (hud.shipLeavingEarlyIcon != null && !RealWarningShown(timeOfDay, startOfRound))
                {
                    hud.shipLeavingEarlyIcon.enabled = false;
                }
                CloseOwnDialogue(hud, ActiveTexts);
            }
        }

        ActiveTexts.Clear();
        SpectatorSync.SendFakeShipWarningEnd();
        if (instance != null)
        {
            SymptomTracker.EndReason endReason = why == "died" ? SymptomTracker.EndReason.InterruptedDeath
                : why == "day ended" ? SymptomTracker.EndReason.Teardown
                : why == "real ship warning" ? SymptomTracker.EndReason.InterruptedRealEvent
                : why == "timeout" ? SymptomTracker.EndReason.Timeout
                : why == "stepped onto ship" ? SymptomTracker.EndReason.InterruptedShip
                : why == "stepped outside" ? SymptomTracker.EndReason.InterruptedArea
                : why == "teammate contact" ? SymptomTracker.EndReason.InterruptedRealEvent
                : SymptomTracker.EndReason.Completed;
            SymptomTracker.End(instance, endReason);
        }
        string kind = variant == VariantMidnight ? "midnight" : "early_vote";
        string shortWhy = why.Contains("outside") ? "exited"
            : why.Contains("contact") ? "contact"
            : why.Contains("ship") && why.Contains("stepped") ? "ship"
            : why.Contains("real") ? "real_warning"
            : why.Contains("timeout") ? "timeout"
            : why.Contains("died") ? "died"
            : "ended";
        DayStats.NoteEventOutcome("FakeShipWarning", shortWhy);
        Telemetry.Event("FAKE_SHIP_WARNING_END", lasted, Invariant($"{kind} cleared ({why}) after {lasted:F1}s"));
    }

    private static bool CanFireMidnight(PlayerControllerB player, TimeOfDay timeOfDay)
    {
        if (!DayLength.Measured)
        {
            return false;
        }
        return player.isInsideFactory
            && SanityMeter.CurrentInsideTripSeconds >= MinInsideSeconds
            && timeOfDay.normalizedTimeOfDay <= MaxMidnightDayFraction
            && timeOfDay.shipLeavingSoonDialogue != null
            && timeOfDay.shipLeavingSoonDialogue.Length > 0;
    }

    private static bool CanFireEarlyVote(PlayerControllerB player, StartOfRound startOfRound, TimeOfDay timeOfDay)
    {
        return !player.isInHangarShipRoom
            && timeOfDay.normalizedTimeOfDay <= MaxEarlyVoteDayFraction
            && CountLivingTeammates(player, startOfRound) >= 1
            && secondsWithoutContact >= MinNoContactSeconds
            && !lastHadContact;
    }

    internal static bool RealShipLeaving(TimeOfDay timeOfDay, StartOfRound startOfRound)
    {
        return timeOfDay.shipLeavingAlertCalled
            || timeOfDay.votesForShipToLeaveEarly > 0
            || timeOfDay.shipLeaveAutomaticallyTime < 0.99f
            || startOfRound.shipIsLeaving;
    }

    internal static bool RealWarningShown(TimeOfDay? timeOfDay, StartOfRound? startOfRound)
    {
        return (timeOfDay != null && (timeOfDay.shipLeavingAlertCalled || timeOfDay.shipLeaveAutomaticallyTime < 0.99f))
            || (startOfRound != null && startOfRound.shipIsLeaving);
    }

    private static int CountLivingTeammates(PlayerControllerB me, StartOfRound startOfRound)
    {
        PlayerControllerB[]? players = startOfRound.allPlayerScripts;
        if (players == null)
        {
            return 0;
        }
        int count = 0;
        for (int i = 0; i < players.Length; i++)
        {
            PlayerControllerB other = players[i];
            if (other != null && other != me && other.isPlayerControlled && !other.isPlayerDead)
            {
                count++;
            }
        }
        return count;
    }

    // Any sight, proximity, walkie, or voice contact from a living teammate resets the 60s counter and clears a fake early vote.
    private static bool HasTeammateContact(PlayerControllerB me, StartOfRound startOfRound)
    {
        PlayerControllerB[]? players = startOfRound.allPlayerScripts;
        if (players == null)
        {
            return false;
        }

        bool localHasWalkie = HasPoweredWalkie(me);
        Vector3 eyePos = PlayerUtil.EyeOrigin(me);
        Vector3 eyeForward = PlayerUtil.EyeForward(me);
        Vector3 mePos = me.transform.position;
        int walls = startOfRound.collidersAndRoomMask;

        for (int i = 0; i < players.Length; i++)
        {
            PlayerControllerB other = players[i];
            if (other == null || other == me || !other.isPlayerControlled || other.isPlayerDead)
            {
                continue;
            }

            // 1. Walkie transmission heard by local player (works across inside/outside).
            if (other.speakingToWalkieTalkie && localHasWalkie)
            {
                return true;
            }

            if (other.isInsideFactory != me.isInsideFactory)
            {
                continue;
            }

            Vector3 otherPos = other.transform.position;
            float dist = Vector3.Distance(mePos, otherPos);

            // 2. Proximity (same area / close enough to hear steps or presence).
            if (dist <= ProximityContactRadius)
            {
                return true;
            }

            // 3. Audible proximity voice chat.
            if (other.voicePlayerState != null && other.voicePlayerState.IsSpeaking && other.voicePlayerState.Volume > 0.01f)
            {
                float voiceRange = other.currentVoiceChatAudioSource != null
                    ? Mathf.Max(20f, other.currentVoiceChatAudioSource.maxDistance)
                    : DefaultVoiceRange;
                if (dist <= voiceRange)
                {
                    return true;
                }
            }

            // 4. Direct line of sight.
            if (dist <= SightContactRange)
            {
                Vector3 target = otherPos + Vector3.up * 1.3f;
                if (Vector3.Angle(eyeForward, target - eyePos) <= SightHalfAngle
                    && !Physics.Linecast(eyePos, target, walls, QueryTriggerInteraction.Ignore))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Checks both vanilla holding flag and WalkieTalkie.allWalkieTalkies (covers pocketed and reserved-slot walkies).
    private static bool HasPoweredWalkie(PlayerControllerB player)
    {
        if (player.holdingWalkieTalkie)
        {
            return true;
        }
        List<WalkieTalkie>? all = WalkieTalkie.allWalkieTalkies;
        if (all != null)
        {
            for (int i = 0; i < all.Count; i++)
            {
                WalkieTalkie walkie = all[i];
                if (walkie != null && walkie.isBeingUsed && walkie.playerHeldBy == player)
                {
                    return true;
                }
            }
        }
        return PlayerUtil.CarriesWalkie(player, poweredOnly: true);
    }
}
