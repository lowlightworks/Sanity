using System;
using HarmonyLib;

namespace Sanity.Patches;

// Hooks RoundManager for loot recovery (scrap values) and phantom hazard interior spawner pool capture.
[HarmonyPatch(typeof(RoundManager))]
internal static class RoundManagerPatch
{
    private static bool failed;

    // Captures which hazard prefabs the generated interior's RandomMapObject spawners accept, right before
    // RoundManager.SpawnMapObjects() spawns hazards and destroys every RandomMapObject on the host/solo.
    [HarmonyPrefix]
    [HarmonyPatch("SpawnMapObjects")]
    private static void SpawnMapObjectsPrefix(RoundManager __instance)
    {
        try
        {
            Symptoms.PhantomHazardSymptom.OnBeforeSpawnMapObjects(__instance);
        }
        catch (Exception e)
        {
            Safety.Report("RoundManager.SpawnMapObjects", e);
        }
    }

    // Runs right after the game's SyncScrapValuesClientRpc: the host's message that gives every scrap item its value,
    // sent about 11 s after the scrap spawned. Until it arrives, scrap on everyone else's machine is worth 0.
    // Loot recovery counts the day's loot from the message's own list, so every player gets the same total.
    // This runs inside the game's network message handling, so it must never throw: on any error it warns once
    // and stops (loot recovery then falls back to counting the scene itself).
    [HarmonyPostfix]
    [HarmonyPatch("SyncScrapValuesClientRpc")]
    private static void SyncScrapValuesPostfix(int[] allScrapValue)
    {
        if (failed)
        {
            return;
        }

        try
        {
            LootRecovery.OnScrapValuesSynced(allScrapValue);
        }
        catch (Exception e)
        {
            failed = true;
            Plugin.Log.LogWarning($"Loot recovery: couldn't read the game's scrap values ({e.Message}); counting the scene instead.");
        }
    }
}
