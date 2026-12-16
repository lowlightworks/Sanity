using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.AI;
using MonsterFilter = System.Func<string, bool>;   // which monsters (by name) may be chosen
using static System.FormattableString;

namespace Sanity.Symptoms;

// A monster sound with nothing there.
// WHICH monster: only ones that fit this moon and where you are (inside or outside), boosted for ~3 minutes when you
//   recently detected one (by sight, audible sound, or a real scare) and cooled down for ~3.5 minutes right after
//   being faked so the same monster doesn't repeat. No unseen boosts or misdirection.
// HOW OFTEN: holds back on small monster pools (1-2 monsters in this area) and gets a soft jumpiness lift toward 1.0
//   for a couple minutes after real detection or danger.
// WHERE: behind or beside you (never where you're looking), on walkable floor at about your height, clear of a real
//   monster of the same kind within 8 m. Stricter up close: nearby sounds must be on your floor; distant ones get more leeway.
// HOW FAR: by tier. At Breaking, rhythmic sounds (footsteps, chitter, breathing) approach you.
// WHEN: an outdoor night monster that isn't actually out yet is only believable late in the day, so before
//   Sundown its sound usually doesn't pass (skipped only when the debug menu ignores conditions).
internal sealed class PhantomSoundSymptom : Symptom
{
    private const float OverlapGuardRadius = 8f;        // don't stack a fake right on top of a real monster of the same kind
    private const int PlacementAttempts = 16;
    private const float SoundHeight = 0.8f;             // roughly where a monster's sound comes from, above the floor

    // Detection (sight or audible sound) and soft jumpiness.
    private const float ScanInterval = 0.5f;
    private const float SightRange = 35f;
    private const float SightHalfAngle = 55f;
    private const float SoundDetectRange = 25f;
    private const float SoundMaxHeight = 6f;
    private const float SoundAudibleFraction = 0.75f;
    private const float DetectedMaxBoost = 2.5f;        // weight multiplier right after you detect a monster
    private const float DetectedDecaySeconds = 180f;    // ~3 min smooth decay back to baseline
    private const float DetectedMaxAge = 480f;          // forgotten after 8 min
    private const float RepeatFloor = 0.1f;             // weight right after faking a monster
    private const float RepeatRecoverySeconds = 210f;   // ~3.5 min smooth recovery (anti-repeat)
    private const float CalmBelievability = 0.80f;      // peaceful baseline before jumpiness lifts toward 1.0
    private const float JumpinessDecaySeconds = 150f;   // ~2.5 min smooth fade after real danger/detection
    private const float OneMonsterFactor = 0.45f;       // holdback when only 1 fakeable monster fits here
    private const float TwoMonsterFactor = 0.75f;       // holdback when 2 fit here (3+ = 1.0)
    private const float FearDetectRadius = 30f;         // real fear jump credits the nearest monster within this range

    // Outdoor night monsters (the moon's outside list) that aren't alive: chance their sound is believable.
    private const float DaytimePlausibility = 0.3f;     // until mid-afternoon (about 1 round in 5 per player)
    private const float PlausibilityRampStart = 0.5f;   // day fraction where it starts rising
    private const float PlausibilityFullAt = 0.63f;     // the game's Sundown: from here, fully believable

