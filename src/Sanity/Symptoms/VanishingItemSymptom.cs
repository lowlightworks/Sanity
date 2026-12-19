using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using static System.FormattableString;

namespace Sanity.Symptoms;

// An item that isn't there when you reach it. Opportunity symptom: triggers the instant a standalone piece of scrap
// comes both within 1 m of your reach (the game's grab distance, so a longer reach from upgrades counts; the extra
// metre so it's gone before you could grab it) and right under your aim (the game's grab ray, or a tight 6-degree cone
// around the centre of your view), and wasn't a moment before: you walked up to it while looking at it, or turned
// onto it. Inside or outside, never in the ship. Scrap only, must have a visible mesh right now, and must be obviously
// standalone (no other visible ground item within 3 m or inside a 20-degree view cone) so clusters never flicker or
// misfire. At that moment it's gone. Gone means gone, on your screen: not drawn, its lights off, its sounds muted,
// nothing to grab (its colliders are off) and nothing to scan (its scan node is off). It comes back when:
//   - you step back out of reach (1 m past it, so the edge doesn't flicker), or
//   - you look away (it's fully off screen for 0.3 s): it's back when you look again, wherever you are, or
//   - anyone picks it up or it moves (a teammate, a monster): it shows wherever it really is, or
//   - you die, leave, or go into the ship, or after 3 minutes whatever happens.
// Mirrored visually/audibly for dead spectators without touching colliders.
// Never: tools, non-scrap, docked apparatus, bee hives, bodies, anything held, falling, phased/invisible, or in a pile.
internal sealed class VanishingItemSymptom : OpportunitySymptom
{
    private const float LookCone = 6f;             // tight degrees around crosshair if grab ray misses small props
    private const float LookAhead = 6f;            // items this far beyond your reach are watched for the approach
    internal const float Lead = 1f;                 // it goes this far before your reach, so you can't grab it first
    private const float StandaloneRadius = 3f;     // reject if any other visible ground item is within 3 m
    private const float ClearViewCone = 20f;       // reject if another visible ground item overlaps your view cone
    private const float ClearViewExtraRange = 4f;  // extra depth beyond reach for clear-view clutter check
    private const float ComeBackSlack = 1f;        // back once you're this far past where it went
    private const float OffScreenSeconds = 0.3f;
    private const float ScreenMargin = 0.1f;       // "fully off screen" allows for the item's size
    private const float MovedDistance = 0.3f;
    private const float MaxSeconds = 180f;
    private const float ScanSeconds = 0.1f;
    private const float RecheckSeconds = 0.5f;     // re-hide parts the item's own code switched back on
    private const float RecheckItemSeconds = 45f;  // don't re-roll the exact same item over and over while looting
    private const int ItemLayers = 64 | 512;       // the game's prop and interactable layers (items live there)

    private static readonly Collider[] Nearby = new Collider[48];

    // Watching for the moment: what you looked at on the last scan, and whether it was in reach then. The first scan
    // after a pause (or start) only sets this, so an item you were already looking at doesn't count.
    private GrabbableObject? lastLooked;
    private bool lastInReach;
    private float lastScanAt = -9999f;
    private float nextScan;
    private readonly Dictionary<GrabbableObject, float> checkedAt = new Dictionary<GrabbableObject, float>();

    // Telemetry while it's gone: did you try to grab or scan where it was.
    private int grabTries;
    private int scans;
    private string how = "";

    // The hidden item, and everything switched off (to switch exactly those back on).
    private bool hiding;
    private GrabbableObject? hidden;
    private Vector3 hiddenAt;
    private Bounds hiddenBounds;
    private float hiddenSince;
    private float offScreenFor;
    private static readonly List<Renderer> ScratchRenderers = new List<Renderer>();
    private static readonly List<Light> ScratchLights = new List<Light>();
    private static readonly List<Collider> ScratchColliders = new List<Collider>();
    private static readonly List<AudioSource> ScratchSources = new List<AudioSource>();

