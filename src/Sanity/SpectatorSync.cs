using System;
using System.Collections.Generic;
using System.IO;
using GameNetcodeStuff;
using Sanity.Symptoms;
using Unity.Netcode;
using UnityEngine;

namespace Sanity;

// Mirrors a living player's hallucinations for any dead teammate spectating them, so dead-cam spectating blends
// seamlessly into vanilla without indicators or immersion-breaking gaps. Sends zero network traffic unless the host
// supports Sanity and at least one teammate is currently dead, and cleans up every active sound/visual the instant
// the spectator switches targets, gets revived, or leaves the moon.
internal static class SpectatorSync
{
    private enum Kind : byte
    {
        MonsterSound = 1,
        HumanStep = 2,
        Flicker = 3,
        VanishItem = 4,
        HitFlinch = 5,
        LostTimeStart = 6,
        LostTimeEnd = 7,
        WalkieClick = 8,
        WalkieStatic = 9,
        WalkieRelayStep = 10,
        WalkieRelayMonster = 11,
        WalkieStop = 12,
    }

    private sealed class HiddenItemState
    {
        internal readonly List<Renderer> Renderers = new List<Renderer>();
        internal readonly List<Light> Lights = new List<Light>();
        internal readonly List<AudioSource> Muted = new List<AudioSource>();
        internal GameObject? ScanNode;
    }

    // Living-side cleanup tracking: only send end/restore packets for active events we previously broadcast.
    private static readonly HashSet<ulong> SentVanished = new HashSet<ulong>();
    private static readonly HashSet<ulong> SentWalkieRelays = new HashSet<ulong>();
    private static bool sentLostTime;

    // Spectator-side active state (strictly wiped on target change, revive, or round end).
    private static int watchingPlayerId = -1;
    private static readonly List<GameObject> ActiveAudio = new List<GameObject>();
    private static readonly Dictionary<ulong, HiddenItemState> HiddenItems = new Dictionary<ulong, HiddenItemState>();
    private static float nextItemRecheck;

    private static bool lostTimeActive;
    private static int lostTimeSourceSlot = -1;
    private static float lostTimeBaseOffset;
    private static float lostTimeFake;
    private static float lostTimeSlide;
    private static float lostTimeElapsed;

    internal static float LostTimeOffset { get; private set; }

    internal static bool IsCleanupKind(byte[] body)
    {
        if (body == null || body.Length == 0)
        {
            return false;
        }
        Kind kind = (Kind)body[0];
        if (kind == Kind.LostTimeEnd || kind == Kind.WalkieStop)
        {
            return true;
        }
        return kind == Kind.VanishItem && body.Length >= 10 && body[9] == 0;
    }

    // ---- Living-player senders ----

