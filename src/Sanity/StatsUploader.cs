using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Sanity;

// Sends the anonymous stats (DayStats): on by default (config Stats/ShareAnonymousStats), but only once the player has
// been shown the notice on the main menu (StatsPanel), which offers to turn it off. Until then nothing is sent. Each
// day's packet is saved to a small queue in the mod's own folder ("stats/queue/"), then sent in the background, one at
// a time, to Endpoint: a Google Apps Script that appends it as one row of a spreadsheet. A packet that can't be sent
// (offline, game closing) waits in the queue and goes on the next launch or after the next day; turning sharing off
// deletes what's waiting. Each packet that was sent is moved to "stats/sent/" (the newest 10 are kept), so anyone can
// read exactly what left their computer. Never blocks the game; fails silently.
internal sealed class StatsUploader : MonoBehaviour
{
    // The web address of the spreadsheet's script. Empty: nothing is sent or queued.
    private const string Endpoint = "https://script.google.com/macros/s/AKfycbwQDVFC-WLSu4X3dYIfbt7ZFUOAGuHpVeLs-ZpYdUkR0MnenP5qQSXYGQ_qUw3WhGDO/exec";
    private const int MaxQueued = 40;                  // oldest packets are dropped beyond this
    private const int MaxKeptSent = 10;                // copies of sent packets kept for the player to read
    private const int MaxPacketBytes = 32 * 1024;      // a packet is 2-4 KB; anything bigger is a bug, not sent
    private const int MaxBatchBytes = 60 * 1024;       // combined JSON array batch limit
    private const int MaxPerRun = 10;
    private const int TimeoutSeconds = 20;
    private const int MaxRetriesPerLaunch = 3;
    private const float BaseRetrySeconds = 30f;

    // Raise this when what's collected changes in a way players should hear about: the notice is shown again.
    private const int NoticeVersion = 1;
    private const string NoticeKey = "Lowlight.Sanity.StatsNoticeVersion";   // in the game's own saved preferences

    private static readonly Encoding PlainUtf8 = new UTF8Encoding(false);   // no byte-order mark: plain JSON files

    private static StatsUploader? instance;
    private static bool? noticeSeen;
    private static bool sending;
    private static bool waitingDelayed;
    private static int retriesThisLaunch;
    private static bool warned;
    private static bool loggedUnseen;
    private static bool loggedNetworkError;

    internal static bool Sharing => Plugin.ShareStats != null && Plugin.ShareStats.Value && Endpoint.Length > 0 && NoticeSeen;

    // Whether this player has been shown the current notice. Kept in the game's own saved preferences, not the config,
    // so a modpack's shared config can't skip it and mod updates don't reset it.
    internal static bool NoticeSeen
    {
        get
        {
            if (noticeSeen == null)
            {
                try
                {
                    noticeSeen = PlayerPrefs.GetInt(NoticeKey, 0) >= NoticeVersion;
                }
                catch (Exception)
                {
                    noticeSeen = false;
                }
            }
            return noticeSeen.Value;
        }
    }

    internal static void MarkNoticeSeen()
    {
        noticeSeen = true;
        try
        {
            PlayerPrefs.SetInt(NoticeKey, NoticeVersion);
            PlayerPrefs.Save();
        }
        catch (Exception e)
        {
            Warn(e);
        }
    }

    // Whether this build can send at all (for the panel and the debug menu).
    internal static bool Available => Endpoint.Length > 0;

    private static string Folder => Path.Combine(Telemetry.ModFolder, "stats");

    private static string QueueFolder => Path.Combine(Folder, "queue");

    private static string SentFolder => Path.Combine(Folder, "sent");

    internal static void Create()
    {
        GameObject host = new GameObject("Sanity.StatsUploader");
        host.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(host);
        instance = host.AddComponent<StatsUploader>();
        Plugin.ShareStats.SettingChanged += (_, _) =>
        {
            if (!Plugin.ShareStats.Value)
            {
                ClearQueue();
            }
        };
    }

    // Turned off: packets still waiting are deleted, so nothing more leaves the computer.
    private static void ClearQueue()
    {
        try
        {
            foreach (string path in ReadQueue())
            {
                File.Delete(path);
            }
        }
        catch (Exception e)
        {
            Warn(e);
        }
    }