    private float nextRecheck;
    private readonly List<Renderer> renderers = new List<Renderer>();
    private readonly List<Light> lights = new List<Light>();
    private readonly List<Collider> colliders = new List<Collider>();
    private readonly List<AudioSource> muted = new List<AudioSource>();
    private GameObject? scanNode;
    private int reshown;           // times the item's own code (or a mod) switched a hidden part back on

    private static VanishingItemSymptom? instance;

    internal VanishingItemSymptom()
    {
        instance = this;
    }

    internal static bool IsShowingAny => instance != null && instance.hiding;

    internal override string Name => "Vanishing item";

    internal override string ConfigKey => "VanishingItem";

    internal override string Family => "sight";

    internal override SanityTier MinTier => SanityTier.Uneasy;

    internal override float OpportunityChance => 0.055f;

    internal override float RecoverySeconds => 420f;

    internal override float MaxActiveSeconds => 200f;

    internal override string Waits => "an item in reach you look at";

    protected override bool Showing => hiding;

    protected override string CantTriggerReason(PlayerControllerB player)
    {
        if (StartOfRound.Instance == null)
        {
            return "no round";
        }
        if (player.isInHangarShipRoom)
        {
            return "in ship";
        }
        return "";
    }

    protected override void OnDebugArmed()
    {
        lastLooked = null;
        lastInReach = false;
        lastScanAt = -9999f;
        checkedAt.Clear();
    }

    internal override string MomentStatus(PlayerControllerB player)
    {
        if (hiding)
        {
            return "an item is gone right now";
        }
        GrabbableObject? looked = LookedAtItem(player, out float reach, out Bounds bounds);
        if (looked == null)
        {
            return "no item on the ground where you look";
        }
        string name = looked.itemProperties != null ? looked.itemProperties.itemName : looked.name;
        string solo = IsStandalone(player, looked, bounds.center) ? "" : " (not standalone)";
        return Invariant($"looking at {name} {reach:F1} m{solo} (triggers at {player.grabDistance + Lead:F1} m, standalone scrap only)");
    }

    protected override void WatchMoment(PlayerControllerB player)
    {
        if (!CanAttempt(player) || player.isInHangarShipRoom)
        {
            lastLooked = null;
            lastInReach = false;
            return;
        }
        if (Time.time < nextScan)
        {
            return;
        }
        bool baseline = Time.time - lastScanAt > 0.5f;
        lastScanAt = Time.time;
        nextScan = Time.time + ScanSeconds;

        float reach = player.grabDistance + Lead;
        GrabbableObject? looked = LookedAtItem(player, out float reachDistance, out Bounds bounds);
        bool inReach = looked != null && reachDistance <= reach;
        bool walkedUp = looked != null && looked == lastLooked && !lastInReach;
        bool already = looked != null && looked == lastLooked && lastInReach;
        lastLooked = looked;
        lastInReach = inReach;

        // Triggers the moment a standalone piece of scrap is both in reach and aimed at, and wasn't on the last scan.
        if (baseline || looked == null || !inReach || already || !IsStandalone(player, looked, bounds.center))
        {
            return;
        }
        if (!DebugPending && checkedAt.TryGetValue(looked, out float at) && Time.time - at < RecheckItemSeconds)
        {
            return;
        }
        checkedAt[looked] = Time.time;
        if (!RollMoment())
        {
            return;
        }

        how = walkedUp ? "walked up to it" : "looked at it in reach";
        Hide(looked, bounds);
        lastLooked = null;
        string what = looked.itemProperties != null ? looked.itemProperties.itemName : looked.gameObject.name;
        LastSubtype = "scrap";
        LastDistance = reachDistance;
        Telemetry.Event("VANISH", looked.scrapValue, Invariant(
            $"{what} value {looked.scrapValue} at {reachDistance:F1}m (reach {player.grabDistance:F1}m + {Lead:F0}m) {how} {(player.isInsideFactory ? "inside" : "outside")} (standalone)"));
        CommitMoment(player);
    }

