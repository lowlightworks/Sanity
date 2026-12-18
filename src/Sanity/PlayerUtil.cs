using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;

namespace Sanity;

// Shared player, camera, walkie, and footstep lookups reused across symptoms, patches, and telemetry.
internal static class PlayerUtil
{
    internal static PlayerControllerB? LocalPlayer()
    {
        GameNetworkManager networkManager = GameNetworkManager.Instance;
        return networkManager != null ? networkManager.localPlayerController : null;
    }

    internal static bool IsLocalPlayer(PlayerControllerB? player)
    {
        PlayerControllerB? local = LocalPlayer();
        return local != null && player == local;
    }

    internal static Vector3 EyeOrigin(PlayerControllerB player)
    {
        Camera? cam = player.gameplayCamera;
        return cam != null ? cam.transform.position : player.transform.position + Vector3.up * 1.6f;
    }

    internal static Vector3 EyeForward(PlayerControllerB player)
    {
        Camera? cam = player.gameplayCamera;
        return cam != null ? cam.transform.forward : player.transform.forward;
    }

    internal static float YawOf(PlayerControllerB player)
    {
        Camera? cam = player.gameplayCamera;
        return cam != null ? cam.transform.eulerAngles.y : player.transform.eulerAngles.y;
    }

    // Detects held, pocketed, or modded-slot walkies.
    internal static bool CarriesWalkie(PlayerControllerB player, bool poweredOnly = false)
    {
        if (!poweredOnly && player.holdingWalkieTalkie)
        {
            return true;
        }
        if (player.currentlyHeldObjectServer is WalkieTalkie held && (!poweredOnly || held.isBeingUsed))
        {
            return true;
        }
        List<WalkieTalkie>? all = WalkieTalkie.allWalkieTalkies;
        if (all != null)
        {
            for (int i = 0; i < all.Count; i++)
            {
                WalkieTalkie walkie = all[i];
                if (walkie != null && walkie.playerHeldBy == player && (!poweredOnly || walkie.isBeingUsed))
                {
                    return true;
                }
            }
        }
        if (player.ItemSlots != null)
        {
            for (int i = 0; i < player.ItemSlots.Length; i++)
            {
                if (player.ItemSlots[i] is WalkieTalkie walkie && (!poweredOnly || walkie.isBeingUsed))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static AudioClip[]? FootstepClips(int surfaceIndex, out int clampedIndex)
    {
        clampedIndex = 0;
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.footstepSurfaces == null || startOfRound.footstepSurfaces.Length == 0)
        {
            return null;
        }
        clampedIndex = surfaceIndex >= 0 && surfaceIndex < startOfRound.footstepSurfaces.Length ? surfaceIndex : 0;
        AudioClip[]? clips = startOfRound.footstepSurfaces[clampedIndex]?.clips;
        return clips != null && clips.Length > 0 ? clips : null;
    }
}
