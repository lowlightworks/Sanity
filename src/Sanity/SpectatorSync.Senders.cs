using Sanity.Symptoms;
using UnityEngine;

namespace Sanity;

internal static partial class SpectatorSync
{
    internal static void SendMonsterSound(MonsterSound? sound, int clipIndex, Vector3 position, float pitch, float volume, float extraLoudness = 1f)
    {
        if (sound == null || !MonsterSoundCatalog.TryGetIndices(sound, out byte catalogKind, out byte entryIdx, out byte soundIdx))
        {
            return;
        }
        SendIfWatched(Kind.MonsterSound, w =>
        {
            w.Write(catalogKind);
            w.Write(entryIdx);
            w.Write(soundIdx);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            WriteVec3(w, position);
            w.Write(pitch);
            w.Write(volume);
            w.Write(extraLoudness);
        });
    }

    internal static void SendHumanStep(Vector3 position, int surfaceIndex, bool sprinting, int clipIndex, float pitch, float volume)
    {
        SendIfWatched(Kind.HumanStep, w =>
        {
            WriteVec3(w, position);
            w.Write((byte)Mathf.Clamp(surfaceIndex, 0, 255));
            w.Write(sprinting);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(pitch);
            w.Write(volume);
        });
    }

    internal static void SendFlicker(bool flickerFlashlights, bool disableFlashlights)
    {
        SendIfWatched(Kind.Flicker, w =>
        {
            w.Write(flickerFlashlights);
            w.Write(disableFlashlights);
        });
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

        SendEncoded(w =>
        {
            w.Write((byte)Kind.VanishItem);
            w.Write(itemNetId);
            w.Write(hidden);
        }, alwaysIfConnected: !hidden);
    }

    internal static void SendHitFlinch(Vector3 position)
    {
        SendIfWatched(Kind.HitFlinch, w => WriteVec3(w, position));
    }

    internal static void SendLostTimeStart(float offset, float fakeSeconds, float slideSeconds, int cuePhase)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        sentLostTime = true;
        SendEncoded(w =>
        {
            w.Write((byte)Kind.LostTimeStart);
            w.Write(offset);
            w.Write(fakeSeconds);
            w.Write(slideSeconds);
            w.Write((sbyte)Mathf.Clamp(cuePhase, -1, 127));
        });
    }

    internal static void SendLostTimeEnd()
    {
        if (!sentLostTime)
        {
            return;
        }
        sentLostTime = false;
        SendEncoded(w => w.Write((byte)Kind.LostTimeEnd), alwaysIfConnected: true);
    }

    internal static void SendWalkieClick(ulong walkieNetId, bool isStart, int clipIndex, float pitch, float volume)
    {
        SendIfWatched(Kind.WalkieClick, w =>
        {
            w.Write(walkieNetId);
            w.Write(isStart);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(pitch);
            w.Write(volume);
        });
    }

    internal static void SendWalkieStatic(ulong walkieNetId)
    {
        SendIfWatched(Kind.WalkieStatic, w => w.Write(walkieNetId));
    }

    internal static void SendWalkieRelayStep(ulong walkieNetId, int surfaceIndex, int clipIndex, float gain)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        SentWalkieRelays.Add(walkieNetId);
        SendEncoded(w =>
        {
            w.Write((byte)Kind.WalkieRelayStep);
            w.Write(walkieNetId);
            w.Write((byte)Mathf.Clamp(surfaceIndex, 0, 255));
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(gain);
        });
    }

    internal static void SendWalkieRelayMonster(ulong walkieNetId, MonsterSound? sound, int clipIndex, float gain)
    {
        if (sound == null || !SanityNet.HasDeadListeners() || !MonsterSoundCatalog.TryGetIndices(sound, out byte catalogKind, out byte entryIdx, out byte soundIdx))
        {
            return;
        }
        SentWalkieRelays.Add(walkieNetId);
        SendEncoded(w =>
        {
            w.Write((byte)Kind.WalkieRelayMonster);
            w.Write(walkieNetId);
            w.Write(catalogKind);
            w.Write(entryIdx);
            w.Write(soundIdx);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            w.Write(gain);
        });
    }

    internal static void SendWalkieStop(ulong walkieNetId)
    {
        if (!SentWalkieRelays.Remove(walkieNetId))
        {
            return;
        }
        SendEncoded(w =>
        {
            w.Write((byte)Kind.WalkieStop);
            w.Write(walkieNetId);
        }, alwaysIfConnected: true);
    }

    internal static void SendHazardSound(byte hazardKind, Vector3 position, float pitch, float volume)
    {
        SendIfWatched(Kind.HazardSound, w =>
        {
            w.Write(hazardKind);
            WriteVec3(w, position);
            w.Write(pitch);
            w.Write(volume);
        });
    }

    internal static void SendFakeShipWarningStart(byte variant, float fakeLeaveTime)
    {
        if (!SanityNet.HasDeadListeners())
        {
            return;
        }
        sentFakeShipWarning = true;
        SendEncoded(w =>
        {
            w.Write((byte)Kind.FakeShipWarningStart);
            w.Write(variant);
            w.Write(fakeLeaveTime);
        });
    }

    internal static void SendFakeShipWarningEnd()
    {
        if (!sentFakeShipWarning)
        {
            return;
        }
        sentFakeShipWarning = false;
        SendEncoded(w => w.Write((byte)Kind.FakeShipWarningEnd), alwaysIfConnected: true);
    }

    internal static void SendPresenceFoley(byte foleyKind, int clipIndex, Vector3 position, float pitch, float volume, bool louder = true)
    {
        SendIfWatched(Kind.PresenceFoley, w =>
        {
            w.Write(foleyKind);
            w.Write((short)Mathf.Clamp(clipIndex, 0, short.MaxValue));
            WriteVec3(w, position);
            w.Write(pitch);
            w.Write(volume);
            w.Write(louder);
        });
    }

    internal static void SendLocalFlicker(Vector3 position, float radius)
    {
        SendIfWatched(Kind.LocalFlicker, w =>
        {
            WriteVec3(w, position);
            w.Write(radius);
        });
    }
}
