using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using static System.FormattableString;

namespace Sanity.Symptoms;

// Phantom hits. Something hits you, never out of silence: an attack sound behind you (no sound, no hit; a monster that
// attacks without killing outright, MonsterSoundCatalog.Attackers), then that monster's own hit, once: the damage it
// really does in the game (Hits). When triggered by the Presence, it lands as a person's hit (a shovel's 20) at the
// end of its closing sprint. A monster that only kills, or hits for more than can be shown,
// doesn't fake a hit. The hit is the game's own hit package: the HUD hit animation and red tint, the damage sound,
// visor cracks, a camera shake (big for hits of 20 or more), the body flinch, and a fear spike sized to the hit (0.75
// from 30 damage, 0.6 around 20, 0.5 for 10 or less). The health it takes is shown as gone (the HUD, and HUD mods that
// draw health: LethalHUD, GeneralImprovements, show your real health minus this lost amount), held for 10 s after the
// hit, then it creeps back at ~40 HP a second (fast enough to clear cleanly after the hold, without snapping all at
// once). Real damage stacks on top (real 100, 25 lost: shows 75; a real 20 hit: real 80, shows 55) and restarts
// the 10 s hold; real healing raises the shown value by the same amount. It never shows below 26 (the game's critical-
// injury effects start under 20, and we don't fake those): if real damage would take it there, the lie shrinks instead,
// and at real health under 26 the truth shows. Cleared when you die, leave the moon or are revived.
// Real health is never touched; living teammates see nothing, while dead spectators hear the hit and see the 3rd-person flinch via SpectatorSync.
internal sealed class PhantomHitSymptom : Symptom
{
    private const int LowestShownHealth = 26;
    private const int SmallestHit = 7;                  // the smallest hit in Hits (a puma's scratch)
    private const int BigShakeFrom = 20;                // hits this big shake the camera hard
    private const float RealDamageQuietSeconds = 30f;   // no real damage for this long
    private const float HighFear = 0.4f;                // the game's own "high fear" line
    // The fear spike when the hit lands, by how hard it hit: even a light hit crosses the game's 0.40 high-fear cue
    // (0.5 matches close mob jumps; 0.6 crosses the 0.50 heartbeat line; 0.75 crosses 0.70 high-action like a Thumper
    // charge, staying below 0.90 dread).
    private const int HardHit = 30;                     // thumper, hoarding bug
    private const float HardHitFear = 0.75f;            // Thumper charge level (above 0.70 high-action, below 0.90 dread)
    private const float HitFear = 0.6f;                 // around 20 (baboon hawk, a person): crosses 0.50 heartbeat
    private const int LightHit = 10;                    // snare flea, sapsucker, puma
    private const float LightHitFear = 0.5f;            // crosses 0.40 high-fear cue (matches close mob jumps)
    private const float CauseLead = 0.15f;              // delay between the attack/trigger sound and the hit landing
    private const float CauseMinDistance = 1.5f;
    private const float CauseMaxDistance = 2.5f;
    private const float FlinchSyncHold = 1.2f;          // your animation updates to others wait this long after it
    private const float HoldSeconds = 10f;              // shown as lost this long after a phantom hit or real damage
    private const float CreepSeconds = 0.025f;          // then 1 HP back every 0.025 s (~40 HP/s, frame-rate independent)

    // What a phantom hit can imitate when there's no attack sound to name it: a person (the shovel's hit).
    internal const string Person = "a person";

    // Each one's real hit in the game (its damage). Monsters not listed only kill, or hit for more than can be shown
    // (bunker spider and coilhead, 90): they don't fake hits.
    private static readonly Dictionary<string, int> Hits = new Dictionary<string, int>
    {
        ["Hoarding bug"] = 30,
        ["Thumper"] = 40,
        ["Baboon hawk"] = 20,
        ["Snare flea"] = 10,
        ["Giant sapsucker"] = 10,
        ["Puma"] = 7,
        [Person] = 20,
    };

    private static bool playing;

    // The health taken on screen right now (shown = real - lost), when the last fake hit landed, and the creep accumulator.
    private static int lost;
    private static float lastHitAt = -9999f;
    private static float creepBank;
    private static int lostAtPeak;