    internal static void SendMonsterSound(MonsterSound? sound, int clipIndex, Vector3 position, float pitch, float volume, float extraLoudness = 1f)
    {
        if (sound == null || !SanityNet.HasDeadListeners() || !MonsterSoundCatalog.TryGetIndices(sound, out byte catalogKind, out byte entryIdx, out byte soundIdx))
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.MonsterSound);
            w.Write(catalogKind);
            w.Write(entryIdx);
            w.Write(soundIdx);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            WriteVec3(w, position);
            w.Write(pitch);
            w.Write(volume);
            w.Write(extraLoudness);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendHumanStep(Vector3 position, int surfaceIndex, bool sprinting, int clipIndex, float pitch, float volume)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.HumanStep);
            WriteVec3(w, position);
            w.Write((byte)Mathf.Clamp(surfaceIndex, 0, 255));
            w.Write(sprinting);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(pitch);
            w.Write(volume);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendFlicker(bool flickerFlashlights, bool disableFlashlights)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.Flicker);
            w.Write(flickerFlashlights);
            w.Write(disableFlashlights);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendVanishItem(ulong itemNetId, bool hidden)
    {
        if (hidden)
        {
            if (!SanityNet.HasDeadListeners())
            {
                return;
            }
            SentVanished.Add(itemNetId);
        }
        else if (!SentVanished.Remove(itemNetId))
        {
            return;
        }

        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.VanishItem);
            w.Write(itemNetId);
            w.Write(hidden);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload, alwaysIfConnected: !hidden);
        }
    }

    internal static void SendHitFlinch(Vector3 position)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.HitFlinch);
            WriteVec3(w, position);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendLostTimeStart(float offset, float fakeSeconds, float slideSeconds, int cuePhase)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        sentLostTime = true;
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.LostTimeStart);
            w.Write(offset);
            w.Write(fakeSeconds);
            w.Write(slideSeconds);
            w.Write((sbyte)Mathf.Clamp(cuePhase, -1, 127));
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendLostTimeEnd()
    {
        if (!sentLostTime)
        {
            return;
        }
        sentLostTime = false;
        byte[]? payload = Encode(w => w.Write((byte)Kind.LostTimeEnd));
        if (payload != null)
        {
            SanityNet.SendSpectate(payload, alwaysIfConnected: true);
        }
    }

    internal static void SendWalkieClick(ulong walkieNetId, bool isStart, int clipIndex, float pitch, float volume)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.WalkieClick);
            w.Write(walkieNetId);
            w.Write(isStart);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(pitch);
            w.Write(volume);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendWalkieStatic(ulong walkieNetId)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.WalkieStatic);
            w.Write(walkieNetId);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendWalkieRelayStep(ulong walkieNetId, int surfaceIndex, int clipIndex, float gain)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        SentWalkieRelays.Add(walkieNetId);
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.WalkieRelayStep);
            w.Write(walkieNetId);
            w.Write((byte)Mathf.Clamp(surfaceIndex, 0, 255));
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(gain);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendWalkieRelayMonster(ulong walkieNetId, MonsterSound? sound, int clipIndex, float gain)
    {
        if (sound == null || !SanityNet.HasDeadListeners() || !MonsterSoundCatalog.TryGetIndices(sound, out byte catalogKind, out byte entryIdx, out byte soundIdx))
        {
            return;
        }
        SentWalkieRelays.Add(walkieNetId);
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.WalkieRelayMonster);
            w.Write(walkieNetId);
            w.Write(catalogKind);
            w.Write(entryIdx);
            w.Write(soundIdx);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(gain);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload);
        }
    }

    internal static void SendWalkieStop(ulong walkieNetId)
    {
        if (!SentWalkieRelays.Remove(walkieNetId))
        {
            return;
        }
        byte[]? payload = Encode(w =>
        {
            w.Write((byte)Kind.WalkieStop);
            w.Write(walkieNetId);
        });
        if (payload != null)
        {
            SanityNet.SendSpectate(payload, alwaysIfConnected: true);
        }
    }

    // ---- Per-frame lifecycle ----

    internal static void Tick(PlayerControllerB localPlayer)
    {
        if (!SanityMeter.OnMoon)
        {
            if (watchingPlayerId >= 0 || ActiveAudio.Count > 0 || HiddenItems.Count > 0 || lostTimeActive
                || SentVanished.Count > 0 || SentWalkieRelays.Count > 0 || sentLostTime)
            {
                ResetAll();
            }
            return;
        }

        int target = localPlayer.isPlayerDead && localPlayer.spectatedPlayerScript != null && !localPlayer.spectatedPlayerScript.isPlayerDead
            ? (int)localPlayer.spectatedPlayerScript.playerClientId
            : -1;
        if (target != watchingPlayerId)
        {
            CleanupEffects();
            watchingPlayerId = target;
        }

        for (int i = ActiveAudio.Count - 1; i >= 0; i--)
        {
            if (ActiveAudio[i] == null)
            {
                ActiveAudio.RemoveAt(i);
            }
        }

        if (HiddenItems.Count > 0 && Time.time >= nextItemRecheck)
        {
            nextItemRecheck = Time.time + 0.5f;
            MaintainHiddenItems();
        }

        if (lostTimeActive)
        {
            lostTimeElapsed += Time.deltaTime;
            PlayerControllerB? watched = localPlayer.spectatedPlayerScript;
            // Allow brief network lag after an exit before treating watched.isInsideFactory as back inside.
            if (watchingPlayerId < 0 || watched == null || (lostTimeElapsed >= 1.5f && watched.isInsideFactory) || lostTimeElapsed >= lostTimeFake + lostTimeSlide)
            {
                EndSpectatedLostTime();
            }
            else
            {
                LostTimeOffset = lostTimeElapsed <= lostTimeFake
                    ? lostTimeBaseOffset
                    : lostTimeBaseOffset * (1f - (lostTimeElapsed - lostTimeFake) / Mathf.Max(0.01f, lostTimeSlide));
            }
        }
    }

    internal static void ResetAll()
    {
        CleanupEffects();
        watchingPlayerId = -1;
        SentVanished.Clear();
        SentWalkieRelays.Clear();
        sentLostTime = false;
    }

    // ---- Spectator receiver ----

    internal static void HandleMessage(byte sourceSlot, byte[] body)
    {
        try
        {
            GameNetworkManager? gnm = GameNetworkManager.Instance;
            PlayerControllerB? localPlayer = gnm != null ? gnm.localPlayerController : null;
            if (localPlayer == null || !SanityMeter.OnMoon || body.Length == 0)
            {
                return;
            }

            using MemoryStream ms = new MemoryStream(body);
            using BinaryReader r = new BinaryReader(ms);
            Kind kind = (Kind)r.ReadByte();

            // Restores and walkie/time ends run even if we switched cameras or just revived so nothing stays stuck hidden.
            if (kind == Kind.VanishItem)
            {
                ulong netId = r.ReadUInt64();
                bool hidden = r.ReadBoolean();
                if (!hidden)
                {
                    RestoreItem(netId);
                    return;
                }
                if (!localPlayer.isPlayerDead || watchingPlayerId < 0 || sourceSlot != watchingPlayerId)
                {
                    return;
                }
                HideItem(netId);
                return;
            }
            if (kind == Kind.LostTimeEnd)
            {
                if (lostTimeActive && (sourceSlot == lostTimeSourceSlot || sourceSlot == watchingPlayerId))
                {
                    EndSpectatedLostTime();
                }
                return;
            }
            if (kind == Kind.WalkieStop)
            {
                ulong walkieId = r.ReadUInt64();
                WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
                if (walkie != null && walkie.target != null)
                {
                    walkie.target.Stop();
                }
                return;
            }

            PlayerControllerB? watched = localPlayer.spectatedPlayerScript;
            if (!localPlayer.isPlayerDead || watchingPlayerId < 0 || sourceSlot != watchingPlayerId || watched == null || watched.isPlayerDead)
            {
                return;
            }

            switch (kind)
            {
                case Kind.MonsterSound:
                    PlaySpectatedMonsterSound(r);
                    break;
                case Kind.HumanStep:
                    PlaySpectatedHumanStep(localPlayer, r);
                    break;
                case Kind.Flicker:
                {
                    bool flashlights = r.ReadBoolean();
                    bool disable = r.ReadBoolean();
                    RoundManager? rm = RoundManager.Instance;
                    if (rm != null)
                    {
                        rm.FlickerLights(flashlights, disable);
                    }
                    break;
                }
                case Kind.HitFlinch:
                    PlaySpectatedHit(watched, r);
                    break;
                case Kind.LostTimeStart:
                    StartSpectatedLostTime(sourceSlot, r);
                    break;
                case Kind.WalkieClick:
                    PlaySpectatedWalkieClick(r);
                    break;
                case Kind.WalkieStatic:
                {
                    ulong walkieId = r.ReadUInt64();
                    WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
                    if (walkie != null && walkie.thisAudio != null && walkie.playerDieOnWalkieTalkieSFX != null)
                    {
                        walkie.thisAudio.PlayOneShot(walkie.playerDieOnWalkieTalkieSFX);
                    }
                    break;
                }
                case Kind.WalkieRelayStep:
                    PlaySpectatedWalkieStep(r);
                    break;
                case Kind.WalkieRelayMonster:
                    PlaySpectatedWalkieMonster(r);
                    break;
            }
        }
        catch (Exception)
        {
            // Never disrupt spectating on malformed or out-of-date message payloads.
        }
    }

    private static void PlaySpectatedMonsterSound(BinaryReader r)
    {
        byte catalogKind = r.ReadByte();
        byte entryIdx = r.ReadByte();
        byte soundIdx = r.ReadByte();
        short clipIdx = r.ReadInt16();
        Vector3 pos = ReadVec3(r);
        float rawPitch = r.ReadSingle();
        float rawVol = r.ReadSingle();
        float rawExtra = r.ReadSingle();
        if (!IsValidVec3(pos) || !IsFinite(rawPitch) || !IsFinite(rawVol) || !IsFinite(rawExtra))
        {
            return;
        }
        float pitch = Mathf.Clamp(rawPitch, 0.2f, 3f);
        float volume = Mathf.Clamp01(rawVol);
        float extra = Mathf.Clamp(rawExtra, 1f, 3f);

        if (!MonsterSoundCatalog.TryGet(catalogKind, entryIdx, soundIdx, out MonsterEntry? entry, out MonsterSound? sound)
            || entry == null || sound == null)
        {
            return;
        }
        EnemyAI? example = MonsterSoundCatalog.FindExample(entry);
        AudioClip[]? clips = example != null ? sound.Clips(example) : null;
        if (example == null || clips == null || clips.Length == 0)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip == null)
        {
            return;
        }
        AudioSource? template = sound.Source(example);
        if (template == null)
        {
            template = example.creatureVoice;
        }
        AudioSource source = PhantomAudio.CreateSource("Sanity.SpectateSound", template, pos, louder: true, extra: extra);
        source.pitch = pitch;
        source.PlayOneShot(clip, volume);
        ActiveAudio.Add(source.gameObject);
        UnityEngine.Object.Destroy(source.gameObject, clip.length / pitch + 0.5f);
    }

    private static void PlaySpectatedHumanStep(PlayerControllerB localPlayer, BinaryReader r)
    {
        Vector3 pos = ReadVec3(r);
        byte surfaceIdx = r.ReadByte();
        r.ReadBoolean();   // sprinting flag reserved for future cues; volume is explicit below
        short clipIdx = r.ReadInt16();
        float rawPitch = r.ReadSingle();
        float rawVol = r.ReadSingle();
        if (!IsValidVec3(pos) || !IsFinite(rawPitch) || !IsFinite(rawVol))
        {
            return;
        }
        float pitch = Mathf.Clamp(rawPitch, 0.2f, 3f);
        float volume = Mathf.Clamp01(rawVol);

        StartOfRound? startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.footstepSurfaces == null || startOfRound.footstepSurfaces.Length == 0)
        {
            return;
        }
        int safeSurface = surfaceIdx < startOfRound.footstepSurfaces.Length ? surfaceIdx : 0;
        AudioClip[]? clips = startOfRound.footstepSurfaces[safeSurface]?.clips;
        if (clips == null || clips.Length == 0)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip == null)
        {
            return;
        }
        AudioSource? template = PhantomStepsSymptom.FootstepTemplate(localPlayer, startOfRound);
        AudioSource source = PhantomAudio.CreateSource("Sanity.SpectateStep", template, pos);
        source.pitch = pitch;
        source.PlayOneShot(clip, volume);
        ActiveAudio.Add(source.gameObject);
        UnityEngine.Object.Destroy(source.gameObject, clip.length / pitch + 0.5f);
    }

    private static void PlaySpectatedHit(PlayerControllerB watched, BinaryReader r)
    {
        Vector3 pos = ReadVec3(r);
        if (!IsValidVec3(pos))
        {
            return;
        }
        StartOfRound? startOfRound = StartOfRound.Instance;
        if (startOfRound != null && startOfRound.damageSFX != null)
        {
            AudioSource source = PhantomAudio.CreateSource("Sanity.SpectateHit", watched.movementAudio, pos, louder: false);
            source.PlayOneShot(startOfRound.damageSFX, 1f);
            ActiveAudio.Add(source.gameObject);
            UnityEngine.Object.Destroy(source.gameObject, startOfRound.damageSFX.length + 0.5f);
        }

        // Third-person flinch on the watched teammate only (living players never see it).
        if (watched.playerBodyAnimator != null && !watched.inSpecialInteractAnimation && !watched.twoHandedAnimation)
        {
            watched.playerBodyAnimator.SetTrigger("Damage");
        }
        watched.PlayQuickSpecialAnimation(0.7f);
    }

    private static void StartSpectatedLostTime(byte sourceSlot, BinaryReader r)
    {
        float rawOffset = r.ReadSingle();
        float rawFake = r.ReadSingle();
        float rawSlide = r.ReadSingle();
        sbyte cuePhase = r.ReadSByte();
        if (!IsFinite(rawOffset) || !IsFinite(rawFake) || !IsFinite(rawSlide))
        {
            return;
        }
        TimeOfDay? timeOfDay = TimeOfDay.Instance;
        if (timeOfDay == null)
        {
            return;
        }

        float offset = Mathf.Clamp(rawOffset, 0f, 1f);
        float fake = Mathf.Clamp(rawFake, 0.5f, 30f);
        float slide = Mathf.Clamp(rawSlide, 0.1f, 10f);

        lostTimeActive = true;
        lostTimeSourceSlot = sourceSlot;
        lostTimeBaseOffset = offset;
        lostTimeFake = fake;
        lostTimeSlide = slide;
        lostTimeElapsed = 0f;
        LostTimeOffset = offset;

        float shownFraction = Mathf.Clamp(timeOfDay.normalizedTimeOfDay + offset, 0f, 0.99f);
        if (timeOfDay.sunAnimator != null)
        {
            timeOfDay.sunAnimator.SetFloat("timeOfDay", shownFraction);
        }
        AudioClip[]? cues = timeOfDay.timeOfDayCues;
        if (cues != null && cuePhase >= 0 && cuePhase < cues.Length && cues[cuePhase] != null && timeOfDay.TimeOfDayMusic != null)
        {
            timeOfDay.PlayTimeMusicDelayed(cues[cuePhase], 0.5f);
        }
    }

    private static void EndSpectatedLostTime()
    {
        lostTimeActive = false;
        lostTimeSourceSlot = -1;
        lostTimeBaseOffset = 0f;
        LostTimeOffset = 0f;
    }

    private static void PlaySpectatedWalkieClick(BinaryReader r)
    {
        ulong walkieId = r.ReadUInt64();
        bool isStart = r.ReadBoolean();
        short clipIdx = r.ReadInt16();
        float pitch = Mathf.Clamp(r.ReadSingle(), 0.2f, 3f);
        float volume = Mathf.Clamp01(r.ReadSingle());

        WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
        if (walkie == null || walkie.thisAudio == null)
        {
            return;
        }
        AudioClip[]? clips = isStart ? walkie.startTransmissionSFX : walkie.stopTransmissionSFX;
        if (clips == null || clips.Length == 0)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip != null)
        {
            walkie.thisAudio.pitch = pitch;
            walkie.thisAudio.PlayOneShot(clip, volume);
        }
    }

    private static void PlaySpectatedWalkieStep(BinaryReader r)
    {
        ulong walkieId = r.ReadUInt64();
        byte surfaceIdx = r.ReadByte();
        short clipIdx = r.ReadInt16();
        float gain = Mathf.Clamp01(r.ReadSingle());

        WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
        StartOfRound? startOfRound = StartOfRound.Instance;
        if (walkie == null || walkie.target == null || startOfRound == null || startOfRound.footstepSurfaces == null || startOfRound.footstepSurfaces.Length == 0)
        {
            return;
        }
        int safeSurface = surfaceIdx < startOfRound.footstepSurfaces.Length ? surfaceIdx : 0;
        AudioClip[]? clips = startOfRound.footstepSurfaces[safeSurface]?.clips;
        if (clips == null || clips.Length == 0)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip != null)
        {
            walkie.target.PlayOneShot(clip, gain);
        }
    }

    private static void PlaySpectatedWalkieMonster(BinaryReader r)
    {
        ulong walkieId = r.ReadUInt64();
        byte catalogKind = r.ReadByte();
        byte entryIdx = r.ReadByte();
        byte soundIdx = r.ReadByte();
        short clipIdx = r.ReadInt16();
        float gain = Mathf.Clamp01(r.ReadSingle());

        WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
        if (walkie == null || walkie.target == null)
        {
            return;
        }
        if (!MonsterSoundCatalog.TryGet(catalogKind, entryIdx, soundIdx, out MonsterEntry? entry, out MonsterSound? sound)
            || entry == null || sound == null)
        {
            return;
        }
        EnemyAI? example = MonsterSoundCatalog.FindExample(entry);
        AudioClip[]? clips = example != null ? sound.Clips(example) : null;
        if (clips == null || clips.Length == 0)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip != null)
        {
            walkie.target.PlayOneShot(clip, gain);
        }
    }

    // ---- Spectator item hiding (visual + audio + scan node only; never colliders) ----

    private static void HideItem(ulong netId)
    {
        if (HiddenItems.ContainsKey(netId))
        {
            return;
        }
        GrabbableObject? item = FindNetworkObject<GrabbableObject>(netId);
        if (item == null)
        {
            return;
        }
        HiddenItemState state = new HiddenItemState();
        HideItemParts(item, state);
        ScanNodeProperties? node = item.GetComponentInChildren<ScanNodeProperties>();
        if (node != null && node.gameObject != item.gameObject && node.gameObject.activeSelf)
        {
            state.ScanNode = node.gameObject;
            state.ScanNode.SetActive(false);
        }
        HiddenItems[netId] = state;
    }

    private static void HideItemParts(GrabbableObject item, HiddenItemState state)
    {
        foreach (Renderer renderer in item.GetComponentsInChildren<Renderer>())
        {
            if (renderer.enabled && !state.Renderers.Contains(renderer))
            {
                renderer.enabled = false;
                state.Renderers.Add(renderer);
            }
        }
        foreach (Light light in item.GetComponentsInChildren<Light>())
        {
            if (light.enabled && !state.Lights.Contains(light))
            {
                light.enabled = false;
                state.Lights.Add(light);
            }
        }
        foreach (AudioSource source in item.GetComponentsInChildren<AudioSource>())
        {
            if (!source.mute && !state.Muted.Contains(source))
            {
                source.mute = true;
                state.Muted.Add(source);
            }
        }
    }

    private static void MaintainHiddenItems()
    {
        foreach (KeyValuePair<ulong, HiddenItemState> pair in HiddenItems)
        {
            HiddenItemState state = pair.Value;
            foreach (Renderer renderer in state.Renderers)
            {
                if (renderer != null && renderer.enabled)
                {
                    renderer.enabled = false;
                }
            }
            foreach (Light light in state.Lights)
            {
                if (light != null && light.enabled)
                {
                    light.enabled = false;
                }
            }
        }
    }

    private static void RestoreItem(ulong netId)
    {
        if (!HiddenItems.TryGetValue(netId, out HiddenItemState state))
        {
            return;
        }
        HiddenItems.Remove(netId);
        RestoreItemState(state);
    }

    private static void RestoreItemState(HiddenItemState state)
    {
        foreach (Renderer renderer in state.Renderers)
        {
            if (renderer != null)
            {
                renderer.enabled = true;
            }
        }
        foreach (Light light in state.Lights)
        {
            if (light != null)
            {
                light.enabled = true;
            }
        }
        foreach (AudioSource source in state.Muted)
        {
            if (source != null)
            {
                source.mute = false;
            }
        }
        if (state.ScanNode != null)
        {
            state.ScanNode.SetActive(true);
        }
    }

    private static void CleanupEffects()
    {
        for (int i = ActiveAudio.Count - 1; i >= 0; i--)
        {
            if (ActiveAudio[i] != null)
            {
                UnityEngine.Object.Destroy(ActiveAudio[i]);
            }
        }
        ActiveAudio.Clear();

        if (HiddenItems.Count > 0)
        {
            foreach (HiddenItemState state in HiddenItems.Values)
            {
                RestoreItemState(state);
            }
            HiddenItems.Clear();
        }
        EndSpectatedLostTime();
    }

    // ---- Helpers ----

    private static T? FindNetworkObject<T>(ulong netId) where T : Component
    {
        NetworkManager? nm = NetworkManager.Singleton;
        if (nm == null || nm.SpawnManager == null || nm.SpawnManager.SpawnedObjects == null)
        {
            return null;
        }
        if (!nm.SpawnManager.SpawnedObjects.TryGetValue(netId, out NetworkObject? obj) || obj == null)
        {
            return null;
        }
        return obj.GetComponent<T>();
    }

    private static byte[]? Encode(Action<BinaryWriter> write)
    {
        try
        {
            using MemoryStream ms = new MemoryStream(64);
            using BinaryWriter w = new BinaryWriter(ms);
            write(w);
            w.Flush();
            return ms.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void WriteVec3(BinaryWriter w, Vector3 v)
    {
        w.Write(v.x);
        w.Write(v.y);
        w.Write(v.z);
    }

    private static Vector3 ReadVec3(BinaryReader r)
    {
        return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static bool IsValidVec3(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
}
