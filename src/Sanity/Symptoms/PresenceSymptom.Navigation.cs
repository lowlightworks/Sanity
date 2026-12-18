using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.AI;

namespace Sanity.Symptoms;

internal sealed partial class PresenceSymptom
{
    // ---- Movement & stride-driven footsteps ----

    private static void MoveAlongPath(PlayerControllerB player, float distance, bool walk, bool forceRetreat = false)
    {
        if (!navAnchored && !forceRetreat && state != State.Withdraw)
        {
            return;
        }

        if (state != State.Retreat && (!hasGoal || Time.time >= nextGoalAt))
        {
            nextGoalAt = Time.time + Random.Range(3.5f, 6f);
            goalPoint = PickGoal(player, distance);
            hasGoal = true;
            nextRepath = 0f;
        }

        float walkBase = WalkPace(player);
        float sprintBase = SprintPace(player);
        float speed;
        if (state == State.Withdraw)
        {
            speed = walkBase * 0.95f;
        }
        else if (forceRetreat)
        {
            speed = sprintBase;
        }
        else if (wave == Wave.Surge)
        {
            speed = Mathf.Clamp(Mathf.Max(playerSpeed * 1.15f, sprintBase * 0.85f), walkBase * 1.2f, sprintBase);
        }
        else
        {
            float want = wave == Wave.Observe ? 8f : 5.5f;
            if (playerSpeed < 0.5f && distance <= want + 1.5f)
            {
                if (hasGoal && Vector3.Distance(position, goalPoint) > 1.2f)
                {
                    speed = walkBase * 0.55f;
                }
                else
                {
                    speed = 0f;
                    nextEnvCueAt = Mathf.Min(nextEnvCueAt, Time.time + Random.Range(1.2f, 2.5f));
                }
            }
            else
            {
                speed = Mathf.Clamp(Mathf.Max(playerSpeed * 1.05f, distance > want + 2.5f ? walkBase * 1.25f : walkBase * 0.95f), walkBase * 0.85f, sprintBase);
            }
        }

        if (speed <= 0.15f)
        {
            return;
        }

        if (Time.time >= nextRepath)
        {
            nextRepath = Time.time + RepathSeconds;
            ComputePath(goalPoint);
        }

        bool hasPath = corners.Length > 0 && corner < corners.Length;
        float left = speed * Time.deltaTime;
        float moved = 0f;

        if (hasPath)
        {
            while (left > 0f && corner < corners.Length)
            {
                Vector3 to = corners[corner];
                float span = Vector3.Distance(position, to);
                if (span <= left)
                {
                    position = to;
                    left -= span;
                    moved += span;
                    corner++;
                }
                else
                {
                    position = Vector3.MoveTowards(position, to, left);
                    moved += left;
                    left = 0f;
                }
            }
        }
        else if (forceRetreat || state == State.Withdraw)
        {
            Vector3 flatStep = PhantomPlacement.Flat(goalPoint - position) * left;
            if (flatStep != Vector3.zero)
            {
                position += flatStep;
                moved += flatStep.magnitude;
            }
        }

        if (moved <= 0f)
        {
            return;
        }

        bool running = !walk || speed >= RunSpeed;
        strideMoved += moved;
        float stride = running ? RunStride : WalkStride;
        float minGap = running ? MinRunStepGap : MinWalkStepGap;
        if (strideMoved >= stride && Time.time - lastStepAt >= minGap)
        {
            strideMoved = 0f;
            if (state == State.Retreat)
            {
                if (retreatStepsLeft > 0)
                {
                    retreatStepsLeft--;
                    retreatStepsTaken++;
                    PlaySingleStep(player, sprinting: true);
                }
            }
            else if (wave == Wave.Observe && Random.value < 0.2f)
            {
                PlayFoley(FoleyKind.DragFoot, position + Vector3.up * 0.2f, Random.Range(0.88f, 1.04f), 0.7f);
            }
            else
            {
                PlaySingleStep(player, sprinting: running);
            }
        }
    }

