using System.Collections;
using System.Collections.Generic;

using GameNetcodeStuff;

using UnityEngine;

using static System.FormattableString;



namespace Sanity.Symptoms;



internal sealed partial class PresenceSymptom

{

    // ---- Audio, surface, environment & foley ----

    private static void PlaySingleStep(PlayerControllerB player, bool sprinting)
    {
        if (feet == null)
        {
            return;
        }
        int surface = SurfaceAt(position, player);
        PhantomStepsSymptom.PlayStep(feet, position + Vector3.up * 0.3f, surface, sprinting);
        lastStepAt = Time.time;
        hasPlayedAudio = true;
        lastAudioAt = Time.time;
    }

    private static int SurfaceAt(Vector3 worldPos, PlayerControllerB fallbackPlayer)
    {
        if (hasResolvedSurface && (worldPos - lastSurfacePos).sqrMagnitude < 0.64f)
        {
            return resolvedSurface;
        }
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.footstepSurfaces == null || startOfRound.footstepSurfaces.Length == 0)
        {
            return 0;
        }

        int surface = fallbackPlayer.currentFootstepSurfaceIndex;
        if (Physics.Raycast(worldPos + Vector3.up * 0.8f, Vector3.down, out RaycastHit hit, 4f, startOfRound.walkableSurfacesMask, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.GetComponent<Terrain>() != null)
            {
                // Outdoors on terrain: match the moon's terrain surface if player is also outside, else grass (4).
                surface = !fallbackPlayer.isInsideFactory ? fallbackPlayer.currentFootstepSurfaceIndex : 4;
            }
            else
            {
                for (int i = 0; i < startOfRound.footstepSurfaces.Length; i++)
                {
                    FootstepSurface entry = startOfRound.footstepSurfaces[i];
                    if (entry != null && !string.IsNullOrEmpty(entry.surfaceTag) && hit.collider.CompareTag(entry.surfaceTag))
                    {
                        surface = i;
                        break;
                    }
                }
            }
        }
        else if (inside)
        {
            surface = 0;   // metal grating/concrete fallback rather than player's outside/other floor
        }