    protected override void WatchAlways(PlayerControllerB player)
    {
        if (!Showing)
        {
            return;
        }

        GrabbableObject? item = hidden;
        string ended = "";
        if (item == null)
        {
            ended = "item gone";
        }
        else if (player.isPlayerDead)
        {
            ended = "died";
        }
        else if (!SanityMeter.OnMoon)
        {
            ended = "left the moon";
        }
        else if (player.isInHangarShipRoom)
        {
            ended = "entered the ship";
        }
        else if (item.isHeld || item.isPocketed || item.playerHeldBy != null || item.isHeldByEnemy)
        {
            ended = "picked up by someone";
        }
        else if ((item.transform.position - hiddenAt).sqrMagnitude > MovedDistance * MovedDistance)
        {
            ended = "moved";
        }
        else if (Time.time - hiddenSince > MaxSeconds)
        {
            ended = "timed out";
        }
        else if (player.gameplayCamera == null)
        {
            ended = "no camera";
        }
        else
        {
            Transform eye = player.gameplayCamera.transform;
            float distance = Vector3.Distance(eye.position, hiddenBounds.ClosestPoint(eye.position));
            if (distance > player.grabDistance + Lead + ComeBackSlack)
            {
                ended = Invariant($"walked away ({distance:F1}m)");
            }
            else
            {
                bool onScreen = OnScreen(player, hiddenBounds.center);
                offScreenFor = onScreen ? 0f : offScreenFor + Time.deltaTime;
                if (offScreenFor >= OffScreenSeconds)
                {
                    ended = "looked away";
                }
                else if (onScreen && distance <= player.grabDistance + Lead)
                {
                    // Telemetry: reaching for it, or scanning for it, while it's gone.
                    if (InputWatch.Pressed("Interact"))
                    {
                        grabTries++;
                    }
                    if (InputWatch.Pressed("PingScan"))
                    {
                        scans++;
                    }
                }
            }
        }

        if (ended.Length > 0)
        {
            Restore(ended);
            return;
        }

        // Some items switch their own parts back on (a light, a screen): keep them off, and catch new ones now and
        // then.
        foreach (Renderer renderer in renderers)
        {
            if (renderer != null && renderer.enabled)
            {
                renderer.enabled = false;
                reshown++;
            }
        }
        foreach (Light light in lights)
        {
            if (light != null && light.enabled)
            {
                light.enabled = false;
                reshown++;
            }
        }
        if (item != null && Time.time >= nextRecheck)
        {
            nextRecheck = Time.time + RecheckSeconds;
            HideParts(item);
        }
    }

    protected override void StopShowing(string why)
    {
        if (Showing)
        {
            Restore(why);
        }
    }

    protected override void ResetDayState()
    {
        lastLooked = null;
        lastInReach = false;
        lastScanAt = -9999f;
        checkedAt.Clear();
    }

    // ---- Which item ----

