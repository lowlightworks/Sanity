using System.IO;
using GameNetcodeStuff;
using Sanity.Symptoms;
using UnityEngine;

namespace Sanity;

internal static partial class SpectatorSync
{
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
        PlayOneShot3D("Sanity.SpectateSound", template, pos, clip, pitch, volume, louder: true, extra: extra);
    }

    private static void PlaySpectatedHumanStep(PlayerControllerB watched, PlayerControllerB localPlayer, BinaryReader r)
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

        AudioClip[]? clips = PlayerUtil.FootstepClips(surfaceIdx, out _);
        if (clips == null)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip == null)
        {
            return;
        }
        StartOfRound? startOfRound = StartOfRound.Instance;
        AudioSource? template = watched.movementAudio != null
            ? watched.movementAudio
            : startOfRound != null ? PhantomStepsSymptom.FootstepTemplate(localPlayer, startOfRound) : null;
        PlayOneShot3D("Sanity.SpectateStep", template, pos, clip, pitch, volume);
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
            PlayOneShot3D("Sanity.SpectateHit", watched.movementAudio, pos, startOfRound.damageSFX, 1f, 1f, louder: false);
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
        float rawPitch = r.ReadSingle();
        float rawVol = r.ReadSingle();
        if (!IsFinite(rawPitch) || !IsFinite(rawVol))
        {
            return;
        }
        float pitch = Mathf.Clamp(rawPitch, 0.2f, 3f);
        float volume = Mathf.Clamp01(rawVol);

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
            PlayOneShot3D("Sanity.SpectateWalkieClick", walkie.thisAudio, walkie.transform.position, clip, pitch, volume, louder: false);
        }
    }

    private static void PlaySpectatedWalkieStep(BinaryReader r)
    {
        ulong walkieId = r.ReadUInt64();
        byte surfaceIdx = r.ReadByte();
        short clipIdx = r.ReadInt16();
        float rawGain = r.ReadSingle();
        if (!IsFinite(rawGain))
        {
            return;
        }
        float gain = Mathf.Clamp01(rawGain);

        WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
        AudioClip[]? clips = walkie != null && walkie.target != null ? PlayerUtil.FootstepClips(surfaceIdx, out _) : null;
        if (walkie == null || walkie.target == null || clips == null)
        {
            return;
        }
        AudioClip? clip = clips[((clipIdx % clips.Length) + clips.Length) % clips.Length];
        if (clip != null)
        {
            SpectatedWalkies.Add(walkieId);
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
        float rawGain = r.ReadSingle();
        if (!IsFinite(rawGain))
        {
            return;
        }
        float gain = Mathf.Clamp01(rawGain);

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
            SpectatedWalkies.Add(walkieId);
            walkie.target.PlayOneShot(clip, gain);
        }
    }

    private static void PlaySpectatedHazardSound(BinaryReader r)
    {
        byte hazardKind = r.ReadByte();
        Vector3 pos = ReadVec3(r);
        float rawPitch = r.ReadSingle();
        float rawVol = r.ReadSingle();
        if (!IsValidVec3(pos) || !IsFinite(rawPitch) || !IsFinite(rawVol))
        {
            return;
        }
        float pitch = Mathf.Clamp(rawPitch, 0.2f, 3f);
        float volume = Mathf.Clamp01(rawVol);

        if (!PhantomHazardSymptom.TryGetHazardAudio(hazardKind, out AudioClip? clip, out AudioSource? template) || clip == null)
        {
            return;
        }
        PlayOneShot3D("Sanity.SpectateHazard", template, pos, clip, pitch, volume * PhantomHazardSymptom.HazardVolume(), louder: true);
    }

    private static void PlaySpectatedPresenceFoley(BinaryReader r)
    {
        byte foleyKind = r.ReadByte();
        short clipIdx = r.ReadInt16();
        Vector3 pos = ReadVec3(r);
        float rawPitch = r.ReadSingle();
        float rawVol = r.ReadSingle();
        bool louder = r.ReadBoolean();
        if (!IsValidVec3(pos) || !IsFinite(rawPitch) || !IsFinite(rawVol))
        {
            return;
        }
        float pitch = Mathf.Clamp(rawPitch, 0.2f, 3f);
        float volume = Mathf.Clamp01(rawVol);

        if (!PresenceSymptom.TryGetFoleyAudio(foleyKind, clipIdx, out AudioClip? clip, out AudioSource? template) || clip == null)
        {
            return;
        }
        PlayOneShot3D("Sanity.SpectateFoley", template, pos, clip, pitch, volume, louder: louder);
    }

    private static void PlaySpectatedLocalFlicker(BinaryReader r)
    {
        Vector3 pos = ReadVec3(r);
        float rawRadius = r.ReadSingle();
        if (!IsValidVec3(pos) || !IsFinite(rawRadius))
        {
            return;
        }
        float radius = Mathf.Clamp(rawRadius, 1f, 20f);
        PresenceSymptom.FlickerLocalLightsAt(pos, radius);
    }

    private static void StartSpectatedFakeShipWarning(byte sourceSlot, BinaryReader r)
    {
        byte variant = r.ReadByte();
        float rawLeaveTime = r.ReadSingle();
        if (!IsFinite(rawLeaveTime))
        {
            return;
        }
        TimeOfDay timeOfDay = TimeOfDay.Instance;
        StartOfRound startOfRound = StartOfRound.Instance;
        HUDManager hud = HUDManager.Instance;
        if (timeOfDay == null || hud == null || startOfRound == null
            || FakeShipWarningSymptom.RealShipLeaving(timeOfDay, startOfRound)
            || !FakeShipWarningSymptom.CanReadDialogue(hud))
        {
            return;
        }

        float leaveTime = Mathf.Clamp(rawLeaveTime, 0f, 0.99f);
        DialogueSegment[]? segments = FakeShipWarningSymptom.BuildSegments(variant, leaveTime, timeOfDay, hud);
        if (segments == null || segments.Length == 0)
        {
            return;
        }

        SpectatedWarningTexts.Clear();
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] != null && segments[i].bodyText != null)
            {
                SpectatedWarningTexts.Add(segments[i].bodyText);
            }
        }

        fakeWarningActive = true;
        fakeWarningSourceSlot = sourceSlot;
        fakeWarningElapsed = 0f;

        hud.ReadDialogue(segments);
        if (hud.shipLeavingEarlyIcon != null)
        {
            hud.shipLeavingEarlyIcon.enabled = true;
        }
    }

    private static void EndSpectatedFakeShipWarning()
    {
        if (!fakeWarningActive)
        {
            return;
        }
        fakeWarningActive = false;
        fakeWarningSourceSlot = -1;
        fakeWarningElapsed = 0f;

        TimeOfDay timeOfDay = TimeOfDay.Instance;
        StartOfRound startOfRound = StartOfRound.Instance;
        HUDManager hud = HUDManager.Instance;
        if (hud != null && !FakeShipWarningSymptom.RealWarningShown(timeOfDay, startOfRound))
        {
            if (hud.shipLeavingEarlyIcon != null)
            {
                hud.shipLeavingEarlyIcon.enabled = false;
            }
            FakeShipWarningSymptom.CloseOwnDialogue(hud, SpectatedWarningTexts);
        }
        SpectatedWarningTexts.Clear();
    }
}
