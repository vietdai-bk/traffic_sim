using System.Collections.Generic;
using TrafficSim.Traffic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    public partial class VehicleSpawner
    {
        [Header("Qua xe chờ rẽ")]
        public bool bypassTurningQueues = true;
        [Min(5f)] public float bypassLookAhead = 35f;
        [Range(10f, 35f)] public float bypassSteerAngle = 30f;

        void UpdateTurnQueueBypasses()
        {
            if (!bypassTurningQueues || config.lanesIn < 2) return;
            foreach (var vehicle in Vehicles)
            {
                if (vehicle.route.turn != TurnType.Straight || vehicle.s < vehicle.laneChangeEndS ||
                    vehicle.FrontS >= vehicle.route.junctionStartS || SimTime < vehicle.nextBypassTime) continue;
                vehicle.nextBypassTime = SimTime + 0.75f;
                bool turnQueue = false;
                foreach (var head in Vehicles)
                {
                    if (head == vehicle || head.From != vehicle.From || head.route.turn == TurnType.Straight ||
                        head.route.inLane != vehicle.route.inLane || (head.v > 3.5f && !head.yielding) ||
                        head.s - head.Length * 0.5f > head.route.junctionEndS) continue;
                    float ahead = Vector3.Dot(head.pos - vehicle.pos, vehicle.fwd);
                    if (ahead > 0f && ahead < bypassLookAhead) { turnQueue = true; break; }
                }
                if (!turnQueue) continue;
                foreach (var target in lanes.GetRoutes(vehicle.From, TurnType.Straight))
                {
                    if (Mathf.Abs(target.inLane - vehicle.route.inLane) != 1 ||
                        !BypassRearClear(vehicle, target)) continue;
                    if (TryBuildBypass(vehicle, target)) break;
                }
            }
        }

        bool BypassRearClear(Vehicle vehicle, Route target)
        {
            target.path.Eval(vehicle.s, out var tangent);
            var right = new Vector3(tangent.z, 0f, -tangent.x).normalized;
            var destination = target.path.Eval(vehicle.s, out _);
            foreach (var other in Vehicles)
            {
                if (other == vehicle || Vector3.Dot(vehicle.fwd, other.fwd) < 0.85f) continue;
                var rel = other.pos - destination;
                if (Mathf.Abs(Vector3.Dot(rel, right)) > (vehicle.Width + other.Width) * 0.5f + sideClearance) continue;
                float along = Vector3.Dot(other.pos - vehicle.pos, vehicle.fwd);
                if (along >= 0f) continue;
                float gap = -along - (vehicle.Length + other.Length) * 0.5f;
                float closing = Mathf.Max(0f, other.v - vehicle.v);
                float need = MinGap(other.type) + other.v * 1.5f + closing * closing / (2f * Mathf.Max(0.1f, other.type.comfortDecel));
                if (gap < need) return false;
            }
            return true;
        }

        bool TryBuildBypass(Vehicle vehicle, Route target)
        {
            var previous = vehicle.route;
            float oldS = vehicle.s, oldLat = vehicle.lateral, oldSteer = vehicle.lateralRatio;
            // The incoming portions of all routes are straight and have the same
            // distance coordinate. Bake the old offset into the transition path.
            if (Mathf.Abs(oldSteer) > 0.0001f) return false;
            float wheelHalf = vehicle.type.length * 0.32f;
            float begin = oldS + wheelHalf + 0.1f;
            var start = previous.path.Eval(begin, out var direction);
            var right = new Vector3(direction.z, 0f, -direction.x).normalized;
            start += right * oldLat;
            var targetStart = target.path.Eval(begin, out _);
            float shift = Vector3.Dot(targetStart - start, right);
            float length = Mathf.Max(5f, 1.5f * Mathf.Abs(shift) /
                Mathf.Tan(Mathf.Clamp(bypassSteerAngle, 10f, 35f) * Mathf.Deg2Rad));
            float end = begin + length;
            // A vehicle already near the stop line can finish its lane change in
            // the junction on green. The full body sweep below must still clear
            // the waiting turner and all crossing traffic.
            bool canEnter = vehicle.passedStopLine || vehicle.committed || !controller ||
                controller.GetLight(vehicle.From) == LightState.Green;
            float transitionLimit = canEnter ? target.junctionEndS : previous.junctionStartS;
            if (end + wheelHalf + junctionHardMargin >= transitionLimit) return false;
            var path = new LanePath();
            path.Add(previous.path.Eval(0f, out _) + right * oldLat);
            path.Add(start);
            float mappedStop = target.stopS <= begin ? target.stopS : -1f;
            var distances = new List<float>();
            for (int k = 1; k <= 24; k++) distances.Add(begin + length * k / 24f);
            if (target.stopS > begin && target.stopS < end) distances.Add(target.stopS);
            distances.Sort();
            foreach (float s in distances)
            {
                float t = Mathf.Clamp01((s - begin) / length);
                float blend = t * t * (3f - 2f * t);
                var from = previous.path.Eval(s, out _) + right * oldLat;
                path.Add(Vector3.Lerp(from, target.path.Eval(s, out _), blend));
                if (Mathf.Abs(s - target.stopS) < 1e-4f) mappedStop = path.Length;
            }
            float endS = path.Length;
            float extra = endS - end;
            float distance = 0f;
            for (int k = 1; k < target.path.Points.Count; k++)
            {
                distance += Vector3.Distance(target.path.Points[k - 1], target.path.Points[k]);
                if (distance > end + 1e-4f) path.Add(target.path.Points[k]);
            }
            var candidate = new Route { from = target.from, to = target.to, turn = target.turn,
                inLane = target.inLane, outLane = target.outLane, path = path,
                stopS = mappedStop >= 0f ? mappedStop : target.stopS + extra,
                junctionStartS = target.junctionStartS + extra,
                junctionEndS = target.junctionEndS + extra, turnSpeedLimit = target.turnSpeedLimit };
            for (float s = candidate.stopS; s <= candidate.junctionEndS + 1f; s += 0.5f)
            {
                candidate.junctionPts.Add(path.Eval(s, out var tan));
                candidate.junctionPtS.Add(s);
                candidate.junctionRight.Add(new Vector3(tan.z, 0f, -tan.x).normalized);
            }
            vehicle.route = candidate;
            vehicle.lateral = vehicle.lateralRatio = 0f;
            // Verify safe transition along the actual curved path in discrete steps
            // so an evasive maneuver away from a stopped turner is not rejected as self-collision.
            bool safe = true;
            float totalDist = endS + wheelHalf - oldS;
            float stepCheck = Mathf.Min(2.5f, totalDist);
            for (float d = 0f; d < totalDist && safe; d += stepCheck)
            {
                float nextD = Mathf.Min(totalDist, d + stepCheck);
                vehicle.EvaluatePose(oldS + d, 0f, 0f, out var sp, out var sf, out var sr);
                vehicle.EvaluatePose(oldS + nextD, 0f, 0f, out var ep, out var ef, out _);
                vehicle.EvaluatePose(oldS + (d + nextD) * 0.5f, 0f, 0f, out var mp, out var mf, out _);
                var seg = new VehicleCollision.Motion(sp, sf, sr, vehicle.Length + collisionClearance, vehicle.Width + collisionClearance);
                seg.SetEnd(ep, ef, mp, mf);
                foreach (var other in Vehicles)
                {
                    if (other == vehicle) continue;
                    if (VehicleCollision.Intersects(seg, PreviewBody(other, 0f)) ||
                        VehicleCollision.Intersects(seg, PreviewBody(other, PreviewDistance(other, 2f))))
                    { safe = false; break; }
                }
            }
            // Do not cross a red stop line as a side effect of remapping a route.
            vehicle.EvaluatePose(oldS, 0f, 0f, out var p, out var f, out _);
            safe &= Vector3.Distance(p, vehicle.pos) < 0.002f && Vector3.Dot(f, vehicle.fwd) > 0.9999f;
            if (!safe)
            {
                vehicle.route = previous;
                vehicle.lateral = oldLat;
                vehicle.lateralRatio = oldSteer;
                return false;
            }
            vehicle.laneChangeEndS = endS + wheelHalf;
            vehicle.lateralTarget = vehicle.lateralVel = 0f;
            vehicle.junctionCommitted = false;
            vehicle.junctionDecisionMade = true;
            return true;
        }
    }
}