    private static Vector3 PickGoal(PlayerControllerB player, float distance)
    {
        Vector3 here = player.transform.position;
        if (state == State.Withdraw)
        {
            Vector3 away = PhantomPlacement.Flat(position - here);
            if (away == Vector3.zero)
            {
                away = -PhantomPlacement.LookDirection(player);
            }
            return position + away * 15f;
        }
        if (wave == Wave.Surge)
        {
            if (PhantomStepsSymptom.TryTrailPoint(here, 2.5f, out Vector3 closeTrail, out _))
            {
                return closeTrail;
            }
            return here;
        }

        // Topology-aware flank: 55% ahead-lateral intersection cut, 45% trail follow.
        if (Random.value < 0.55f || distance > 11f)
        {
            Vector3 look = PhantomPlacement.LookDirection(player);
            float minBand = personality == Personality.Cautious ? 7.5f : 5.5f;
            float maxBand = personality == Personality.Cautious ? 11.5f : 8.5f;
            float height = inside ? 3.5f : 7f;
            for (int i = 0; i < 6; i++)
            {
                float angle = flankSide * Random.Range(70f, 130f);
                if (i >= 3)
                {
                    angle = -angle;
                }
                Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * look;
                Vector3 candidate = here + dir * Random.Range(minBand, maxBand);
                if (PhantomPlacement.TrySample(here, candidate, height, 4f, out Vector3 sampled)
                    && !Seen(player, Vector3.Distance(here, sampled), sampled)
                    && NavMesh.CalculatePath(position, sampled, NavMesh.AllAreas, Path))
                {
                    if (Path.status == NavMeshPathStatus.PathComplete)
                    {
                        return sampled;
                    }
                    if (Path.status == NavMeshPathStatus.PathPartial && Path.corners.Length > 1)
                    {
                        Vector3 end = Path.corners[Path.corners.Length - 1];
                        if (Vector3.Distance(position, end) >= 2.5f
                            && Vector3.Distance(here, end) >= 3.5f
                            && !Seen(player, Vector3.Distance(here, end), end))
                        {
                            return end;
                        }
                    }
                }
            }
        }

        float followDist = personality == Personality.Cautious ? Random.Range(7f, 10f) : Random.Range(5f, 7.5f);
        if (PhantomStepsSymptom.TryTrailPoint(here, followDist, out Vector3 onPath, out _)
            && PhantomPlacement.FlatDistance(here, onPath) >= 3.5f)
        {
            return onPath;
        }

        // Local unseen NavMesh pacing fallback for tight or sectioned modded interiors.
        float localHeight = inside ? 3.5f : 7f;
        for (int i = 0; i < 4; i++)
        {
            Vector3 offset = Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up) * Vector3.forward * Random.Range(3f, 7f);
            if (PhantomPlacement.TrySample(position, position + offset, localHeight, 2f, out Vector3 localPoint)
                && Vector3.Distance(here, localPoint) >= 3.5f
                && !Seen(player, Vector3.Distance(here, localPoint), localPoint))
            {
                return localPoint;
            }
        }