    // How much is shown for the local player right now: real health minus the lost amount (never below 26 unless the
    // real health is lower, never above the real health). Used by the HUD hook and the HUD mods' swap.
    internal static int Shown(int real)
    {
        if (lost <= 0)
        {
            return real;
        }
        if (real - lost < LowestShownHealth)
        {
            lost = Mathf.Max(0, real - LowestShownHealth);   // the lie shrinks rather than going below 26
        }
        return real - lost;
    }

    // HUD mods that read health straight from the player are shown the lie through this (Compat/ShownHealthSwap).
    internal static bool TryGetShownHealth(PlayerControllerB player, out int shown)
    {
        shown = player.health;
        GameNetworkManager networkManager = GameNetworkManager.Instance;
        if (lost <= 0 || player.isPlayerDead || networkManager == null || player != networkManager.localPlayerController)
        {
            return false;
        }
        shown = Shown(player.health);
        return shown != player.health;
    }

    internal static int Lost => lost;

    // Whether a hit imitating this one could land right now (for the Presence, which holds PhantomAudio itself).
    internal bool CanHitAs(PlayerControllerB player, string imitating)
    {
        return Enabled && CanLandHitReason(player).Length == 0 && Hits.TryGetValue(imitating, out int damage)
            && damage <= Shown(player.health) - LowestShownHealth;
    }

    // While true, the game's per-frame sync of your body animation to other players waits (PlayerControllerBPatch),
    // so the fake flinch stays on your screen. Ordinary updates resume right after (a delay of about a second).
    internal static bool HoldAnimationSync => Time.time < flinchUntil;
    private static float flinchUntil = -9999f;

    // For the debug menu: the lie right now.
    internal static string DebugState => lost <= 0 ? "" : playing ? Invariant($"{lost} HP shown as lost (hit landing)")
        : Invariant($"{lost} HP shown as lost, {(Mathf.Min(Time.time - lastHitAt, SanityMeter.SecondsSinceDamage) < HoldSeconds ? "holding" : "creeping back")}");

    internal override string Name => "Phantom hit";

    internal override string ConfigKey => "PhantomHit";

    internal override string Family => "body";

    internal override SanityTier MinTier => SanityTier.Disturbed;

    internal override float BaseWeight => 0.8f;

    internal override float RecoverySeconds => 180f;

    internal override float MaxActiveSeconds => 10f;

    // Needs: not in the ship, room above 26 on the shown health, no real damage for 30 s, fear below 0.4, not already
    // running, and no other phantom sound currently holding the audio slot.
    internal override string CantPlayReason(PlayerControllerB player)
    {
        string reason = CanLandHitReason(player);
        if (reason.Length > 0)
        {
            return reason;
        }
        if (PhantomAudio.IsPlaying)
        {
            return "busy: another phantom sound is playing";
        }
        return "";
    }