    // The scrap item on the ground you're aiming right at (grab ray first, then a tight 6-degree cone fallback),
    // with its distance from your eyes to its nearest point and its bounds.
    internal static GrabbableObject? LookedAtItem(PlayerControllerB player, out float reachDistance, out Bounds bounds)
    {
        reachDistance = 0f;
        bounds = default;
        StartOfRound startOfRound = StartOfRound.Instance;
        if (player.gameplayCamera == null)
        {
            return null;
        }
        Transform eye = player.gameplayCamera.transform;
        int walls = startOfRound != null ? startOfRound.collidersAndRoomMask : 0;

        if (Physics.Raycast(new Ray(eye.position, eye.forward), out RaycastHit rayHit,
                            player.grabDistance + LookAhead, player.interactableObjectsMask, QueryTriggerInteraction.Collide)
            && rayHit.collider != null && rayHit.collider.CompareTag("PhysicsProp"))
        {
            GrabbableObject rayItem = PropFromCollider(rayHit.collider);
            if (rayItem != null && Eligible(rayItem, player))
            {
                Bounds rayBounds = rayHit.collider.bounds;
                if (walls == 0 || !Physics.Linecast(eye.position, rayBounds.center, walls, QueryTriggerInteraction.Ignore))
                {
                    reachDistance = Vector3.Distance(eye.position, rayHit.collider.ClosestPoint(eye.position));
                    bounds = rayBounds;
                    return rayItem;
                }
            }
        }

        int count = Physics.OverlapSphereNonAlloc(eye.position, player.grabDistance + LookAhead, Nearby, ItemLayers,
                                                  QueryTriggerInteraction.Collide);
        GrabbableObject? best = null;
        float bestAngle = LookCone;
        for (int i = 0; i < count; i++)
        {
            Collider collider = Nearby[i];
            if (collider == null || !collider.CompareTag("PhysicsProp"))
            {
                continue;
            }
            GrabbableObject item = PropFromCollider(collider);
            if (item == null || item == best || !Eligible(item, player))
            {
                continue;
            }

            Bounds itemBounds = collider.bounds;
            float angle = Vector3.Angle(eye.forward, itemBounds.center - eye.position);
            if (angle > bestAngle)
            {
                continue;
            }
            if (walls != 0 && Physics.Linecast(eye.position, itemBounds.center, walls, QueryTriggerInteraction.Ignore))
            {
                continue;   // behind a wall
            }

            best = item;
            bestAngle = angle;
            reachDistance = Vector3.Distance(eye.position, collider.ClosestPoint(eye.position));
            bounds = itemBounds;
        }
        return best;
    }

    private static GrabbableObject PropFromCollider(Collider collider)
    {
        GrabbableObject item = collider.GetComponent<GrabbableObject>();
        return item != null ? item : collider.GetComponentInParent<GrabbableObject>();
    }

    // Reused collider buffer for checking whether a piece of scrap is sitting completely alone.
    private static readonly Collider[] Around = new Collider[48];

    // True when no other visible ground item (scrap, tool, body, hive) sits within 3 m or inside your view cone.
    private static bool IsStandalone(PlayerControllerB player, GrabbableObject item, Vector3 at)
    {
        if (player.gameplayCamera == null)
        {
            return false;
        }
        Transform eye = player.gameplayCamera.transform;

        int nearCount = Physics.OverlapSphereNonAlloc(at, StandaloneRadius, Around, ItemLayers, QueryTriggerInteraction.Collide);
        for (int i = 0; i < nearCount; i++)
        {
            Collider collider = Around[i];
            if (collider == null || !collider.CompareTag("PhysicsProp"))
            {
                continue;
            }
            GrabbableObject other = PropFromCollider(collider);
            if (other != null && other != item && IsVisibleGroundItem(other))
            {
                return false;
            }
        }

        StartOfRound startOfRound = StartOfRound.Instance;
        int walls = startOfRound != null ? startOfRound.collidersAndRoomMask : 0;
        int viewCount = Physics.OverlapSphereNonAlloc(eye.position, player.grabDistance + ClearViewExtraRange, Around, ItemLayers,
                                                      QueryTriggerInteraction.Collide);
        for (int i = 0; i < viewCount; i++)
        {
            Collider collider = Around[i];
            if (collider == null || !collider.CompareTag("PhysicsProp"))
            {
                continue;
            }
            GrabbableObject other = PropFromCollider(collider);
            if (other == null || other == item || !IsVisibleGroundItem(other))
            {
                continue;
            }
            Vector3 center = collider.bounds.center;
            if (Vector3.Angle(eye.forward, center - eye.position) <= ClearViewCone
                && (walls == 0 || !Physics.Linecast(eye.position, center, walls, QueryTriggerInteraction.Ignore)))
            {
                return false;
            }
        }
        return true;
    }