    // A finished day's packet: queue it, then try to send what's waiting.
    internal static void Submit(string packet)
    {
        if (!Sharing)
        {
            if (Plugin.ShareStats != null && Plugin.ShareStats.Value && Endpoint.Length > 0 && !NoticeSeen && !loggedUnseen)
            {
                loggedUnseen = true;
                Plugin.Log.LogInfo("Stats: waiting for the main-menu notice to appear once before sending anonymous stats.");
            }
            return;
        }
        if (packet.Length > MaxPacketBytes)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(QueueFolder);
            string name = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{DayStats.SessionId}.json";
            File.WriteAllText(Path.Combine(QueueFolder, name), packet, PlainUtf8);
            string[] queued = Directory.GetFiles(QueueFolder, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < queued.Length - MaxQueued; i++)
            {
                File.Delete(queued[i]);
            }
        }
        catch (Exception e)
        {
            Warn(e);
            return;
        }
        SendWaitingDelayed(UnityEngine.Random.Range(2f, 25f));
    }

    // Sends whatever is waiting, in the background (does nothing if sending is off or already running).
    internal static void SendWaiting()
    {
        if (!Sharing || sending || instance == null)
        {
            return;
        }
        instance.StartCoroutine(SendAll());
    }

    private static void SendWaitingDelayed(float delaySeconds)
    {
        if (!Sharing || sending || waitingDelayed || instance == null)
        {
            return;
        }
        instance.StartCoroutine(SendAfterDelay(delaySeconds));
    }

    private void Start()
    {
        StartCoroutine(SendOnLaunch());
    }

    private static IEnumerator SendOnLaunch()
    {
        yield return new WaitForSeconds(UnityEngine.Random.Range(5f, 20f));
        SendWaiting();
    }

    private static IEnumerator SendAfterDelay(float delaySeconds)
    {
        waitingDelayed = true;
        try
        {
            yield return new WaitForSeconds(delaySeconds);
        }
        finally
        {
            waitingDelayed = false;
        }
        SendWaiting();
    }

    private static IEnumerator SendAll()
    {
        sending = true;
        bool scheduleRetry = false;
        try
        {
            string[] queued = ReadQueue();
            List<(string Path, string Json)> items = new List<(string, string)>();
            for (int i = 0; i < queued.Length && items.Count < MaxPerRun; i++)
            {
                string? packet = ReadPacket(queued[i]);
                if (packet != null)
                {
                    items.Add((queued[i], packet));
                }
            }

            int idx = 0;
            List<string> batchPaths = new List<string>();
            StringBuilder batchBody = new StringBuilder();
            while (idx < items.Count)
            {
                if (!Sharing)
                {
                    yield break;
                }

                batchPaths.Clear();
                string payload;
                if (items.Count - idx == 1)
                {
                    batchPaths.Add(items[idx].Path);
                    payload = items[idx].Json;
                    idx++;
                }
                else
                {
                    batchBody.Clear();
                    batchBody.Append('[');
                    while (idx < items.Count)
                    {
                        string nextJson = items[idx].Json;
                        int addedBytes = (batchPaths.Count > 0 ? 1 : 0) + nextJson.Length;
                        if (batchPaths.Count > 0 && batchBody.Length + addedBytes + 1 > MaxBatchBytes)
                        {
                            break;
                        }
                        if (batchPaths.Count > 0)
                        {
                            batchBody.Append(',');
                        }
                        batchBody.Append(nextJson);
                        batchPaths.Add(items[idx].Path);
                        idx++;
                    }
                    batchBody.Append(']');
                    payload = batchPaths.Count == 1 ? items[idx - 1].Json : batchBody.ToString();
                }

                using UnityWebRequest request = new UnityWebRequest(Endpoint, UnityWebRequest.kHttpVerbPOST);
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(payload));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "text/plain");
                request.timeout = TimeoutSeconds;
                request.redirectLimit = 0;
                yield return request.SendWebRequest();

                string status = "";
                long code = request.responseCode;
                if (code == 302 || code == 303)
                {
                    string location = request.GetResponseHeader("Location");
                    if (!string.IsNullOrEmpty(location))
                    {
                        using UnityWebRequest follow = UnityWebRequest.Get(location);
                        follow.timeout = TimeoutSeconds;
                        yield return follow.SendWebRequest();
                        if (follow.result == UnityWebRequest.Result.Success && follow.downloadHandler != null)
                        {
                            status = (follow.downloadHandler.text ?? "").Trim();
                        }
                    }
                }
                else if (request.result == UnityWebRequest.Result.Success && request.downloadHandler != null)
                {
                    status = (request.downloadHandler.text ?? "").Trim();
                }

                if (string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < batchPaths.Count; i++)
                    {
                        Done(batchPaths[i]);
                    }
                }
                else if (string.Equals(status, "rejected", StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < batchPaths.Count; i++)
                    {
                        DeleteQueued(batchPaths[i]);
                    }
                }
                else
                {
                    if (!loggedNetworkError)
                    {
                        loggedNetworkError = true;
                        Plugin.Log.LogWarning($"Stats: upload deferred ({request.result}, HTTP {code}); packet kept in stats/queue/.");
                    }
                    scheduleRetry = true;
                    break;
                }
            }
        }
        finally
        {
            sending = false;
        }

        if (scheduleRetry && retriesThisLaunch < MaxRetriesPerLaunch && Sharing)
        {
            float delay = BaseRetrySeconds * (1 << retriesThisLaunch);
            retriesThisLaunch++;
            SendWaitingDelayed(delay);
        }
    }

    private static void DeleteQueued(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception e)
        {
            Warn(e);
        }
    }

    private static string[] ReadQueue()
    {
        try
        {
            return Directory.Exists(QueueFolder)
                ? Directory.GetFiles(QueueFolder, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
        }
        catch (Exception e)
        {
            Warn(e);
            return Array.Empty<string>();
        }
    }

    private static string? ReadPacket(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            string packet = File.ReadAllText(path, Encoding.UTF8);
            if (packet.Length == 0 || packet.Length > MaxPacketBytes)
            {
                File.Delete(path);
                return null;
            }
            return packet;
        }
        catch (Exception e)
        {
            Warn(e);
            return null;
        }
    }

    // Sent: move it from the queue to the "sent" folder (same name, which starts with when it was made), and keep only
    // the newest few there.
    private static void Done(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(SentFolder);
            string target = Path.Combine(SentFolder, Path.GetFileName(path));
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Move(path, target);
            string[] sent = Directory.GetFiles(SentFolder, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < sent.Length - MaxKeptSent; i++)
            {
                File.Delete(sent[i]);
            }
        }
        catch (Exception e)
        {
            Warn(e);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);   // never leave an already-delivered packet in queue/ to loop again
                }
            }
            catch (Exception)
            {
            }
        }
    }

    private static void Warn(Exception e)
    {
        if (!warned)
        {
            warned = true;
            Plugin.Log.LogWarning($"Stats: couldn't save or send ({e.GetType().Name}: {e.Message}). Nothing else is affected.");
        }
    }
}