    // Conditions required for a hit to land, without the PhantomAudio busy check so Presence (which holds PhantomAudio
    // itself) can check CanHitAs and trigger a climax hit cleanly.
    private static string CanLandHitReason(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || HUDManager.Instance == null)
        {
            return "no round";
        }
        if (playing)
        {
            return "already running";
        }
        if (player.isPlayerDead)
        {
            return "dead";
        }
        if (player.isInHangarShipRoom)
        {
            return "in ship";
        }
        int shown = Shown(player.health);
        if (shown - LowestShownHealth < SmallestHit)
        {
            return Invariant($"health: {shown} shown (needs {LowestShownHealth + SmallestHit} or more)");
        }
        if (SanityMeter.SecondsSinceDamage < RealDamageQuietSeconds)
        {
            return Invariant($"recent damage: {SanityMeter.SecondsSinceDamage:F0} s ago (needs {RealDamageQuietSeconds:F0})");
        }
        if (startOfRound.fearLevel >= HighFear)
        {
            return Invariant($"fear: {startOfRound.fearLevel:F2} (needs below {HighFear})");
        }
        return "";
    }

    internal override bool TryPlay(PlayerControllerB player, SanityTier tier)
    {
        return Start(player, tier, withCause: true, why: "");
    }

    // Also used by the Presence at the end of its closing sprint: "imitating" names what hits you (Person).
    internal bool Start(PlayerControllerB player, SanityTier tier, bool withCause, string why, string imitating = Person)
    {
        HUDManager hud = HUDManager.Instance;
        if (hud == null || playing || player.isPlayerDead)
        {
            LastFailure = "HUD not ready or a phantom hit is already running";
            return false;
        }

        int before = Shown(player.health);
        int room = before - LowestShownHealth;
        string who = imitating;
        if (!withCause && (!Hits.TryGetValue(who, out int known) || known > room))
        {
            LastFailure = Hits.ContainsKey(who) ? $"health too low for {who}'s hit" : $"{who} doesn't hit without killing";
            return false;
        }

        // The attack sound picks the monster (only ones whose hit fits); with no sound, it's a person's hit.
        // A hit never comes out of silence: on its own it needs its attack sound (no sound, no hit); from the
        // Presence, its closing sprint just happened behind you.
        string cause = why;
        if (withCause)
        {
            cause = PlayCause(player, room, out string monster, out Vector3 sourcePos);
            if (monster.Length == 0)
            {
                LastFailure = $"no attack sound could play ({cause})";
                return false;
            }
            who = monster;
            LastSource = sourcePos;
        }
        if (!Hits.TryGetValue(who, out int damage) || damage > room)
        {
            LastFailure = $"health too low for {who}'s hit";
            return false;
        }
        playing = true;
        if (!PhantomAudio.Run(Run(this, player, hud, damage, tier == SanityTier.Breaking)))
        {
            playing = false;
            LastFailure = "nothing to run it on";
            return false;
        }
        Telemetry.Event("PHANTOM_HIT", damage, Invariant(
            $"as {who} hit {damage} (shown {before} -> {before - damage}, real {player.health}) cause {cause}"));
        LastSubtype = Invariant($"{who}:{damage}");
        DayStats.NoteHit(who, damage);
        return true;
    }

    internal override void ResetDay()
    {
        playing = false;
        lost = 0;
        lostAtPeak = 0;
        creepBank = 0f;
        lastHitAt = -9999f;
        flinchUntil = -9999f;
    }

    // After the hold, the shown health creeps back ~40 HP a second (1 HP per 0.025 s, frame-rate independent, using
    // the game's own UI update with no hit animation). Real damage restarts the hold. Not while a hit is still landing.
    internal override void Watch(PlayerControllerB player)
    {
        if (lost <= 0 || playing)
        {
            return;
        }
        HUDManager hud = HUDManager.Instance;
        if (hud == null || player.isPlayerDead)
        {
            return;
        }
        float quiet = Mathf.Min(Time.time - lastHitAt, SanityMeter.SecondsSinceDamage);
        if (quiet < HoldSeconds)
        {
            creepBank = 0f;
            return;
        }
        creepBank += Time.deltaTime;
        int heal = (int)(creepBank / CreepSeconds);
        if (heal <= 0)
        {
            return;
        }
        creepBank -= heal * CreepSeconds;
        lost = Mathf.Max(0, lost - heal);
        hud.UpdateHealthUI(player.health, hurtPlayer: false);   // the HUD hook shows real - lost (the truth at 0)
        if (lost <= 0)
        {
            creepBank = 0f;
            Telemetry.Event("PHANTOM_HIT_HEALED", lostAtPeak, Invariant($"{lostAtPeak} crept back; health shown {player.health} (real)"));
            lostAtPeak = 0;
        }
    }

    // Death or a revive: the lie is over (the game shows the truth from then on).
    internal static void ClearLost()
    {
        playing = false;
        lost = 0;
        lostAtPeak = 0;
        creepBank = 0f;
        lastHitAt = -9999f;
        flinchUntil = -9999f;
    }

    // An attack sound behind you just before the hit, from a monster that fits here (the Attackers catalog) and whose
    // hit fits the room left on the shown health. monster = its name ("" if no sound played).
    private static string PlayCause(PlayerControllerB player, int room, out string monster, out Vector3 sourcePos)
    {
        monster = "";
        sourcePos = Vector3.zero;
        if (PhantomAudio.IsPlaying)
        {
            return "none (another phantom sound playing)";
        }
        bool played = PhantomSoundSymptom.PlayCloseOneShot(player, CauseMinDistance, CauseMaxDistance, out string what, out _,
            out string name, out sourcePos, candidate => Hits.TryGetValue(candidate, out int h) && h <= room);
        if (played)
        {
            monster = name;
        }
        return played ? what : "none";
    }

    private static IEnumerator Run(PhantomHitSymptom owner, PlayerControllerB player, HUDManager hud, int damage, bool breaking)
    {
        int real = player.health;
        string ended = "landed";
        SymptomTracker.EndReason endReason = SymptomTracker.EndReason.Completed;
        try
        {
            for (float t = 0f; t < CauseLead; t += Time.deltaTime)
            {
                yield return null;
            }
            if (Interrupted(player, hud, real))
            {
                ended = "stopped by real damage, death or leaving";
                endReason = player == null || player.isPlayerDead ? SymptomTracker.EndReason.InterruptedDeath
                    : !SanityMeter.OnMoon ? SymptomTracker.EndReason.Teardown
                    : player.isInHangarShipRoom ? SymptomTracker.EndReason.InterruptedShip
                    : SymptomTracker.EndReason.InterruptedRealEvent;
                yield break;
            }

            lost += damage;
            lostAtPeak = Mathf.Max(lostAtPeak, lost);
            lastHitAt = Time.time;
            creepBank = 0f;
            hud.SetCracksOnVisor(player.health);           // the HUD hook shows real - lost
            hud.UpdateHealthUI(player.health, hurtPlayer: true);
            Compat.LethalHudCompat.OnFakeHit(player);
            StartOfRound startOfRound = StartOfRound.Instance;
            if (startOfRound != null && startOfRound.damageSFX != null && hud.UIAudio != null)
            {
                hud.UIAudio.PlayOneShot(startOfRound.damageSFX, 1f);
            }
            SymptomTracker.NoteOutput(SymptomTracker.OutputFlag.Hud | SymptomTracker.OutputFlag.Audio);
            hud.ShakeCamera(damage >= BigShakeFrom ? ScreenShakeType.Big : ScreenShakeType.Small);
            Flinch(player, damage);
            SpectatorSync.SendHitFlinch(player.transform.position);
            FearSpike(player, damage >= HardHit ? HardHitFear : damage <= LightHit ? LightHitFear : HitFear);

            if (breaking)
            {
                SanityDirector.Peak("phantom hit");
            }
        }
        finally
        {
            playing = false;
            SymptomTracker.End(owner, endReason);
            Telemetry.Event("PHANTOM_HIT_END", lost, Invariant($"{ended}; health shown {Shown(player != null ? player.health : 0)} real {(player != null ? player.health : 0)}"));
        }
    }

    // What the game's own DamagePlayer does to you locally after a hit: the body flinch (the "Damage" animation and the
    // quick special-animation blend your arms show) and the adrenaline kick (a hit of 10 or more gives back stamina:
    // damage / 125 of the sprint meter). Living teammates never see the flinch (HoldAnimationSync blocks vanilla sync);
    // dead spectators see the flinch via SpectatorSync.
    private static void Flinch(PlayerControllerB player, int damage)
    {
        if (damage >= 10)
        {
            player.sprintMeter = Mathf.Clamp(player.sprintMeter + damage / 125f, 0f, 1f);
        }
        if (player.playerBodyAnimator == null)
        {
            return;
        }
        flinchUntil = Time.time + FlinchSyncHold;
        if (!player.inSpecialInteractAnimation && !player.twoHandedAnimation)
        {
            player.playerBodyAnimator.SetTrigger("Damage");
        }
        player.specialAnimationWeight = 1f;
        player.PlayQuickSpecialAnimation(0.7f);
    }

    // The hit comes with a spike like a real attack's (tagged as ours: no sanity drop for it).
    private static void FearSpike(PlayerControllerB player, float level)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.fearLevel >= level)
        {
            return;
        }
        SanityMeter.TriggerPhantomFear(player, level);
    }

    private static bool Interrupted(PlayerControllerB player, HUDManager hud, int real)
    {
        return player == null || hud == null || player.isPlayerDead || player.isInHangarShipRoom || player.health < real || !SanityMeter.OnMoon;
    }
}