    // Any physical item actually visible on the ground counts as clutter so piles/bodies/tools block triggering.
    private static bool IsVisibleGroundItem(GrabbableObject other)
    {
        return other.gameObject.activeInHierarchy && !other.isHeld && !other.isPocketed
            && other.playerHeldBy == null && !other.isHeldByEnemy && HasVisibleRenderer(other);
    }

    private static bool HasVisibleRenderer(GrabbableObject item)
    {
        ScratchRenderers.Clear();
        item.GetComponentsInChildren(ScratchRenderers);
        bool visible = false;
        for (int i = 0; i < ScratchRenderers.Count; i++)
        {
            Renderer renderer = ScratchRenderers[i];
            if (renderer != null && renderer.enabled && !renderer.forceRenderingOff && renderer.gameObject.activeInHierarchy)
            {
                visible = true;
                break;
            }
        }
        ScratchRenderers.Clear();
        return visible;
    }

    // A visible piece of scrap lying on the ground in the same area that can vanish believably.
    private static bool Eligible(GrabbableObject item, PlayerControllerB player)
    {
        if (!item.gameObject.activeInHierarchy || !item.grabbable || item.deactivated || item.isHeld || item.isPocketed
            || item.playerHeldBy != null || item.isHeldByEnemy || item.isInShipRoom || item.isInElevator
            || item.isInFactory != player.isInsideFactory || item.fallTime < 1f || item is RagdollGrabbableObject)
        {
            return false;
        }
        if (item.itemProperties == null || !item.itemProperties.isScrap || !HasVisibleRenderer(item))
        {
            return false;
        }
        if (item is LungProp apparatus && apparatus.isLungDocked)
        {
            return false;
        }
        return !IsBeeHive(item);
    }

    private static bool IsBeeHive(GrabbableObject item)
    {
        RoundManager roundManager = RoundManager.Instance;
        if (roundManager == null || roundManager.SpawnedEnemies == null)
        {
            return false;
        }
        foreach (EnemyAI enemy in roundManager.SpawnedEnemies)
        {
            if (enemy is RedLocustBees bees && bees.hive == item)
            {
                return true;
            }
        }
        return false;
    }

    private static bool OnScreen(PlayerControllerB player, Vector3 point)
    {
        if (player.gameplayCamera == null)
        {
            return false;
        }
        Vector3 view = player.gameplayCamera.WorldToViewportPoint(point);
        return view.z > 0f && view.x > -ScreenMargin && view.x < 1f + ScreenMargin
               && view.y > -ScreenMargin && view.y < 1f + ScreenMargin;
    }

    // ---- Hiding and restoring ----

    private void Hide(GrabbableObject item, Bounds bounds)
    {
        hiding = true;
        hidden = item;
        SymptomTracker.NoteOutput(SymptomTracker.OutputFlag.Visual);
        grabTries = 0;
        scans = 0;
        hiddenAt = item.transform.position;
        hiddenBounds = bounds;
        hiddenSince = Time.time;
        offScreenFor = 0f;
        nextRecheck = Time.time + RecheckSeconds;
        reshown = 0;
        HideParts(item);

        // The scan node: its object off (the game's scan and scan mods only see active nodes). If it sits on the item
        // itself, only its collider goes (switching off the item's own object would stop the item's code).
        ScanNodeProperties node = item.GetComponentInChildren<ScanNodeProperties>();
        if (node != null && node.gameObject != item.gameObject && node.gameObject.activeSelf)
        {
            scanNode = node.gameObject;
            scanNode.SetActive(false);
        }
        if (item.NetworkObject != null)
        {
            SpectatorSync.SendVanishItem(item.NetworkObjectId, hidden: true);
        }
    }