        resolvedSurface = surface;
        lastSurfacePos = worldPos;
        hasResolvedSurface = true;
        return surface;
    }

    private static bool TryOpeningEnvCue(PlayerControllerB player)
    {
        if (inside)
        {
            if (TryDoorOrEntranceCue(player, nearbyOnly: false))
            {
                return true;
            }
            if (TryVentCue(player))
            {
                return true;
            }
            if (TryValveCue(player))
            {
                return true;
            }
        }
        return TryHumanFoleyCue(player);
    }

    private static void TryEnvironmentOrFoley(PlayerControllerB player, float distance)
    {
        if (distance > 16f)
        {
            return;
        }
        float roll = Random.value;
        if (inside)
        {
            if (roll < 0.28f && TryLocalFlicker(player))
            {
                return;
            }
            if (roll < 0.52f && TryDoorOrEntranceCue(player, nearbyOnly: true))
            {
                return;
            }
            if (roll < 0.68f && TryVentCue(player))
            {
                return;
            }
            if (roll < 0.80f && TryValveCue(player))
            {
                return;
            }
        }
        TryHumanFoleyCue(player);
    }

    private static bool TryLocalFlicker(PlayerControllerB player, bool force = false)
    {
        if (!inside || (!force && (flickers >= MaxFlickers || Time.time - lastFlicker < FlickerGap)))
        {
            return false;
        }
        RoundManager rm = RoundManager.Instance;
        if (rm == null || !FlickerSymptom.FacilityHasPower(rm))
        {
            return false;
        }
        if (FlickerLocalLightsAt(position, FlickerRadius) == 0)
        {
            return false;
        }
        SpectatorSync.SendLocalFlicker(position, FlickerRadius);
        flickers++;
        lastFlicker = Time.time;
        Note("local light flickered");
        return true;
    }

    internal static int FlickerLocalLightsAt(Vector3 point, float radius)
    {
        RoundManager rm = RoundManager.Instance;
        if (rm == null || !FlickerSymptom.FacilityHasPower(rm) || rm.allPoweredLightsAnimators == null)
        {
            return 0;
        }
        int count = 0;
        float sqrRadius = radius * radius;
        for (int i = 0; i < rm.allPoweredLightsAnimators.Count; i++)
        {
            Animator anim = rm.allPoweredLightsAnimators[i];
            if (anim == null || !anim.gameObject.activeInHierarchy)
            {
                continue;
            }
            if ((anim.transform.position - point).sqrMagnitude <= sqrRadius)
            {
                anim.SetTrigger("Flicker");
                count++;
            }
        }
        return count;
    }

    private static bool TryDoorOrEntranceCue(PlayerControllerB player, bool nearbyOnly)
    {
        if (doorCues >= 2 || Time.time - lastDoorAt < 7f)
        {
            return false;
        }
        Vector3 origin = player.transform.position;
        Vector3 bestPos = Vector3.zero;
        float bestDist = float.MaxValue;
        bool isWood = false;
        bool isEntrance = false;
        bool isLockedDoor = false;

        for (int i = 0; i < cachedDoors.Length; i++)
        {
            DoorLock door = cachedDoors[i];
            if (door == null || !door.gameObject.activeInHierarchy)
            {
                continue;
            }
            Vector3 p = door.transform.position;
            float dPlayer = Vector3.Distance(origin, p);
            float dPres = Vector3.Distance(position, p);
            if (dPlayer < 4f || dPlayer > 15f || (nearbyOnly && dPres > 6.5f))
            {
                continue;
            }
            if (!Observed && Seen(player, dPlayer, p))
            {
                continue;
            }
            if (dPres < bestDist)
            {
                bestDist = dPres;
                bestPos = p;
                AnimatedObjectTrigger trig = door.GetComponent<AnimatedObjectTrigger>();
                isWood = trig != null && trig.doorType == 1;
                isLockedDoor = door.isLocked;
                isEntrance = false;
            }
        }

        for (int i = 0; i < cachedEntrances.Length; i++)
        {
            EntranceTeleport ent = cachedEntrances[i];
            if (ent == null || !ent.gameObject.activeInHierarchy || ent.isEntranceToBuilding == inside)
            {
                continue;
            }
            Vector3 p = ent.transform.position;
            float dPlayer = Vector3.Distance(origin, p);
            float dPres = Vector3.Distance(position, p);
            if (dPlayer < 5f || dPlayer > 16f || (nearbyOnly && dPres > 7.5f))
            {
                continue;
            }
            if (!Observed && Seen(player, dPlayer, p))
            {
                continue;
            }
            if (dPres < bestDist)
            {
                bestDist = dPres;
                bestPos = p;
                isEntrance = true;
                RoundManager rm = RoundManager.Instance;
                isWood = rm != null && rm.currentDungeonType == 1;
            }
        }

        if (bestDist >= float.MaxValue)
        {
            return false;
        }

        FoleyKind kind;
        if (isEntrance)
        {
            kind = isWood ? (Random.value < 0.5f ? FoleyKind.CreakDoorWood : FoleyKind.ShutDoorWood)
                : (Random.value < 0.5f ? FoleyKind.CreakDoorMetal : FoleyKind.ShutDoorMetal);
        }
        else if (isLockedDoor)
        {
            kind = FoleyKind.DoorRattle;
        }
        else
        {
            bool open = Random.value < 0.5f;
            kind = isWood ? (open ? FoleyKind.WoodDoorOpen : FoleyKind.WoodDoorClose)
                : (open ? FoleyKind.SteelDoorOpen : FoleyKind.SteelDoorClose);
        }

        if (!PlayFoley(kind, bestPos + Vector3.up * 1.1f, Random.Range(0.92f, 1.06f), Random.Range(0.75f, 0.95f)))
        {
            return false;
        }
        lastDoorAt = Time.time;
        doorCues++;
        Note(isEntrance ? "entrance door cue" : "facility door cue");
        return true;
    }

    private static bool TryVentCue(PlayerControllerB player)
    {
        if (!inside || ventCues >= 1 || Time.time - lastVentAt < 10f)
        {
            return false;
        }
        RoundManager rm = RoundManager.Instance;
        if (rm == null || rm.allEnemyVents == null || rm.allEnemyVents.Length == 0)
        {
            return false;
        }

        Vector3 origin = player.transform.position;
        Vector3 bestPos = Vector3.zero;
        float bestDist = float.MaxValue;
        for (int i = 0; i < rm.allEnemyVents.Length; i++)
        {
            EnemyVent vent = rm.allEnemyVents[i];
            if (vent == null || vent.occupied || vent.ventIsOpen || vent.ventCrawlSFX == null)
            {
                continue;
            }
            Vector3 p = vent.transform.position;
            float dPlayer = Vector3.Distance(origin, p);
            float dPres = Vector3.Distance(position, p);
            if (dPlayer < 4.5f || dPlayer > 15f || dPres > 8f)
            {
                continue;
            }
            if (!Observed && Seen(player, dPlayer, p))
            {
                continue;
            }
            if (dPres < bestDist)
            {
                bestDist = dPres;
                bestPos = p;
            }
        }

        if (bestDist >= float.MaxValue)
        {
            return false;
        }
        if (!PlayFoley(FoleyKind.VentCrawl, bestPos, Random.Range(0.94f, 1.06f), 0.78f, maxDuration: 2.0f))
        {
            return false;
        }
        lastVentAt = Time.time;
        ventCues++;
        Note("vent crawl cue");
        return true;
    }

    private static bool TryValveCue(PlayerControllerB player)
    {
        if (!inside || valveCues >= 1 || Time.time - lastValveAt < 10f)
        {
            return false;
        }
        Vector3 origin = player.transform.position;
        Vector3 bestPos = Vector3.zero;
        float bestDist = float.MaxValue;
        for (int i = 0; i < cachedValves.Length; i++)
        {
            SteamValveHazard valve = cachedValves[i];
            if (valve == null || !valve.gameObject.activeInHierarchy)
            {
                continue;
            }
            Vector3 p = valve.transform.position;
            float dPlayer = Vector3.Distance(origin, p);
            float dPres = Vector3.Distance(position, p);
            if (dPlayer < 4.5f || dPlayer > 15f || dPres > 8f)
            {
                continue;
            }
            if (!Observed && Seen(player, dPlayer, p))
            {
                continue;
            }
            if (dPres < bestDist)
            {
                bestDist = dPres;
                bestPos = p;
            }
        }

        if (bestDist >= float.MaxValue)
        {
            return false;
        }
        FoleyKind kind = Random.value < 0.5f ? FoleyKind.ValveTwist : FoleyKind.ValveCrack;
        if (!PlayFoley(kind, bestPos, Random.Range(0.93f, 1.05f), 0.85f))
        {
            return false;
        }
        lastValveAt = Time.time;
        valveCues++;
        Note("steam valve cue");
        return true;
    }

    private static bool TryHumanFoleyCue(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null)
        {
            return false;
        }

        // Gated 3D world walkie squelch (strictly MP + walkie present in round).
        if (startOfRound.connectedPlayersAmount > 0 && AnyWalkieInRound(startOfRound) && Random.value < 0.25f)
        {
            FoleyKind wk = Random.value < 0.5f ? FoleyKind.WalkieStart : FoleyKind.WalkieStop;
            if (PlayFoley(wk, position + Vector3.up * 1.1f, Random.Range(0.94f, 1.06f), 0.85f))
            {
                Note("3D walkie click");
                return true;
            }
        }

        float roll = Random.value;
        if (roll < 0.28f)
        {
            if (PlayFoley(FoleyKind.FlashlightClick, position + Vector3.up * 1.1f, Random.Range(0.94f, 1.06f), 0.9f))
            {
                Note("flashlight click");
                return true;
            }
        }
        if (roll < 0.55f)
        {
            if (PlayFoley(FoleyKind.Grab, position + Vector3.up * 0.9f, Random.Range(0.9f, 1.08f), 0.8f))
            {
                Note("rummage grab");
                return true;
            }
        }
        if (roll < 0.78f)
        {
            int id = episodeId;
            if (PlayFoley(FoleyKind.Jump, position + Vector3.up * 0.4f, Random.Range(0.94f, 1.05f), 0.75f))
            {
                PhantomAudio.Run(DelayedLandCoroutine(id, 0.36f));
                Note("jump + land");
                return true;
            }
        }

        if (PlayFoley(FoleyKind.DragFoot, position + Vector3.up * 0.2f, Random.Range(0.88f, 1.04f), 0.75f))
        {
            Note("dragging step");
            return true;
        }
        return false;
    }

    private static IEnumerator DelayedLandCoroutine(int id, float delay)
    {
        for (float t = 0f; t < delay; t += Time.deltaTime)
        {
            yield return null;
            if (!active || id != episodeId || !SanityMeter.OnMoon)
            {
                yield break;
            }
        }
        PlayFoley(FoleyKind.LandSoft, position + Vector3.up * 0.2f, Random.Range(0.94f, 1.05f), 0.85f);
    }

    private static bool PlayFoley(FoleyKind kind, Vector3 worldPos, float pitch, float volume, float maxDuration = 0f)
    {
        if (!TryResolveFoleyClips((byte)kind, out AudioClip[]? clips, out AudioSource? template) || clips == null || clips.Length == 0)
        {
            return false;
        }
        int clipIdx = Random.Range(0, clips.Length);
        AudioClip? clip = clips[clipIdx];
        if (clip == null)
        {
            return false;
        }

        for (int i = TransientAudio.Count - 1; i >= 0; i--)
        {
            if (TransientAudio[i] == null)
            {
                TransientAudio.RemoveAt(i);
            }
        }
        AudioSource source = PhantomAudio.CreateSource("Sanity.PresenceFoley", template, worldPos, louder: true);
        source.pitch = pitch;
        if (maxDuration > 0f && clip.length > maxDuration)
        {
            source.clip = clip;
            source.volume = volume;
            source.Play();
            TransientAudio.Add(source.gameObject);
            Object.Destroy(source.gameObject, maxDuration);
        }
        else
        {
            source.PlayOneShot(clip, volume);
            TransientAudio.Add(source.gameObject);
            Object.Destroy(source.gameObject, clip.length / Mathf.Max(0.1f, pitch) + 0.5f);
        }

        SpectatorSync.SendPresenceFoley((byte)kind, clipIdx, worldPos, pitch, volume, louder: true);
        hasPlayedAudio = true;
        lastAudioAt = Time.time;
        return true;
    }

    internal static bool TryGetFoleyAudio(byte foleyKind, int clipIndex, out AudioClip? clip, out AudioSource? template)
    {
        clip = null;
        template = null;
        if (!TryResolveFoleyClips(foleyKind, out AudioClip[]? clips, out template) || clips == null || clips.Length == 0)
        {
            return false;
        }
        clip = clips[((clipIndex % clips.Length) + clips.Length) % clips.Length];
        return clip != null;
    }

    private static bool TryResolveFoleyClips(byte foleyKind, out AudioClip[]? clips, out AudioSource? template)
    {
        clips = null;
        template = null;
        StartOfRound startOfRound = StartOfRound.Instance;
        SoundManager sm = SoundManager.Instance;
        if (startOfRound == null)
        {
            return false;
        }
        EnsureSceneCaches(startOfRound);
        AudioSource? playerTemplate = null;
        PlayerControllerB? localPlayer = PlayerUtil.LocalPlayer();
        if (localPlayer != null)
        {
            playerTemplate = PhantomStepsSymptom.FootstepTemplate(localPlayer, startOfRound);
        }

        switch ((FoleyKind)foleyKind)
        {
            case FoleyKind.DragFoot:
                clips = startOfRound.playerDragFootSFX;
                template = playerTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.Jump:
                clips = startOfRound.playerJumpSFX != null ? new[] { startOfRound.playerJumpSFX } : null;
                template = playerTemplate;
                return clips != null;
            case FoleyKind.LandSoft:
                clips = startOfRound.playerHitGroundSoft != null ? new[] { startOfRound.playerHitGroundSoft } : null;
                template = playerTemplate;
                return clips != null;
            case FoleyKind.Grab:
                clips = startOfRound.playerGrabSFX;
                template = playerTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.Shove:
                clips = startOfRound.playerShoveSFX;
                template = playerTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.SteelDoorOpen:
                clips = sm != null ? sm.steelDoorOpenSFX : null;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.SteelDoorClose:
                clips = sm != null ? sm.steelDoorCloseSFX : null;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.WoodDoorOpen:
                clips = sm != null ? sm.woodDoorOpenSFX : null;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.WoodDoorClose:
                clips = sm != null ? sm.woodDoorCloseSFX : null;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.CreakDoorMetal:
                clips = startOfRound.creakOpenDoorMetal;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.CreakDoorWood:
                clips = startOfRound.creakOpenDoorWooden;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.ShutDoorMetal:
                clips = startOfRound.shutDoorMetal;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.ShutDoorWood:
                clips = startOfRound.shutDoorWooden;
                template = DoorTemplate();
                return clips != null && clips.Length > 0;
            case FoleyKind.WaterSplash:
                clips = sm != null ? sm.waterSplashSFXSmall : null;
                template = playerTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.VentCrawl:
                return TryVentClip(out clips, out template);
            case FoleyKind.ValveTwist:
                return TryValveClip(twist: true, out clips, out template);
            case FoleyKind.ValveCrack:
                return TryValveClip(twist: false, out clips, out template);
            case FoleyKind.FlashlightClick:
                clips = flashlightClips;
                template = flashlightTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.WalkieStart:
                clips = walkieStartClips;
                template = walkieTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.WalkieStop:
                clips = walkieStopClips;
                template = walkieTemplate;
                return clips != null && clips.Length > 0;
            case FoleyKind.DoorRattle:
                return TryDoorRattleClip(out clips, out template);
            default:
                return false;
        }
    }



    // ---- Cache helpers (once per day/moon, never per-frame) ----

    private static void EnsureSceneCaches(StartOfRound startOfRound)
    {
        if (cachedSeed != startOfRound.randomMapSeed)
        {
            cachedSeed = startOfRound.randomMapSeed;
            cachedDoors = Object.FindObjectsOfType<DoorLock>();
            cachedEntrances = Object.FindObjectsOfType<EntranceTeleport>();
            cachedValves = Object.FindObjectsOfType<SteamValveHazard>();
        }
        EnsureItemClipCaches(startOfRound);
    }

    private static void EnsureItemClipCaches(StartOfRound? startOfRound)
    {
        if (cachedItemClips || startOfRound == null || startOfRound.allItemsList == null || startOfRound.allItemsList.itemsList == null)
        {
            return;
        }
        cachedItemClips = true;
        List<Item> items = startOfRound.allItemsList.itemsList;
        for (int i = 0; i < items.Count; i++)
        {
            Item item = items[i];
            if (item == null || item.spawnPrefab == null)
            {
                continue;
            }
            if (flashlightClips == null)
            {
                FlashlightItem flash = item.spawnPrefab.GetComponent<FlashlightItem>();
                if (flash != null && flash.flashlightClips != null && flash.flashlightClips.Length > 0)
                {
                    flashlightClips = flash.flashlightClips;
                    flashlightTemplate = flash.flashlightAudio;
                }
            }
            if (walkieStartClips == null)
            {
                WalkieTalkie walkie = item.spawnPrefab.GetComponent<WalkieTalkie>();
                if (walkie != null && walkie.startTransmissionSFX != null && walkie.startTransmissionSFX.Length > 0)
                {
                    walkieStartClips = walkie.startTransmissionSFX;
                    walkieStopClips = walkie.stopTransmissionSFX;
                    walkieTemplate = walkie.thisAudio;
                }
            }
        }
    }

    private static bool AnyWalkieInRound(StartOfRound startOfRound)
    {
        if (startOfRound.allPlayerScripts == null)
        {
            return false;
        }
        for (int i = 0; i < startOfRound.allPlayerScripts.Length; i++)
        {
            PlayerControllerB p = startOfRound.allPlayerScripts[i];
            if (p == null || !p.isPlayerControlled || p.isPlayerDead)
            {
                continue;
            }
            if (p.ItemOnlySlot is WalkieTalkie)
            {
                return true;
            }
            if (p.ItemSlots == null)
            {
                continue;
            }
            for (int s = 0; s < p.ItemSlots.Length; s++)
            {
                if (p.ItemSlots[s] is WalkieTalkie)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static AudioSource? DoorTemplate()
    {
        for (int i = 0; i < cachedDoors.Length; i++)
        {
            DoorLock d = cachedDoors[i];
            if (d != null)
            {
                AnimatedObjectTrigger trig = d.GetComponent<AnimatedObjectTrigger>();
                if (trig != null && trig.thisAudioSource != null)
                {
                    return trig.thisAudioSource;
                }
                if (d.doorLockSFX != null)
                {
                    return d.doorLockSFX;
                }
            }
        }
        return null;
    }

    private static bool TryDoorRattleClip(out AudioClip[]? clips, out AudioSource? template)
    {
        for (int i = 0; i < cachedDoors.Length; i++)
        {
            DoorLock d = cachedDoors[i];
            if (d != null && d.pickingLockSFX != null)
            {
                clips = new[] { d.pickingLockSFX };
                template = d.doorLockSFX;
                return true;
            }
        }
        clips = null;
        template = null;
        return false;
    }

    private static bool TryVentClip(out AudioClip[]? clips, out AudioSource? template)
    {
        RoundManager rm = RoundManager.Instance;
        if (rm != null && rm.allEnemyVents != null)
        {
            for (int i = 0; i < rm.allEnemyVents.Length; i++)
            {
                EnemyVent v = rm.allEnemyVents[i];
                if (v != null && v.ventCrawlSFX != null)
                {
                    clips = new[] { v.ventCrawlSFX };
                    template = v.ventAudio;
                    return true;
                }
            }
        }
        clips = null;
        template = null;
        return false;
    }

    private static bool TryValveClip(bool twist, out AudioClip[]? clips, out AudioSource? template)
    {
        for (int i = 0; i < cachedValves.Length; i++)
        {
            SteamValveHazard v = cachedValves[i];
            if (v != null)
            {
                AudioClip c = twist ? v.valveTwistSFX : v.valveCrackSFX;
                if (c != null)
                {
                    clips = new[] { c };
                    template = v.valveAudio;
                    return true;
                }
            }
        }
        clips = null;
        template = null;
        return false;
    }

    private static void UpdateMarker()
    {
        bool want = active && Plugin.ShowPresence.Value;
        if (want && marker == null)
        {
            marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "Sanity.PresenceMarker";
            Object.Destroy(marker.GetComponent<Collider>());
            marker.transform.localScale = Vector3.one * 0.4f;
            Renderer renderer = marker.GetComponent<Renderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Shader shader = Shader.Find("HDRP/Unlit");
            if (shader != null)
            {
                markerMaterial = new Material(shader);
                markerMaterial.SetColor("_UnlitColor", new Color(1f, 0.1f, 0.1f, 1f));
                renderer.material = markerMaterial;
            }
        }
        else if (!want && marker != null)
        {
            Object.Destroy(marker);
            marker = null;
            if (markerMaterial != null)
            {
                Object.Destroy(markerMaterial);
                markerMaterial = null;
            }
        }
        if (marker != null)
        {
            marker.transform.position = position + Vector3.up * 1.1f;
        }
    }

}