    private static readonly Dictionary<string, float> DetectedAt = new Dictionary<string, float>(System.StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, float> FakedAt = new Dictionary<string, float>(System.StringComparer.OrdinalIgnoreCase);
    private static float lastDangerAt = -9999f;

    private readonly List<Candidate> candidates = new List<Candidate>();
    private float scanTimer;
    private float currentBelievability = 1f;

    // The one instance the director holds, for other symptoms that borrow its catalog (phantom hit's cause sound).
    private static PhantomSoundSymptom? instance;

    internal PhantomSoundSymptom()
    {
        instance = this;
    }

    // The Presence's mask: a monster that fits here (same rules and weights as a phantom sound), and its sound to use
    // as a voice (a one-shot if it has one). False if nothing fits.
    internal static bool PickMask(PlayerControllerB player, out MonsterEntry entry, out EnemyAI example, out MonsterSound voice,
                                  out AudioClip[] clips)
    {
        entry = null!;
        example = null!;
        voice = null!;
        clips = null!;
        PhantomSoundSymptom? self = instance;
        StartOfRound startOfRound = StartOfRound.Instance;
        if (self == null || startOfRound == null || startOfRound.currentLevel == null || RoundManager.Instance == null)
        {
            return false;
        }
        self.BuildCandidates(player, player.isInsideFactory);
        self.candidates.RemoveAll(c => NotAMask(c.Entry.Name));
        if (self.candidates.Count == 0)
        {
            return false;
        }
        foreach (Candidate candidate in self.candidates)
        {
            if (PhantomStepsSymptom.FootstepsOf(candidate.Entry) != null)
            {
                candidate.Weight *= 3f;   // a mask you can hear walking is a better presence than one that only calls out
            }
        }
        Candidate chosen = self.PickCandidate();
        foreach (MonsterSound option in chosen.Entry.Sounds)
        {
            AudioClip[]? optionClips = option.Clips(chosen.Example);
            if (optionClips != null && optionClips.Length > 0 && (voice == null || (voice.Rhythmic && !option.Rhythmic)))
            {
                voice = option;
                clips = optionClips;
            }
        }
        if (voice == null)
        {
            return false;
        }
        entry = chosen.Entry;
        example = chosen.Example;
        return true;
    }

    // Monsters that make no sense as something following you around: the Hygrodere (not threatening), the snare flea
    // (waits on the ceiling) and the Nutcracker (its only sound here is a torso turn).
    private static bool NotAMask(string name)
    {
        return name == "Hygrodere" || name == "Snare flea" || name == "Nutcracker";
    }

    // A single close sound behind you, phantom hit's "something got you": an attack sound from a monster that attacks
    // without killing outright (MonsterSoundCatalog.Attackers) and fits here (this moon's spawn lists, inside/outside,
    // weighted like a phantom sound; a monster only on the night list, not alive, passes the same time-of-day odds).
    internal static bool PlayCloseOneShot(PlayerControllerB player, float minDistance, float maxDistance, out string what,
                                          out EnemyAI? attacker, out string monster, MonsterFilter? allow = null)
    {
        what = "none";
        attacker = null;
        monster = "";
        PhantomSoundSymptom? self = instance;
        StartOfRound startOfRound = StartOfRound.Instance;
        if (self == null || startOfRound == null || startOfRound.currentLevel == null || RoundManager.Instance == null
            || PhantomAudio.IsPlaying)
        {
            return false;
        }

        bool inside = player.isInsideFactory;
        self.BuildCandidates(player, inside, MonsterSoundCatalog.Attackers);
        if (allow != null)
        {
            self.candidates.RemoveAll(c => !allow(c.Entry.Name));
        }
        self.candidates.RemoveAll(c => Random.value > Plausibility(c));
        if (self.candidates.Count == 0)
        {
            return false;
        }
        Candidate chosen = self.PickCandidate();
        MonsterSound? sound = null;
        AudioClip[]? clips = null;
        foreach (MonsterSound option in chosen.Entry.Sounds)
        {
            AudioClip[]? optionClips = option.Clips(chosen.Example);
            if (optionClips != null && optionClips.Length > 0 && (sound == null || (sound.Rhythmic && !option.Rhythmic)))
            {
                sound = option;
                clips = optionClips;
            }
        }
        if (sound == null || clips == null)
        {
            return false;
        }

        Vector3 origin = player.transform.position;
        Vector3 forward = PhantomPlacement.LookDirection(player);
        for (int attempt = 0; attempt < PlacementAttempts; attempt++)
        {
            Vector3 direction = PhantomPlacement.RandomBehindDirection(forward);
            float distance = Random.Range(minDistance, maxDistance);
            if (!TrySample(origin, origin + direction * distance, 2f, minDistance * 0.6f, out Vector3 point))
            {
                continue;
            }
            AudioSource? template = sound.Source(chosen.Example);
            if (template == null)
            {
                template = chosen.Example.creatureVoice;
            }
            if (!PhantomAudio.Play(player, sound, clips, template, new[] { point }))
            {
                return false;
            }
            what = Invariant($"{chosen.Entry.Name} {sound.Name} {distance:F1}m {PhantomPlacement.Side(player, point)}");
            attacker = chosen.Example;
            monster = chosen.Entry.Name;
            return true;
        }
        return false;
    }

    internal override string Name => "Phantom sound";

    internal override string ConfigKey => "PhantomSound";

    internal override bool HoldsForSprint => true;

    internal override string Family => "sound";

    internal override SanityTier MinTier => SanityTier.Uneasy;

    internal override float BaseWeight => 0.6f;

    internal override float WeightAt(SanityTier tier) => BaseWeight * currentBelievability;

    internal override float RecoverySeconds => 90f;

    internal override void Watch(PlayerControllerB player)
    {
        if (player.isPlayerDead)
        {
            return;
        }
        scanTimer -= Time.deltaTime;
        if (scanTimer > 0f)
        {
            return;
        }
        scanTimer = ScanInterval;

        StartOfRound startOfRound = StartOfRound.Instance;
        RoundManager roundManager = RoundManager.Instance;
        if (startOfRound == null || roundManager == null || roundManager.SpawnedEnemies == null)
        {
            return;
        }

        bool inside = player.isInsideFactory;
        Vector3 playerPos = player.transform.position;
        Transform? eye = player.gameplayCamera != null ? player.gameplayCamera.transform : null;

        foreach (EnemyAI enemy in roundManager.SpawnedEnemies)
        {
            if (enemy == null || enemy.isEnemyDead || enemy.isOutside == inside
                || enemy is DoublewingAI || enemy is DocileLocustBeesAI)
            {
                continue;
            }

            Vector3 enemyPos = enemy.transform.position;
            float dist = Vector3.Distance(enemyPos, playerPos);
            bool seen = false;
            if (eye != null && dist <= SightRange)
            {
                Vector3 target = enemyPos + Vector3.up;
                if (Vector3.Angle(eye.forward, target - eye.position) <= SightHalfAngle
                    && !Physics.Linecast(eye.position, target, startOfRound.collidersAndRoomMask, QueryTriggerInteraction.Ignore))
                {
                    seen = true;
                }
            }

            bool heard = !seen && dist <= SoundDetectRange
                && Mathf.Abs(enemyPos.y - playerPos.y) <= SoundMaxHeight
                && (IsAudible(enemy.creatureVoice, dist) || IsAudible(enemy.creatureSFX, dist));

            if (seen || heard)
            {
                string key = EnemyKey(enemy);
                if (key.Length > 0)
                {
                    DetectedAt[key] = Time.time;
                }
                lastDangerAt = Time.time;
            }
        }
    }

    internal override void ResetDay()
    {
        DetectedAt.Clear();
        FakedAt.Clear();
        lastDangerAt = -9999f;
        scanTimer = 0f;
        currentBelievability = 1f;
    }

    internal static void NoteDanger()
    {
        lastDangerAt = Time.time;
    }

    private static bool IsAudible(AudioSource? source, float distance)
    {
        return source != null && source.isPlaying && source.volume > 0.01f && distance <= source.maxDistance * SoundAudibleFraction;
    }

    private static string EnemyKey(EnemyAI? enemy)
    {
        if (enemy == null)
        {
            return "";
        }
        if (enemy.enemyType != null && !string.IsNullOrEmpty(enemy.enemyType.enemyName))
        {
            return enemy.enemyType.enemyName;
        }
        return enemy.GetType().Name;
    }

    // Needs: not in the ship, no phantom sound already playing, and a monster that fits this
    // moon and where you are (inside or outside). The time-of-day check and finding a free spot happen in TryPlay.
    internal override string CantPlayReason(PlayerControllerB player)
    {
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.currentLevel == null || RoundManager.Instance == null)
        {
            return "no round";
        }
        if (PhantomAudio.IsPlaying)
        {
            return "already playing";
        }
        if (player.isSprinting && !SanityDirector.SprintCheckOff)
        {
            return SanityDirector.SprintingReason;   // your own footsteps drown it out (the director may hold it)
        }
        if (player.isInHangarShipRoom)
        {
            return "in ship";
        }

        // Looking only: TryPlay builds this list again before it picks.
        bool inside = player.isInsideFactory;
        BuildCandidates(player, inside);
        if (candidates.Count == 0)
        {
            return inside ? "no monster: none fits inside on this moon" : "no monster: none fits outside on this moon";
        }
        return "";
    }