    // Switch off every part of the item that shows, sounds or can be touched (and remember which).
    private void HideParts(GrabbableObject item)
    {
        ScratchRenderers.Clear();
        item.GetComponentsInChildren(ScratchRenderers);
        for (int i = 0; i < ScratchRenderers.Count; i++)
        {
            Renderer renderer = ScratchRenderers[i];
            if (renderer.enabled && !renderers.Contains(renderer))
            {
                renderer.enabled = false;
                renderers.Add(renderer);
            }
        }
        ScratchRenderers.Clear();

        ScratchLights.Clear();
        item.GetComponentsInChildren(ScratchLights);
        for (int i = 0; i < ScratchLights.Count; i++)
        {
            Light light = ScratchLights[i];
            if (light.enabled && !lights.Contains(light))
            {
                light.enabled = false;
                lights.Add(light);
            }
        }
        ScratchLights.Clear();

        ScratchColliders.Clear();
        item.GetComponentsInChildren(ScratchColliders);
        for (int i = 0; i < ScratchColliders.Count; i++)
        {
            Collider collider = ScratchColliders[i];
            if (collider.enabled && !colliders.Contains(collider))
            {
                collider.enabled = false;
                colliders.Add(collider);
            }
        }
        ScratchColliders.Clear();

        ScratchSources.Clear();
        item.GetComponentsInChildren(ScratchSources);
        for (int i = 0; i < ScratchSources.Count; i++)
        {
            AudioSource source = ScratchSources[i];
            if (!source.mute && !muted.Contains(source))
            {
                source.mute = true;
                muted.Add(source);
            }
        }
        ScratchSources.Clear();
    }

    private void Restore(string ended)
    {
        foreach (Renderer renderer in renderers)
        {
            if (renderer != null)
            {
                renderer.enabled = true;
            }
        }
        foreach (Light light in lights)
        {
            if (light != null)
            {
                light.enabled = true;
            }
        }
        foreach (Collider collider in colliders)
        {
            if (collider != null)
            {
                collider.enabled = true;
            }
        }
        foreach (AudioSource source in muted)
        {
            if (source != null)
            {
                source.mute = false;
            }
        }
        if (scanNode != null)
        {
            scanNode.SetActive(true);
        }

        GrabbableObject? restored = hidden;
        if (restored != null && restored.NetworkObject != null)
        {
            SpectatorSync.SendVanishItem(restored.NetworkObjectId, hidden: false);
        }

        string partsHidden = Invariant($"{renderers.Count} renderers {lights.Count} lights {colliders.Count} colliders {muted.Count} sounds{(scanNode != null ? " + scan node" : "")}");
        renderers.Clear();
        lights.Clear();
        colliders.Clear();
        muted.Clear();
        scanNode = null;
        hidden = null;
        hiding = false;
        SymptomTracker.EndReason endReason = ended == "died" ? SymptomTracker.EndReason.InterruptedDeath
            : ended == "left the moon" ? SymptomTracker.EndReason.Teardown
            : ended == "entered the ship" ? SymptomTracker.EndReason.InterruptedShip
            : ended == "timed out" ? SymptomTracker.EndReason.Timeout
            : ended == "looked away" ? SymptomTracker.EndReason.PlayerLooked
            : ended == "picked up by someone" || ended == "moved" || ended == "item gone" ? SymptomTracker.EndReason.InterruptedRealEvent
            : SymptomTracker.EndReason.Completed;
        SymptomTracker.End(this, endReason);
        float lasted = Time.time - hiddenSince;
        string shortOut = ended.Contains("looked") ? "looked_away"
            : ended.Contains("stepped") || ended.Contains("back") || ended.Contains("far") ? "stepped_back"
            : "ended";
        DayStats.NoteEventOutcome("VanishingItem", shortOut);
        Telemetry.Event("VANISH_END", lasted, Invariant($"{ended} after {lasted:F1}s, grab pressed {grabTries}x, scanned {scans}x, hid {partsHidden}, parts switched back on by the item {reshown}x"));
    }
}
