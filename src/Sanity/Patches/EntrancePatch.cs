using System;
using GameNetcodeStuff;
using HarmonyLib;
using Sanity.Symptoms;

namespace Sanity.Patches;

// Lost time and fake ship warning exit hook: the game's own entrance teleport (main entrance and fire exits) moves
// the local player in or out of the facility. Right after it moves you out, they react in the same frame before
// anything outside is drawn. Every patch catches its own errors (see Safety).
[HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.TeleportPlayer))]
internal static class EntrancePatch
{
    // Before: were you inside? (__state carries it to the postfix.)
    [HarmonyPrefix]
    private static void Prefix(out bool __state)
    {
        __state = false;
        try
        {
            PlayerControllerB? player = PlayerUtil.LocalPlayer();
            __state = player != null && player.isInsideFactory;
        }
        catch (Exception e)
        {
            Safety.Report("the entrance hook", e);
        }
    }

    // After: inside before and outside now means you just left (a blocked entrance moves nobody).
    [HarmonyPostfix]
    private static void Postfix(bool __state)
    {
        try
        {
            PlayerControllerB? player = PlayerUtil.LocalPlayer();
            if (__state && player != null && !player.isInsideFactory && !player.isPlayerDead)
            {
                LostTimeSymptom.OnLeftFacility(player);
                FakeShipWarningSymptom.OnLeftFacility(player);
            }
        }
        catch (Exception e)
        {
            Safety.Report("the entrance hook", e);
        }
    }
}