    internal override bool TryPlay(PlayerControllerB player, SanityTier tier)
    {
        // Normally guaranteed by CanPlay, but the debug menu can skip CanPlay.
        StartOfRound startOfRound = StartOfRound.Instance;
        if (startOfRound == null || startOfRound.currentLevel == null || RoundManager.Instance == null)
        {
            LastFailure = "not in a round";
            return false;
        }

        bool inside = player.isInsideFactory;
        BuildCandidates(player, inside);
        if (candidates.Count == 0)
        {
            LastFailure = inside ? "no fitting inside monster on this moon" : "no fitting outside monster on this moon";
            return false;
        }

        Candidate chosen = PickCandidate();

        // A night monster that isn't out yet: usually not believable this early in the day.
        float plausibility = Plausibility(chosen);
        if (!SanityDirector.ConditionsIgnored && Random.value >= plausibility)
        {
            LastFailure = Invariant($"{chosen.Entry.Name} isn't believable at this time of day (passes {plausibility * 100f:F0}% of the time)");
            return false;
        }

        // Pick one of its sounds that actually has clips.
        MonsterSound? sound = null;
        AudioClip[]? clips = null;
        int start = Random.Range(0, chosen.Entry.Sounds.Length);
        for (int i = 0; i < chosen.Entry.Sounds.Length && sound == null; i++)
        {
            MonsterSound option = chosen.Entry.Sounds[(start + i) % chosen.Entry.Sounds.Length];
            AudioClip[]? optionClips = option.Clips(chosen.Example);
            if (optionClips != null && optionClips.Length > 0)
            {
                sound = option;
                clips = optionClips;
            }
        }
        if (sound == null || clips == null)
        {
            LastFailure = $"{chosen.Entry.Name} has no usable sounds";
            return false;
        }

        AudioSource? template = sound.Source(chosen.Example);
        if (template == null)
        {
            template = chosen.Example.creatureVoice;
        }

        bool approaching = tier == SanityTier.Breaking && sound.Rhythmic;
        int count = sound.Rhythmic ? Random.Range(sound.MinCount, sound.MaxCount + 1) : 1;
        Vector3[]? positions = Place(player, inside, tier, approaching, count, chosen.Entry);
        if (positions == null)
        {
            LastFailure = "no free spot behind or beside you";
            return false;
        }

        if (!PhantomAudio.Play(player, sound, clips, template, positions))
        {
            LastFailure = "a phantom sound is already playing";
            return false;
        }

        string fakedKey = EnemyKey(chosen.Example);
        if (fakedKey.Length > 0)
        {
            FakedAt[fakedKey] = Time.time;
        }

        float distance = Vector3.Distance(player.transform.position, positions[0]);
        string detail = Invariant($"{chosen.Entry.Name} {sound.Name} x{count}{(approaching ? " approaching" : "")} ")
            + Invariant($"{distance:F0}m {PhantomPlacement.Side(player, positions[0])} ({chosen.Origin})");
        Telemetry.Event("PHANTOM_SOUND", distance, detail);
        string statsOrigin = chosen.Origin == "detected recently" ? "detected" : "pool";
        float jumpy = Mathf.Exp(-Mathf.Max(0f, Time.time - lastDangerAt) / JumpinessDecaySeconds);
        DayStats.NoteSound(chosen.Example, chosen.Entry.Name, player, statsOrigin, candidates.Count, jumpy);
        LastSource = positions[0];
        return true;
    }