        nextGoalAt = Time.time + 2f;
        nextEnvCueAt = Mathf.Min(nextEnvCueAt, Time.time + 1.0f);
        return position;
    }

    private static void ComputePath(Vector3 target)
    {
        if (NavMesh.CalculatePath(position, target, NavMesh.AllAreas, Path) && Path.corners.Length > 1)
        {
            corners = Path.corners;
            corner = 1;
        }
        else
        {
            corners = System.Array.Empty<Vector3>();
            corner = 0;
        }
    }

    private static void NudgeTowardCoverOrSide(PlayerControllerB player, float maxStep)
    {
        Vector3 side = Vector3.Cross(Vector3.up, PhantomPlacement.LookDirection(player)) * flankSide;
        Vector3 candidate = position + side * maxStep;
        if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1.5f, NavMesh.AllAreas)
            && !Seen(player, Vector3.Distance(player.transform.position, hit.position), hit.position))
        {
            position = hit.position;
        }
    }

    // ---- Placement & visibility ----

    private static bool TrySpawnPoint(PlayerControllerB player, StartOfRound startOfRound, SanityTier tier, out Vector3 point, out bool isNav)
    {
        float min = tier == SanityTier.Uneasy ? 7f : 5f;
        float max = tier == SanityTier.Uneasy ? 11f : 8.5f;
        Vector3 origin = player.transform.position;
        Vector3 look = PhantomPlacement.LookDirection(player);
        float height = player.isInsideFactory ? 3.5f : 7f;

        for (int attempt = 0; attempt < 14; attempt++)
        {
            Vector3 direction = PhantomPlacement.RandomBehindDirection(look);
            if (PhantomPlacement.TrySample(origin, origin + direction * Random.Range(min, max), height, min * 0.6f, out point)
                && !Seen(player, Vector3.Distance(origin, point), point))
            {
                isNav = true;
                return true;
            }
        }

        // Indoor fallback: anchor to nearest unseen door, vent, or valve.
        if (player.isInsideFactory)
        {
            if (TryIndoorFixtureFallback(player, origin, out point, out isNav))
            {
                return true;
            }
        }
        else
        {
            // Outdoor fallback for steep/vertical modded moons where NavMesh is sparse.
            for (int attempt = 0; attempt < 12; attempt++)
            {
                Vector3 dir = PhantomPlacement.RandomBehindDirection(look);
                Vector3 probeTop = origin + dir * Random.Range(6f, 12f) + Vector3.up * 12f;
                if (Physics.Raycast(probeTop, Vector3.down, out RaycastHit hit, 30f, startOfRound.collidersAndRoomMaskAndDefault, QueryTriggerInteraction.Ignore))
                {
                    if (Mathf.Abs(hit.point.y - origin.y) <= 10f && !Seen(player, Vector3.Distance(origin, hit.point), hit.point))
                    {
                        point = hit.point;
                        isNav = NavMesh.SamplePosition(point, out NavMeshHit navHit, 1.5f, NavMesh.AllAreas);
                        if (isNav)
                        {
                            point = navHit.position;
                        }
                        return true;
                    }
                }
            }
        }

        point = Vector3.zero;
        isNav = false;
        return false;
    }

    private static bool TryIndoorFixtureFallback(PlayerControllerB player, Vector3 origin, out Vector3 point, out bool isNav)
    {
        float bestDist = float.MaxValue;
        Vector3 best = Vector3.zero;

        for (int i = 0; i < cachedDoors.Length; i++)
        {
            DoorLock door = cachedDoors[i];
            if (door != null && door.gameObject.activeInHierarchy)
            {
                ConsiderFixture(player, origin, door.transform.position, ref best, ref bestDist);
            }
        }
        RoundManager rm = RoundManager.Instance;
        if (rm != null && rm.allEnemyVents != null)
        {
            for (int i = 0; i < rm.allEnemyVents.Length; i++)
            {
                EnemyVent vent = rm.allEnemyVents[i];
                if (vent != null && !vent.occupied && !vent.ventIsOpen)
                {
                    ConsiderFixture(player, origin, vent.transform.position, ref best, ref bestDist);
                }
            }
        }
        for (int i = 0; i < cachedValves.Length; i++)
        {
            SteamValveHazard valve = cachedValves[i];
            if (valve != null && valve.gameObject.activeInHierarchy)
            {
                ConsiderFixture(player, origin, valve.transform.position, ref best, ref bestDist);
            }
        }

        if (bestDist < float.MaxValue)
        {
            isNav = NavMesh.SamplePosition(best, out NavMeshHit hit, 2f, NavMesh.AllAreas);
            point = isNav ? hit.position : best;
            return true;
        }
        point = Vector3.zero;
        isNav = false;
        return false;
    }

    private static void ConsiderFixture(PlayerControllerB player, Vector3 origin, Vector3 candidate, ref Vector3 best, ref float bestDist)
    {
        float d = Vector3.Distance(origin, candidate);
        if (d < 5f || d > 16f || Mathf.Abs(candidate.y - origin.y) > 6f)
        {
            return;
        }
        if (!Seen(player, d, candidate) && d < bestDist)
        {
            bestDist = d;
            best = candidate;
        }
    }

    private static bool TryPickRetreatPoint(PlayerControllerB player, out Vector3 point)
    {
        Vector3 origin = player.transform.position;
        Vector3 look = PhantomPlacement.LookDirection(player);
        float height = inside ? 3.5f : 7f;
        Vector3 fallback = Vector3.zero;
        bool hasFallback = false;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            float sideAngle = (attempt < 5 ? flankSide : -flankSide) * Random.Range(100f, 165f);
            Vector3 dir = Quaternion.AngleAxis(sideAngle, Vector3.up) * look;
            Vector3 candidate = position + dir * Random.Range(6.5f, 12f);
            if (!PhantomPlacement.TrySample(origin, candidate, height, 3.5f, out Vector3 sampled)
                || Seen(player, Vector3.Distance(origin, sampled), sampled))
            {
                continue;
            }
            if (!hasFallback)
            {
                fallback = sampled;
                hasFallback = true;
            }
            if (NavMesh.CalculatePath(position, sampled, NavMesh.AllAreas, Path))
            {
                if (Path.status == NavMeshPathStatus.PathComplete)
                {
                    point = sampled;
                    return true;
                }
                if (Path.status == NavMeshPathStatus.PathPartial && Path.corners.Length > 1)
                {
                    Vector3 lastCorner = Path.corners[Path.corners.Length - 1];
                    if (Vector3.Distance(position, lastCorner) >= 3.5f
                        && !Seen(player, Vector3.Distance(origin, lastCorner), lastCorner))
                    {
                        point = lastCorner;
                        return true;
                    }
                }
            }
        }
        if (hasFallback)
        {
            point = fallback;
            return true;
        }
        point = Vector3.zero;
        return false;
    }

    private static bool Seen(PlayerControllerB player, float distance, Vector3? at = null)
    {
        if (player.gameplayCamera == null || distance > SeenRange)
        {
            return false;
        }
        Vector3 spot = (at ?? position) + Vector3.up * 1.2f;
        Vector3 view = player.gameplayCamera.WorldToViewportPoint(spot);
        if (view.z <= 0f || view.x < -0.05f || view.x > 1.05f || view.y < -0.05f || view.y > 1.05f)
        {
            return false;
        }
        StartOfRound startOfRound = StartOfRound.Instance;
        return startOfRound == null
               || !Physics.Linecast(player.gameplayCamera.transform.position, spot, startOfRound.collidersAndRoomMask, QueryTriggerInteraction.Ignore);
    }

}

