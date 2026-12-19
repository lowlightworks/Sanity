using System;
using System.Diagnostics;
using GameNetcodeStuff;
using HarmonyLib;

namespace Sanity.Patches;

// Every patch here runs inside the game's own methods, so each one catches its own errors (see Safety).
[HarmonyPatch(typeof(PlayerControllerB))]
internal static class PlayerControllerBPatch
{
    private static readonly Stopwatch FrameWatch = new Stopwatch();
    private static bool wasDead;
    private static bool wasOnMoon;
    private static bool wasShipLeaving;
    // Phantom hit's flinch stays local: while it plays, the game's animation sync to other players waits a moment.
    [HarmonyPrefix]
    [HarmonyPatch("UpdatePlayerAnimationsToOtherClients")]
    private static bool AnimationSyncPrefix(PlayerControllerB __instance)
    {
        try
        {
            return !(Symptoms.PhantomHitSymptom.HoldAnimationSync && PlayerUtil.IsLocalPlayer(__instance));
        }
        catch (Exception e)
        {
            Safety.Report("the animation sync hook", e);
            return true;
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch("Update")]
    private static void UpdatePostfix(PlayerControllerB __instance)
    {
        if (!PlayerUtil.IsLocalPlayer(__instance))
        {
            return;
        }

        FrameWatch.Restart();

        try
        {
            SanityMeter.Tick(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("the sanity meter", e);
        }

        try
        {
            LootRecovery.Tick(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("loot recovery", e);
        }

        try
        {
            SanityDirector.Tick(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("the symptom director", e);
        }

        try
        {
            Diagnostics.Tick(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("diagnostics", e);
        }

        try
        {
            SymptomTracker.TickWatchdog(__instance);
            bool dead = __instance.isPlayerDead;
            bool onMoon = SanityMeter.OnMoon;
            StartOfRound sor = StartOfRound.Instance;
            bool shipLeaving = sor != null && sor.shipIsLeaving;
            if (dead && !wasDead)
            {
                SymptomTracker.AuditCleanState(__instance, "death");
            }
            if (!onMoon && wasOnMoon)
            {
                SymptomTracker.AuditCleanState(__instance, "orbit");
            }
            if (shipLeaving && !wasShipLeaving)
            {
                SymptomTracker.AuditCleanState(__instance, "ship_leaving");
            }
            wasDead = dead;
            wasOnMoon = onMoon;
            wasShipLeaving = shipLeaving;
        }
        catch (Exception e)
        {
            Safety.Report("the symptom tracker", e);
        }

        try
        {
            Telemetry.Tick(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("telemetry", e);
        }

        try
        {
            SanityNet.Tick();
        }
        catch (Exception e)
        {
            Safety.Report("network handshake", e);
        }

        try
        {
            SpectatorSync.Tick(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("spectator sync", e);
        }

        try
        {
            StatsPanel.TryShowInOrbit(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("the stats notice", e);
        }

        FrameWatch.Stop();
        SymptomTracker.NoteHitchMs((float)FrameWatch.Elapsed.TotalMilliseconds);
    }

    [HarmonyPrefix]
    [HarmonyPatch("JumpToFearLevel")]
    private static void JumpToFearLevelPrefix(out float __state)
    {
        __state = 0f;
        try
        {
            StartOfRound startOfRound = StartOfRound.Instance;
            __state = startOfRound != null ? startOfRound.fearLevel : 0f;
        }
        catch (Exception e)
        {
            Safety.Report("the fear hook", e);
        }
    }

    // Detects vanilla fear jumps so SanityMeter can respond (skipping spikes triggered by Sanity itself).
    [HarmonyPostfix]
    [HarmonyPatch("JumpToFearLevel")]
    private static void JumpToFearLevelPostfix(PlayerControllerB __instance, float __state)
    {
        try
        {
            StartOfRound startOfRound = StartOfRound.Instance;
            if (startOfRound == null || !PlayerUtil.IsLocalPlayer(__instance))
            {
                return;
            }

            if (startOfRound.fearLevel > __state)
            {
                SanityMeter.OnFearJump(__instance, __state, startOfRound.fearLevel);
            }
        }
        catch (Exception e)
        {
            Safety.Report("the fear hook", e);
        }
    }

    // Runs right after the game's PlayFootstepLocal (an animation event: one of our own footsteps). Phantom steps in
    // follow mode step a beat after each of ours. Same checks as the game's own method (it only plays then).
    [HarmonyPostfix]
    [HarmonyPatch("PlayFootstepLocal")]
    private static void PlayFootstepLocalPostfix(PlayerControllerB __instance)
    {
        try
        {
            GameNetworkManager networkManager = GameNetworkManager.Instance;
            if (networkManager == null || __instance != networkManager.localPlayerController
                || __instance.isClimbingLadder || __instance.inSpecialInteractAnimation || !__instance.isPlayerControlled)
            {
                return;
            }

            Symptoms.PhantomStepsSymptom.OnLocalStep(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("the footstep hook", e);
        }
    }

    // Runs just BEFORE the game's DamagePlayer. The sanity meter picks up the health drop itself;
    // this only tells it WHY (falls count for less).
    [HarmonyPrefix]
    [HarmonyPatch("DamagePlayer")]
    private static void DamagePlayerPrefix(PlayerControllerB __instance, CauseOfDeath causeOfDeath)
    {
        try
        {
            GameNetworkManager networkManager = GameNetworkManager.Instance;
            if (networkManager == null || __instance != networkManager.localPlayerController)
            {
                return;
            }

            SanityMeter.NoteDamageCause(causeOfDeath);
        }
        catch (Exception e)
        {
            Safety.Report("the damage hook", e);
        }
    }

    // Runs just BEFORE the game's SetItemInElevator: the moment an item counts as brought to the ship
    // (dropped in it, or carried in). Telemetry logs fresh scrap; the game's own popup fires on the same moment.
    [HarmonyPrefix]
    [HarmonyPatch("SetItemInElevator")]
    private static void SetItemInElevatorPrefix(PlayerControllerB __instance, bool droppedInShipRoom, GrabbableObject gObject)
    {
        try
        {
            if (!droppedInShipRoom || gObject == null || gObject.isInShipRoom)
            {
                return;
            }

            Telemetry.ScrapIntoShip(__instance, gObject);
        }
        catch (Exception e)
        {
            Safety.Report("the ship deposit hook", e);
        }
    }

    // Runs right after the game's KillPlayer. For our own player, the game only fills in
    // causeOfDeath later (when the server replies), so we take the cause straight from here.
    [HarmonyPostfix]
    [HarmonyPatch("KillPlayer")]
    private static void KillPlayerPostfix(PlayerControllerB __instance, CauseOfDeath causeOfDeath)
    {
        try
        {
            GameNetworkManager networkManager = GameNetworkManager.Instance;
            if (networkManager == null || __instance != networkManager.localPlayerController || !__instance.isPlayerDead)
            {
                return;
            }

            Symptoms.PhantomHitSymptom.ClearLost();
            Telemetry.LocalDied(causeOfDeath);
        }
        catch (Exception e)
        {
            Safety.Report("the death hook", e);
        }
    }
}
