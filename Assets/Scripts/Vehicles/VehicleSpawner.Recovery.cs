using System.Collections.Generic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    public partial class VehicleSpawner
    {
        [Header("Gỡ kẹt ngã tư")]
        public bool deadlockRecovery = true;
        [Min(0.5f)] public float deadlockDelay = 0.8f;
        [Min(0.1f)] public float reverseSpeed = 1.2f;
        [Min(0.1f)] public float maxReverseDistance = 6f;
        [Min(1f)] public float recoveryTimeout = 40f;

        Vehicle recoveryWinner;
        float recoveryStarted, recoveryLastProgress, nextRecoveryTime;
        readonly Dictionary<int, float> reverseOrigins = new Dictionary<int, float>();
        readonly HashSet<int> reverseVisited = new HashSet<int>();
        readonly HashSet<int> recoveryHeld = new HashSet<int>();
        readonly Dictionary<int, float> recoveryRetryAfter = new Dictionary<int, float>();
        public int DeadlockRecoveries { get; private set; }

        void ClearRecovery()
        {
            recoveryWinner = null;
            recoveryStarted = recoveryLastProgress = nextRecoveryTime = 0f;
            reverseOrigins.Clear();
            // id xe đánh lại từ 1 sau reset, sót id cũ thì cùng seed mà reset giữa chừng ra kết quả khác.
            reverseVisited.Clear();
            recoveryHeld.Clear();
            recoveryRetryAfter.Clear();
            DeadlockRecoveries = 0;
        }

        void UpdateRecovery()
        {
            if (recoveryWinner)
            {
                var clearing = RecoveryBlocker(recoveryWinner, RecoveryProbe(recoveryWinner));
                if (clearing && clearing.passedStopLine && clearing.v < 0.1f &&
                    !RecoveryBlocker(clearing, Mathf.Max(RecoveryProbe(clearing),
                        clearing.route.junctionEndS + clearing.Length * 0.5f - clearing.s)))
                {
                    // Let a blocker drive out when its forward route is clear.
                    // Reversing it into a rear queue would prolong the lock.
                    recoveryWinner = clearing;
                    recoveryStarted = recoveryLastProgress = SimTime;
                    reverseOrigins.Clear();
                    recoveryHeld.Clear();
                }
            }
            if (recoveryWinner)
            {
                if (deadlockRecovery && Vehicles.Contains(recoveryWinner) &&
                    recoveryWinner.s - recoveryWinner.Length * 0.5f <= recoveryWinner.route.junctionEndS &&
                    SimTime - recoveryStarted < Mathf.Max(1f, recoveryTimeout) &&
                    SimTime - recoveryLastProgress < Mathf.Max(2f, deadlockDelay))
                {
                    PrepareRecoveryHolds();
                    return;
                }
                if (recoveryWinner.s - recoveryWinner.Length * 0.5f <= recoveryWinner.route.junctionEndS)
                    recoveryRetryAfter[recoveryWinner.id] = SimTime + 4f;
                recoveryWinner = null;
                reverseOrigins.Clear();
                recoveryHeld.Clear();
                nextRecoveryTime = SimTime + 0.15f;
            }
            if (!deadlockRecovery || SimTime < nextRecoveryTime) return;
            // Ordinary red-light queues never qualify. A stopped crossing vehicle must
            // actually occupy the candidate's forward corridor before recovery starts.
            foreach (var vehicle in Vehicles)
            {
                if (!vehicle.passedStopLine || vehicle.stuckTime < Mathf.Max(0.5f, deadlockDelay) ||
                    vehicle.v > 0.1f || vehicle.s - vehicle.Length * 0.5f > vehicle.route.junctionEndS) continue;
                if (recoveryRetryAfter.TryGetValue(vehicle.id, out float retry) && SimTime < retry) continue;
                var blocker = RecoveryBlocker(vehicle, RecoveryProbe(vehicle));
                if (!blocker || blocker.v > 0.1f || Vector3.Dot(vehicle.fwd, blocker.fwd) > 0.85f) continue;
                var candidate = vehicle;
                if (blocker.passedStopLine && blocker.stuckTime > 0.5f && HasPriority(blocker, vehicle) &&
                    (!recoveryRetryAfter.TryGetValue(blocker.id, out float blockerRetry) || SimTime >= blockerRetry) &&
                    blocker.s - blocker.Length * 0.5f <= blocker.route.junctionEndS &&
                    RecoveryBlocker(blocker, RecoveryProbe(blocker))) candidate = blocker;
                var yielding = candidate == vehicle ? blocker : vehicle;
                // Choose a direction that can actually make room. Age alone can
                // repeatedly ask a boxed-in bike to reverse while the other car
                // has an entirely clear rear corridor.
                reverseVisited.Clear();
                if (!CanYieldBack(yielding))
                {
                    reverseVisited.Clear();
                    if (!CanYieldBack(candidate))
                    {
                        if (vehicle.stuckTime > Mathf.Max(2f, deadlockDelay * 2.5f))
                            candidate = HasPriority(vehicle, blocker) ? vehicle : blocker;
                        else continue;
                    }
                    else candidate = yielding;
                }
                if (recoveryWinner && !HasPriority(candidate, recoveryWinner)) continue;
                recoveryWinner = candidate;
            }
            if (!recoveryWinner) return;
            recoveryStarted = recoveryLastProgress = SimTime;
            reverseOrigins.Clear();
            DeadlockRecoveries++;
            PrepareRecoveryHolds();
        }

        void PrepareRecoveryHolds()
        {
            recoveryHeld.Clear();
            var blocker = RecoveryBlocker(recoveryWinner, RecoveryProbe(recoveryWinner));
            if (blocker && blocker.v <= 0.1f && !reverseOrigins.ContainsKey(blocker.id))
                reverseOrigins.Add(blocker.id, blocker.s);
            foreach (var vehicle in Vehicles)
            {
                if (vehicle == recoveryWinner || !reverseOrigins.ContainsKey(vehicle.id)) continue;
                // Keep a yielding vehicle from immediately driving back into the same
                // conflict. Release it as soon as its forward path clears the winner.
                if (vehicle == blocker || RecoveryCorridorOccupied(vehicle)) recoveryHeld.Add(vehicle.id);
            }
            // Followers must not chase the yielding chain forward and consume the
            // space it just opened. Extend the hold backwards through nearby queues.
            bool added;
            do
            {
                added = false;
                foreach (var follower in Vehicles)
                {
                    if (follower == recoveryWinner || recoveryHeld.Contains(follower.id)) continue;
                    foreach (var held in Vehicles)
                    {
                        if (!recoveryHeld.Contains(held.id) || !reverseOrigins.ContainsKey(held.id) ||
                            Vector3.Dot(follower.fwd, held.fwd) < 0.85f) continue;
                        var relative = held.pos - follower.pos;
                        float along = Vector3.Dot(relative, follower.fwd);
                        if (along <= 0f || along > (follower.Length + held.Length) * 0.5f + maxReverseDistance + 1f) continue;
                        if (!ForwardPathBlocked(follower, held, 0f)) continue;
                        recoveryHeld.Add(follower.id);
                        if (!reverseOrigins.ContainsKey(follower.id)) reverseOrigins.Add(follower.id, follower.s);
                        added = true;
                        break;
                    }
                }
            } while (added);
            // Keep new conflicting traffic from filling the opening while the
            // yielding chain backs out. Parallel corridors continue normally.
            foreach (var vehicle in Vehicles)
            {
                if (vehicle == recoveryWinner || recoveryHeld.Contains(vehicle.id)) continue;
                // Vehicles already inside must be allowed to leave. Holding them
                // for a distant future crossing recreates the reservation lock.
                if (vehicle.passedStopLine && vehicle.FrontS > vehicle.route.junctionStartS) continue;
                if (RecoveryCorridorOccupied(vehicle)) recoveryHeld.Add(vehicle.id);
            }
        }

        float RecoveryProbe(Vehicle vehicle) =>
            vehicle.stuckTime > deadlockDelay
                ? Mathf.Max(5f, MinGap(vehicle.type) + 2.5f)
                : Mathf.Max(startGap + 0.15f, MinGap(vehicle.type) + 0.25f);

        bool CanYieldBack(Vehicle vehicle)
        {
            if (!reverseVisited.Add(vehicle.id) || vehicle.v > 0.1f ||
                vehicle.s <= vehicle.Length * 0.5f) return false;
            var rear = RecoveryBlocker(vehicle, -Mathf.Min(0.1f, reverseSpeed * maxSubstep));
            if (!rear) return true;
            return Vector3.Dot(vehicle.fwd, rear.fwd) > 0.85f && CanYieldBack(rear);
        }

        bool RecoveryCorridorOccupied(Vehicle yieldingVehicle)
        {
            float remaining = Mathf.Max(0f, recoveryWinner.route.junctionEndS +
                recoveryWinner.Length * 0.5f - recoveryWinner.s);
            var proposed = PreviewBody(yieldingVehicle, Mathf.Max(2f, RecoveryProbe(yieldingVehicle)));
            // This is a spatial reservation, not a simultaneous-motion prediction.
            // Comparing two long sweeps at matching times releases a yielding vehicle
            // before the winner reaches their crossing and recreates the same lock.
            int samples = Mathf.Max(1, Mathf.CeilToInt(remaining / 0.5f));
            for (int i = 0; i <= samples; i++)
            {
                recoveryWinner.EvaluatePose(recoveryWinner.s + remaining * i / samples,
                    recoveryWinner.lateral, recoveryWinner.lateralRatio, out var p, out var f, out var r);
                var reserved = new VehicleCollision.Motion(p, f, r,
                    recoveryWinner.Length + collisionClearance + 0.5f,
                    recoveryWinner.Width + collisionClearance + 0.5f);
                if (VehicleCollision.Intersects(reserved, proposed)) return true;
            }
            return false;
        }

        Vehicle RecoveryBlocker(Vehicle vehicle, float distance)
        {
            var sweep = PreviewBody(vehicle, distance);
            Vehicle nearest = null;
            float best = float.PositiveInfinity;
            foreach (var other in Vehicles)
            {
                if (other == vehicle) continue;
                var body = new VehicleCollision.Motion(other.pos, other.fwd, other.rgt,
                    other.Length + collisionClearance, other.Width + collisionClearance);
                if (!VehicleCollision.Intersects(sweep, body)) continue;
                float d = (other.pos - vehicle.pos).sqrMagnitude;
                if (d < best || (d == best && (!nearest || other.id < nearest.id)))
                { best = d; nearest = other; }
            }
            return nearest;
        }

        PlannedMove RecoveryMove(Vehicle vehicle, float distance)
        {
            return new PlannedMove { s = vehicle.s + distance, lateral = vehicle.lateral,
                ratio = vehicle.lateralRatio, speed = 0f, lateralVel = 0f,
                body = PreviewBody(vehicle, distance) };
        }

        void PlanRecoveryMoves(int count, float h)
        {
            if (!recoveryWinner) return;
            // Only the yielding chain is held. All other vehicles retain their normal
            // proposals, including parallel traffic and vehicles leaving the junction.
            for (int i = 0; i < count; i++)
                if (recoveryHeld.Contains(Vehicles[i].id)) moves[i] = RecoveryMove(Vehicles[i], 0f);
            var blocker = RecoveryBlocker(recoveryWinner, RecoveryProbe(recoveryWinner));
            if (!blocker) return;
            // A moving crossing vehicle can clear normally; do not turn it into a
            // stationary obstacle or attempt to reverse it.
            if (blocker.v > 0.1f && !recoveryHeld.Contains(blocker.id)) return;
            // Do not back into a moving vehicle. Let the controlled stop settle first.
            if (blocker.v > 0.1f || recoveryWinner.v > 0.1f) return;
            reverseVisited.Clear();
            TryPlanReverse(blocker, h);
            // Every member with a clear rear step may back up in this same tick.
            // Reserving old footprints in ResolveMoves still prevents unsafe pushing.
            for (int i = 0; i < count; i++)
                if (Vehicles[i] != recoveryWinner && recoveryHeld.Contains(Vehicles[i].id) &&
                    reverseOrigins.ContainsKey(Vehicles[i].id)) TryPlanReverse(Vehicles[i], h);
        }

        bool TryPlanReverse(Vehicle vehicle, float h)
        {
            if (vehicle == recoveryWinner || vehicle.v > 0.1f || !reverseVisited.Add(vehicle.id)) return false;
            recoveryHeld.Add(vehicle.id);
            moves[Vehicles.IndexOf(vehicle)] = RecoveryMove(vehicle, 0f);
            if (!reverseOrigins.TryGetValue(vehicle.id, out float origin))
                reverseOrigins[vehicle.id] = origin = vehicle.s;
            float remaining = Mathf.Max(0f, maxReverseDistance) - (origin - vehicle.s);
            float distance = Mathf.Min(Mathf.Max(0.1f, reverseSpeed) * h,
                Mathf.Min(remaining, vehicle.s - vehicle.Length * 0.5f));
            if (distance <= 1e-5f) return false;
            var rear = RecoveryBlocker(vehicle, -distance);
            if (rear)
            {
                // Open space from the back of a queue first; never push bodies through
                // each other or move two vehicles against the same reserved footprint.
                if (Vector3.Dot(vehicle.fwd, rear.fwd) < 0.85f) return false;
                return TryPlanReverse(rear, h);
            }
            moves[Vehicles.IndexOf(vehicle)] = RecoveryMove(vehicle, -distance);
            return true;
        }
    }
}
