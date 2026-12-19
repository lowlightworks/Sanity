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
// the spectator switches targets, gets revived, or leaves the moon. Fear/dread spikes are never relayed to spectators.
internal static partial class SpectatorSync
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
        HazardSound = 13,
        FakeShipWarningStart = 14,
        FakeShipWarningEnd = 15,
        PresenceFoley = 16,
        LocalFlicker = 17,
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
    private static bool sentFakeShipWarning;

    // Spectator-side active state (strictly wiped on target change, revive, or round end).
    private static int watchingPlayerId = -1;
    private static readonly List<GameObject> ActiveAudio = new List<GameObject>();
    private static readonly HashSet<ulong> SpectatedWalkies = new HashSet<ulong>();
    private static readonly Dictionary<ulong, HiddenItemState> HiddenItems = new Dictionary<ulong, HiddenItemState>();
    private static float nextItemRecheck;

    private static bool lostTimeActive;
    private static int lostTimeSourceSlot = -1;
    private static float lostTimeBaseOffset;
    private static float lostTimeFake;
    private static float lostTimeSlide;
    private static float lostTimeElapsed;

    private static bool fakeWarningActive;
    private static int fakeWarningSourceSlot = -1;
    private static float fakeWarningElapsed;
    private static readonly List<string> SpectatedWarningTexts = new List<string>();

    internal static float LostTimeOffset { get; private set; }

    internal static bool IsCleanForTeardown =>
        ActiveAudio.Count == 0 && HiddenItems.Count == 0 && SpectatedWalkies.Count == 0
        && !lostTimeActive && !fakeWarningActive && LostTimeOffset == 0f;

    internal static bool IsCleanupKind(byte[] body)
    {
        if (body == null || body.Length == 0)
        {
            return false;
        }
        Kind kind = (Kind)body[0];
        if (kind == Kind.LostTimeEnd || kind == Kind.WalkieStop || kind == Kind.FakeShipWarningEnd)
        {
            return true;
        }
        return kind == Kind.VanishItem && body.Length >= 10 && body[9] == 0;
    }

    // ---- Per-frame lifecycle ----

    internal static void Tick(PlayerControllerB localPlayer)
    {
        if (!SanityMeter.OnMoon)
        {
            if (watchingPlayerId >= 0 || ActiveAudio.Count > 0 || HiddenItems.Count > 0 || lostTimeActive
                || fakeWarningActive || SentVanished.Count > 0 || SentWalkieRelays.Count > 0
                || sentLostTime || sentFakeShipWarning)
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

        if (fakeWarningActive)
        {
            fakeWarningElapsed += Time.deltaTime;
            TimeOfDay timeOfDay = TimeOfDay.Instance;
            StartOfRound startOfRound = StartOfRound.Instance;
            bool realLeaving = timeOfDay != null && startOfRound != null
                ? FakeShipWarningSymptom.RealShipLeaving(timeOfDay, startOfRound)
                : FakeShipWarningSymptom.RealWarningShown(timeOfDay, startOfRound);
            if (watchingPlayerId < 0 || realLeaving || fakeWarningElapsed >= 95f)
            {
                EndSpectatedFakeShipWarning();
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
        sentFakeShipWarning = false;
    }

    // ---- Spectator receiver ----

    internal static void HandleMessage(byte sourceSlot, byte[] body)
    {
        try
        {
            PlayerControllerB? localPlayer = PlayerUtil.LocalPlayer();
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
                DayStats.NoteSpectateRecv(kind.ToString());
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
            if (kind == Kind.FakeShipWarningEnd)
            {
                if (fakeWarningActive && (sourceSlot == fakeWarningSourceSlot || sourceSlot == watchingPlayerId))
                {
                    EndSpectatedFakeShipWarning();
                }
                return;
            }
            if (kind == Kind.WalkieStop)
            {
                ulong walkieId = r.ReadUInt64();
                if (SpectatedWalkies.Remove(walkieId))
                {
                    WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
                    if (walkie != null && walkie.target != null)
                    {
                        walkie.target.Stop();
                    }
                }
                return;
            }

            PlayerControllerB? watched = localPlayer.spectatedPlayerScript;
            if (!localPlayer.isPlayerDead || watchingPlayerId < 0 || sourceSlot != watchingPlayerId
                || watched == null || watched.isPlayerDead || (int)watched.playerClientId != sourceSlot)
            {
                return;
            }

            DayStats.NoteSpectateRecv(kind.ToString());
            switch (kind)
            {
                case Kind.MonsterSound:
                    PlaySpectatedMonsterSound(r);
                    break;
                case Kind.HumanStep:
                    PlaySpectatedHumanStep(watched, localPlayer, r);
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
                case Kind.HazardSound:
                    PlaySpectatedHazardSound(r);
                    break;
                case Kind.FakeShipWarningStart:
                    StartSpectatedFakeShipWarning(sourceSlot, r);
                    break;
                case Kind.PresenceFoley:
                    PlaySpectatedPresenceFoley(r);
                    break;
                case Kind.LocalFlicker:
                    PlaySpectatedLocalFlicker(r);
                    break;
            }
        }
        catch (Exception)
        {
            // Never disrupt spectating on malformed or out-of-date message payloads.
        }
    }

    private static void CleanupEffects()
    {
        if (SpectatedWalkies.Count > 0)
        {
            foreach (ulong walkieId in SpectatedWalkies)
            {
                WalkieTalkie? walkie = FindNetworkObject<WalkieTalkie>(walkieId);
                if (walkie != null && walkie.target != null)
                {
                    walkie.target.Stop();
                }
            }
            SpectatedWalkies.Clear();
        }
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
        EndSpectatedFakeShipWarning();
    }

    // ---- Shared helpers ----

    private static void SendIfWatched(Kind kind, Action<BinaryWriter> writePayload)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        SendEncoded(w =>
        {
            w.Write((byte)kind);
            writePayload(w);
        });
    }

    private static void SendEncoded(Action<BinaryWriter> write, bool alwaysIfConnected = false)
    {
        byte[]? payload = Encode(write);
        if (payload != null)
        {
            if (payload.Length > 0)
            {
                SymptomTracker.NoteOutput(SymptomTracker.OutputFlag.Net);
                if (!alwaysIfConnected && !IsCleanupKind(payload))
                {
                    DayStats.NoteSpectateSent(((Kind)payload[0]).ToString());
                }
            }
            SanityNet.SendSpectate(payload, alwaysIfConnected);
        }
    }

    private static void PlayOneShot3D(
        string name, AudioSource? template, Vector3 position, AudioClip clip,
        float pitch, float volume, bool louder = true, float extra = 1f)
    {
        AudioSource source = PhantomAudio.CreateSource(name, template, position, louder: louder, extra: extra);
        source.pitch = pitch;
        source.PlayOneShot(clip, volume);
        ActiveAudio.Add(source.gameObject);
        UnityEngine.Object.Destroy(source.gameObject, clip.length / pitch + 0.5f);
    }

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
