using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Sanity;

// Lightweight Netcode for GameObjects (NGO) custom messaging layer.
// Zero hard dependencies and zero custom prefabs: Sanity stays silently standalone when the host doesn't have Sanity
// (or is a different protocol version). When the host and peers have Sanity, networked features turn on automatically.
internal static class SanityNet
{
    internal const byte ProtocolVersion = 1;

    private const string HelloChannel = "Lowlight.Sanity.Hello";
    private const string SpectateChannel = "Lowlight.Sanity.Spectate";
    private const string RoundIdChannel = "Lowlight.Sanity.RoundId";
    private const float HelloRetrySeconds = 3f;

    private static NetworkManager? registeredManager;
    private static bool hostSupported;
    private static readonly HashSet<ulong> SupportedClients = new HashSet<ulong>();
    private static float nextHelloRetry;
    private static int helloRetries;
    private static bool warned;
    private static uint currentRoundId;
    private static bool wasOnMoon;

    internal static bool HostSupported => hostSupported;

    internal static int PeerCount
    {
        get
        {
            NetworkManager? nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening)
            {
                return 0;
            }
            return nm.IsServer ? SupportedClients.Count : (hostSupported ? 1 : 0);
        }
    }

    internal static string DebugStatus
    {
        get
        {
            if (registeredManager == null || !registeredManager.IsListening)
            {
                return "offline";
            }
            if (registeredManager.IsServer)
            {
                return $"host ({SupportedClients.Count} synced peer(s))";
            }
            return hostSupported ? "client (synced with host)" : "client-only (host has no Sanity)";
        }
    }

    internal static void Tick()
    {
        NetworkManager? nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.CustomMessagingManager == null)
        {
            if (registeredManager != null)
            {
                Reset();
            }
            return;
        }

        if (registeredManager != nm)
        {
            Attach(nm);
        }

        if (!nm.IsServer && !hostSupported && helloRetries < 2 && Time.time >= nextHelloRetry)
        {
            helloRetries++;
            nextHelloRetry = Time.time + HelloRetrySeconds;
            SendHello(nm, NetworkManager.ServerClientId);
        }

        if (nm.IsServer)
        {
            bool onMoon = SanityMeter.OnMoon;
            if (onMoon && !wasOnMoon)
            {
                currentRoundId = GenerateRoundId();
                DayStats.NoteRoundId(currentRoundId);
                BroadcastRoundId(nm, currentRoundId);
            }
            else if (!onMoon && wasOnMoon)
            {
                currentRoundId = 0;
            }
            wasOnMoon = onMoon;
        }
    }

    internal static bool HasDeadListeners()
    {
        NetworkManager? nm = NetworkManager.Singleton;
        StartOfRound? startOfRound = StartOfRound.Instance;
        GameNetworkManager? gnm = GameNetworkManager.Instance;
        if (!hostSupported || nm == null || !nm.IsListening || startOfRound == null || gnm == null || startOfRound.allPlayerScripts == null)
        {
            return false;
        }

        PlayerControllerB? local = gnm.localPlayerController;
        if (nm.IsServer)
        {
            foreach (ulong cid in SupportedClients)
            {
                if (TryPlayerForClient(cid, out PlayerControllerB? peer) && peer != null && peer != local && peer.isPlayerDead)
                {
                    return true;
                }
            }
            return false;
        }

        foreach (PlayerControllerB? other in startOfRound.allPlayerScripts)
        {
            if (other != null && other != local && other.isPlayerDead && !other.disconnectedMidGame)
            {
                return true;
            }
        }
        return false;
    }

    internal static void SendSpectate(byte[] body, bool alwaysIfConnected = false)
    {
        NetworkManager? nm = NetworkManager.Singleton;
        StartOfRound? startOfRound = StartOfRound.Instance;
        GameNetworkManager? gnm = GameNetworkManager.Instance;
        if (!hostSupported || nm == null || !nm.IsListening || nm.CustomMessagingManager == null
            || startOfRound == null || gnm == null || gnm.localPlayerController == null)
        {
            return;
        }
        if (body == null || body.Length == 0 || body.Length > 512)
        {
            return;
        }
        if (!alwaysIfConnected && !HasDeadListeners())
        {
            return;
        }

        try
        {
            ulong rawSlot = gnm.localPlayerController.playerClientId;
            if (rawSlot > byte.MaxValue)
            {
                return;
            }
            byte localSlot = (byte)rawSlot;
            if (nm.IsServer)
            {
                RelayFromHost(nm, NetworkManager.ServerClientId, localSlot, body, alwaysIfConnected);
            }
            else
            {
                using FastBufferWriter writer = new FastBufferWriter(2 + body.Length, Allocator.Temp);
                writer.WriteValueSafe((ushort)body.Length, default(FastBufferWriter.ForPrimitives));
                writer.WriteBytesSafe(body, body.Length, 0);
                nm.CustomMessagingManager.SendNamedMessage(SpectateChannel, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void Attach(NetworkManager nm)
    {
        Reset();
        registeredManager = nm;
        nm.CustomMessagingManager.RegisterNamedMessageHandler(HelloChannel, OnHello);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(SpectateChannel, OnSpectate);
        nm.CustomMessagingManager.RegisterNamedMessageHandler(RoundIdChannel, OnRoundId);

        nm.OnClientStopped += OnNetworkStopped;
        nm.OnServerStopped += OnNetworkStopped;
        if (nm.IsServer)
        {
            hostSupported = true;
            nm.OnClientDisconnectCallback += OnClientDisconnected;
        }
        else
        {
            hostSupported = false;
            helloRetries = 1;
            nextHelloRetry = Time.time + HelloRetrySeconds;
            SendHello(nm, NetworkManager.ServerClientId);
        }
    }

    internal static void Reset()
    {
        if (registeredManager != null)
        {
            try
            {
                registeredManager.OnClientStopped -= OnNetworkStopped;
                registeredManager.OnServerStopped -= OnNetworkStopped;
                registeredManager.OnClientDisconnectCallback -= OnClientDisconnected;
                if (registeredManager.CustomMessagingManager != null)
                {
                    registeredManager.CustomMessagingManager.UnregisterNamedMessageHandler(HelloChannel);
                    registeredManager.CustomMessagingManager.UnregisterNamedMessageHandler(SpectateChannel);
                    registeredManager.CustomMessagingManager.UnregisterNamedMessageHandler(RoundIdChannel);
                }
            }
            catch (Exception)
            {
                // NetworkManager may already be tearing down on shutdown.
            }
        }
        registeredManager = null;
        hostSupported = false;
        SupportedClients.Clear();
        helloRetries = 0;
        nextHelloRetry = 0f;
        currentRoundId = 0;
        wasOnMoon = false;
        SpectatorSync.ResetAll();
    }

    private static void OnNetworkStopped(bool _)
    {
        Reset();
    }

    private static void OnClientDisconnected(ulong clientId)
    {
        SupportedClients.Remove(clientId);
    }

    private static void SendHello(NetworkManager nm, ulong targetClientId)
    {
        try
        {
            if (nm.CustomMessagingManager == null)
            {
                return;
            }
            using FastBufferWriter writer = new FastBufferWriter(1, Allocator.Temp);
            writer.WriteByteSafe(ProtocolVersion);
            nm.CustomMessagingManager.SendNamedMessage(HelloChannel, targetClientId, writer, NetworkDelivery.ReliableSequenced);
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void OnHello(ulong senderClientId, FastBufferReader reader)
    {
        try
        {
            NetworkManager? nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening)
            {
                return;
            }
            reader.ReadByteSafe(out byte version);
            if (version != ProtocolVersion)
            {
                DayStats.NoteNetMismatch(senderClientId == NetworkManager.ServerClientId);
                return;
            }

            if (nm.IsServer)
            {
                SupportedClients.Add(senderClientId);
                SendHello(nm, senderClientId);
                if (currentRoundId != 0)
                {
                    SendRoundId(nm, senderClientId, currentRoundId);
                }
            }
            else if (senderClientId == NetworkManager.ServerClientId)
            {
                hostSupported = true;
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void OnSpectate(ulong senderClientId, FastBufferReader reader)
    {
        try
        {
            NetworkManager? nm = NetworkManager.Singleton;
            GameNetworkManager? gnm = GameNetworkManager.Instance;
            if (nm == null || !nm.IsListening || gnm == null)
            {
                return;
            }

            if (nm.IsServer)
            {
                if (!SupportedClients.Contains(senderClientId))
                {
                    return;
                }
                if (!TryPlayerForClient(senderClientId, out PlayerControllerB? sender) || sender == null)
                {
                    return;
                }

                byte[]? body = ReadBody(reader);
                if (body == null)
                {
                    return;
                }

                if (sender.playerClientId > byte.MaxValue)
                {
                    return;
                }
                byte senderSlot = (byte)sender.playerClientId;
                PlayerControllerB? hostPlayer = gnm.localPlayerController;
                bool isCleanup = SpectatorSync.IsCleanupKind(body);
                if (hostPlayer != null && (hostPlayer.isPlayerDead || isCleanup))
                {
                    SpectatorSync.HandleMessage(senderSlot, body);
                }

                RelayFromHost(nm, senderClientId, senderSlot, body, isCleanup);
            }
            else
            {
                if (senderClientId != NetworkManager.ServerClientId)
                {
                    return;
                }
                reader.ReadByteSafe(out byte sourceSlot);
                byte[]? body = ReadBody(reader);
                if (body != null)
                {
                    SpectatorSync.HandleMessage(sourceSlot, body);
                }
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void RelayFromHost(NetworkManager nm, ulong originClientId, byte sourceSlot, byte[] body, bool sendToAllPeers)
    {
        if (nm.CustomMessagingManager == null || SupportedClients.Count == 0)
        {
            return;
        }

        using FastBufferWriter writer = new FastBufferWriter(3 + body.Length, Allocator.Temp);
        writer.WriteByteSafe(sourceSlot);
        writer.WriteValueSafe((ushort)body.Length, default(FastBufferWriter.ForPrimitives));
        writer.WriteBytesSafe(body, body.Length, 0);

        foreach (ulong cid in SupportedClients)
        {
            if (cid == originClientId || cid == NetworkManager.ServerClientId)
            {
                continue;
            }
            if (!sendToAllPeers && (!TryPlayerForClient(cid, out PlayerControllerB? peer) || peer == null || !peer.isPlayerDead))
            {
                continue;
            }
            nm.CustomMessagingManager.SendNamedMessage(SpectateChannel, cid, writer, NetworkDelivery.ReliableSequenced);
        }
    }

    private static byte[]? ReadBody(FastBufferReader reader)
    {
        reader.ReadValueSafe(out ushort length, default(FastBufferWriter.ForPrimitives));
        if (length == 0 || length > 512)
        {
            return null;
        }
        byte[] body = new byte[length];
        for (int i = 0; i < length; i++)
        {
            reader.ReadByteSafe(out byte value);
            body[i] = value;
        }
        return body;
    }

    private static bool TryPlayerForClient(ulong clientId, out PlayerControllerB? player)
    {
        player = null;
        StartOfRound? startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.ClientPlayerList == null || startOfRound.allPlayerScripts == null)
        {
            return false;
        }
        if (!startOfRound.ClientPlayerList.TryGetValue(clientId, out int slot))
        {
            return false;
        }
        if (slot < 0 || slot >= startOfRound.allPlayerScripts.Length)
        {
            return false;
        }
        player = startOfRound.allPlayerScripts[slot];
        return player != null;
    }

    private static void OnRoundId(ulong senderClientId, FastBufferReader reader)
    {
        try
        {
            NetworkManager? nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || nm.IsServer || senderClientId != NetworkManager.ServerClientId)
            {
                return;
            }
            reader.ReadValueSafe(out uint roundId, default(FastBufferWriter.ForPrimitives));
            if (roundId != 0)
            {
                currentRoundId = roundId;
                DayStats.NoteRoundId(roundId);
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static uint GenerateRoundId()
    {
        uint low = (uint)UnityEngine.Random.Range(0, 65536);
        uint high = (uint)UnityEngine.Random.Range(0, 65536);
        uint id = (high << 16) | low;
        return id == 0 ? 1u : id;
    }

    private static void BroadcastRoundId(NetworkManager nm, uint roundId)
    {
        if (nm.CustomMessagingManager == null || SupportedClients.Count == 0)
        {
            return;
        }
        using FastBufferWriter writer = new FastBufferWriter(4, Allocator.Temp);
        writer.WriteValueSafe(roundId, default(FastBufferWriter.ForPrimitives));
        foreach (ulong cid in SupportedClients)
        {
            if (cid == NetworkManager.ServerClientId)
            {
                continue;
            }
            nm.CustomMessagingManager.SendNamedMessage(RoundIdChannel, cid, writer, NetworkDelivery.ReliableSequenced);
        }
    }

    private static void SendRoundId(NetworkManager nm, ulong targetClientId, uint roundId)
    {
        try
        {
            if (nm.CustomMessagingManager == null || targetClientId == NetworkManager.ServerClientId)
            {
                return;
            }
            using FastBufferWriter writer = new FastBufferWriter(4, Allocator.Temp);
            writer.WriteValueSafe(roundId, default(FastBufferWriter.ForPrimitives));
            nm.CustomMessagingManager.SendNamedMessage(RoundIdChannel, targetClientId, writer, NetworkDelivery.ReliableSequenced);
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void WarnOnce(Exception e)
    {
        if (!warned)
        {
            warned = true;
            Plugin.Log.LogWarning($"Networking: disabled spectator sync step due to an error ({e.GetType().Name}: {e.Message}).");
        }
    }
}