    // ---- Which monster ----

    private sealed class Candidate
    {
        internal MonsterEntry Entry = null!;
        internal EnemyAI Example = null!;    // a live one if there is one, otherwise the moon's prefab
        internal float Weight;
        internal string Origin = "";
        internal bool NightOnly;             // only from the moon's outside (night) list, and not alive
    }

    private void BuildCandidates(PlayerControllerB player, bool inside, MonsterEntry[]? catalog = null)
    {
        candidates.Clear();
        MonsterEntry[] list = catalog ?? MonsterSoundCatalog.All;

        // Could spawn on this moon, in this area (weight 1).
        SelectableLevel level = StartOfRound.Instance.currentLevel;
        if (inside)
        {
            AddSpawnable(level.Enemies, nightList: false, list);
        }
        else
        {
            AddSpawnable(level.OutsideEnemies, nightList: true, list);
            AddSpawnable(level.DaytimeEnemies, nightList: false, list);
        }

        // Also include any dynamically spawned monsters in this area and prefer a live instance for audio clips
        // (no weight boost just for being alive unseen).
        foreach (EnemyAI enemy in RoundManager.Instance.SpawnedEnemies)
        {
            if (enemy == null || enemy.isEnemyDead || enemy.isOutside == inside)
            {
                continue;
            }

            MonsterEntry? entry = MonsterSoundCatalog.Find(list, enemy);
            if (entry == null)
            {
                continue;
            }

            Candidate candidate = GetOrAdd(entry, enemy);
            candidate.Example = enemy;
            if (candidate.Weight < 1f)
            {
                candidate.Weight = 1f;
                candidate.Origin = "could spawn here";
            }
        }

        foreach (Candidate candidate in candidates)
        {
            string key = EnemyKey(candidate.Example);
            if (key.Length == 0)
            {
                continue;
            }
            if (DetectedAt.TryGetValue(key, out float detectedAt))
            {
                float age = Time.time - detectedAt;
                if (age >= 0f && age <= DetectedMaxAge)
                {
                    candidate.Weight *= 1f + (DetectedMaxBoost - 1f) * Mathf.Exp(-age / DetectedDecaySeconds);
                    candidate.NightOnly = false;   // you noticed it, so it's believable any time
                    candidate.Origin = "detected recently";
                }
            }
            if (FakedAt.TryGetValue(key, out float fakedAt))
            {
                float age = Mathf.Max(0f, Time.time - fakedAt);
                candidate.Weight *= RepeatFloor + (1f - RepeatFloor) * (1f - Mathf.Exp(-age / RepeatRecoverySeconds));
            }
        }

        if (catalog == null)
        {
            currentBelievability = ComputeBelievability();
        }
    }

    private float ComputeBelievability()
    {
        float effectivePool = 0f;
        foreach (Candidate candidate in candidates)
        {
            effectivePool += Plausibility(candidate);
        }

        float poolFactor = effectivePool <= 0f ? 0f
            : effectivePool <= 1f ? OneMonsterFactor
            : effectivePool <= 2f ? Mathf.Lerp(OneMonsterFactor, TwoMonsterFactor, effectivePool - 1f)
            : Mathf.Lerp(TwoMonsterFactor, 1f, Mathf.Clamp01(effectivePool - 2f));

        float jumpy = Mathf.Exp(-Mathf.Max(0f, Time.time - lastDangerAt) / JumpinessDecaySeconds);
        float jumpinessFactor = Mathf.Lerp(CalmBelievability, 1f, jumpy);
        return poolFactor * jumpinessFactor;
    }

    // Real fear jump near a monster: updates jumpiness and credits the nearest monster as recently detected.
    internal static void NoteEcho(PlayerControllerB player)
    {
        NoteDanger();
        RoundManager roundManager = RoundManager.Instance;
        if (roundManager == null || roundManager.SpawnedEnemies == null)
        {
            return;
        }
        EnemyAI? nearest = null;
        float best = FearDetectRadius;
        foreach (EnemyAI enemy in roundManager.SpawnedEnemies)
        {
            if (enemy == null || enemy.isEnemyDead)
            {
                continue;
            }
            float distance = Vector3.Distance(enemy.transform.position, player.transform.position);
            if (distance < best)
            {
                best = distance;
                nearest = enemy;
            }
        }
        if (nearest == null)
        {
            return;
        }
        string key = EnemyKey(nearest);
        if (key.Length > 0)
        {
            DetectedAt[key] = Time.time;
        }
        MonsterEntry? entry = MonsterSoundCatalog.Find(nearest);
        if (entry != null)
        {
            Telemetry.Event("ECHO", best, $"real scare near a {entry.Name}: its sound is boosted for a few minutes");
        }
    }

    private void AddSpawnable(List<SpawnableEnemyWithRarity> list, bool nightList, MonsterEntry[] catalog)
    {
        if (list == null)
        {
            return;
        }

        foreach (SpawnableEnemyWithRarity spawnable in list)
        {
            if (spawnable == null || spawnable.rarity <= 0 || spawnable.enemyType == null
                || spawnable.enemyType.enemyPrefab == null)
            {
                continue;
            }

            EnemyAI prefab = spawnable.enemyType.enemyPrefab.GetComponent<EnemyAI>();
            if (prefab == null)
            {
                continue;
            }

            MonsterEntry? entry = MonsterSoundCatalog.Find(catalog, prefab);
            if (entry == null)
            {
                continue;
            }

            Candidate candidate = GetOrAdd(entry, prefab);
            if (candidate.Weight < 1f)
            {
                candidate.Weight = 1f;
                candidate.Origin = "could spawn here";
                candidate.NightOnly = nightList;
            }
            else if (!nightList)
            {
                candidate.NightOnly = false;   // also on a daytime or inside list
            }
        }
    }

    private Candidate GetOrAdd(MonsterEntry entry, EnemyAI example)
    {
        foreach (Candidate existing in candidates)
        {
            if (existing.Entry == entry)
            {
                return existing;
            }
        }

        Candidate candidate = new Candidate { Entry = entry, Example = example };
        candidates.Add(candidate);
        return candidate;
    }

    // 1 = always believable. Night-only monsters: DaytimePlausibility until mid-afternoon, rising to 1 at Sundown.
    private static float Plausibility(Candidate candidate)
    {
        if (!candidate.NightOnly)
        {
            return 1f;
        }

        float rise = Mathf.InverseLerp(PlausibilityRampStart, PlausibilityFullAt, SanityMeter.DayFraction);
        return Mathf.Lerp(DaytimePlausibility, 1f, rise);
    }

    private Candidate PickCandidate()
    {
        float total = 0f;
        foreach (Candidate candidate in candidates)
        {
            total += candidate.Weight;
        }

        float roll = Random.value * total;
        foreach (Candidate candidate in candidates)
        {
            roll -= candidate.Weight;
            if (roll <= 0f)
            {
                return candidate;
            }
        }
        return candidates[candidates.Count - 1];
    }

    // ---- Where ----

    private static Vector3[]? Place(PlayerControllerB player, bool inside, SanityTier tier, bool approaching,
                                    int count, MonsterEntry entry)
    {
        Vector3 origin = player.transform.position;
        Vector3 forward = PhantomPlacement.LookDirection(player);

        // Stricter up close: nearby sounds must be on your floor.
        float heightTolerance = tier == SanityTier.Breaking ? (inside ? 2f : 4f) : (inside ? 3.5f : 8f);

        GetDistances(tier, out float minDistance, out float maxDistance);

        for (int attempt = 0; attempt < PlacementAttempts; attempt++)
        {
            Vector3 direction = PhantomPlacement.RandomBehindDirection(forward);

            if (!approaching)
            {
                float distance = Random.Range(minDistance, maxDistance);
                if (TrySample(origin, origin + direction * distance, heightTolerance, minDistance * 0.7f, out Vector3 point)
                    && !TooCloseToSameMonster(point, entry))
                {
                    Vector3[] same = new Vector3[count];
                    for (int i = 0; i < count; i++)
                    {
                        same[i] = point;
                    }
                    return same;
                }
                continue;
            }

            // Approaching: from about 9 m in to about 4 m, each repeat a bit closer.
            if (!TrySample(origin, origin + direction * Random.Range(8f, 10f), heightTolerance, 6f, out Vector3 from)
                || !TrySample(origin, origin + direction * Random.Range(3f, 4.5f), heightTolerance, 2.5f, out Vector3 to)
                || TooCloseToSameMonster(from, entry)
                || TooCloseToSameMonster(to, entry))
            {
                continue;
            }

            Vector3[] path = new Vector3[count];
            Vector3 previous = from;
            for (int i = 0; i < count; i++)
            {
                float t = count > 1 ? (float)i / (count - 1) : 1f;
                Vector3 step = Vector3.Lerp(from, to, t);
                previous = NavMesh.SamplePosition(step, out NavMeshHit hit, 1.5f, NavMesh.AllAreas)
                    ? hit.position + Vector3.up * SoundHeight
                    : previous;
                path[i] = previous;
            }
            return path;
        }

        return null;
    }

    private static void GetDistances(SanityTier tier, out float min, out float max)
    {
        if (tier == SanityTier.Breaking)
        {
            min = 3.5f;   // further away is too easy to miss
            max = 7f;
        }
        else if (tier == SanityTier.Disturbed)
        {
            min = 6f;
            max = 11f;
        }
        else
        {
            min = 10f;
            max = 16f;
        }
    }

    private static bool TooCloseToSameMonster(Vector3 point, MonsterEntry entry)
    {
        RoundManager roundManager = RoundManager.Instance;
        if (roundManager == null || roundManager.SpawnedEnemies == null)
        {
            return false;
        }
        foreach (EnemyAI enemy in roundManager.SpawnedEnemies)
        {
            if (enemy != null && !enemy.isEnemyDead && entry.Is(enemy)
                && Vector3.Distance(enemy.transform.position, point) < OverlapGuardRadius)
            {
                return true;
            }
        }
        return false;
    }

    // A floor point from the shared placement, lifted to where a monster's sound comes from.
    private static bool TrySample(Vector3 origin, Vector3 point, float heightTolerance, float minFlatDistance,
                                  out Vector3 result)
    {
        bool found = PhantomPlacement.TrySample(origin, point, heightTolerance, minFlatDistance, out Vector3 floor);
        result = found ? floor + Vector3.up * SoundHeight : Vector3.zero;
        return found;
    }
}
