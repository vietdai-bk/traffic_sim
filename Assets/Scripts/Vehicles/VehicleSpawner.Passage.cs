using System.Collections.Generic;
using TrafficSim.Traffic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    public partial class VehicleSpawner
    {
        const float PassageCellSize = 3f;
        const float PassageSampleStep = 0.75f;

        struct PassageBody
        {
            public Vehicle vehicle;
            public VehicleCollision.Motion body;
            public bool reservation;
            public bool potential;
        }

        readonly List<Vehicle> passageOwners = new List<Vehicle>();
        readonly List<Vehicle> passageRequests = new List<Vehicle>();
        readonly List<Vehicle> passageWaiters = new List<Vehicle>();
        readonly List<PassageBody> passageBodies = new List<PassageBody>();
        readonly Dictionary<long, List<int>> passageGrid = new Dictionary<long, List<int>>();
        readonly List<VehicleCollision.Motion> passageCorridor = new List<VehicleCollision.Motion>();

        static bool SamePassageFlow(Vehicle a, Vehicle b) =>
            a.From == b.From && a.route.to == b.route.to && a.route.turn == b.route.turn &&
            a.route.inLane == b.route.inLane && a.route.outLane == b.route.outLane;

        void UpdateJunctionPassage()
        {
            passageOwners.Clear();
            passageRequests.Clear();
            passageWaiters.Clear();
            passageBodies.Clear();
            foreach (var bucket in passageGrid.Values) bucket.Clear();

            // Current footprints are always obstacles, including red-light traffic
            // and vehicles without admission. Reservations never replace geometry.
            foreach (var vehicle in Vehicles)
            {
                vehicle.junctionWaitS = float.PositiveInfinity;
                if (!vehicle.junctionDecisionMade)
                {
                    vehicle.junctionCommitted = vehicle.passedStopLine && vehicle.FrontS > vehicle.route.junctionStartS;
                    vehicle.junctionDecisionMade = true;
                }
                if (!deadlockRecovery) continue;
                if (vehicle.s - vehicle.Length * 0.5f > vehicle.route.junctionEndS) continue;
                // A stopped approach follower must release an admission it
                // cannot use; otherwise it can reserve its own queue head shut.
                if (vehicle.junctionCommitted && vehicle.s < vehicle.route.junctionStartS &&
                    vehicle.v < 0.1f && vehicle.stuckTime > 0.75f &&
                    SimTime - vehicle.junctionAdmissionTime > 0.75f && vehicle.freeSpace < startGap + 0.05f)
                    vehicle.junctionCommitted = false;
                // A creeping queue can now extend inside the box. Its follower
                // must not keep a full reservation across the waiting head's turn.
                if (vehicle.junctionCommitted && vehicle.v < 0.1f && vehicle.stuckTime > 0.75f &&
                    FindLeader(vehicle, 0f, lookAhead, out _, out _))
                {
                    var head = Vehicles.Find(v => v.id == vehicle.leaderId);
                    if (head && head.From == vehicle.From && head.v < 0.1f &&
                        (!head.junctionCommitted || !SamePassageFlow(vehicle, head)))
                        vehicle.junctionCommitted = false;
                }
                AddPassageBody(vehicle, new VehicleCollision.Motion(vehicle.pos, vehicle.fwd, vehicle.rgt,
                    vehicle.Length + collisionClearance, vehicle.Width + collisionClearance), false);
                if (vehicle.junctionCommitted && vehicle.passedStopLine && vehicle.type.desiredSpeed >= 0.5f)
                    passageOwners.Add(vehicle);
                else if (vehicle.passedStopLine || vehicle.committed || vehicle.rightOnRed || !controller ||
                    controller.GetLight(vehicle.From) == LightState.Green)
                {
                    vehicle.junctionCommitted = false;
                    if (vehicle.route.stopS - vehicle.FrontS <= preStopLook) passageRequests.Add(vehicle);
                }
                if ((!vehicle.junctionCommitted || !vehicle.passedStopLine) &&
                    vehicle.route.stopS - vehicle.FrontS <= Mathf.Max(5f, vehicle.v)) passageWaiters.Add(vehicle);
            }

            // Even a red-light queue needs a usable route when its light changes.
            // Approach creep must not park a body across that route's tail swing.
            foreach (var waiter in passageWaiters)
            {
                BuildPassageCorridor(waiter);
                foreach (var body in passageCorridor) AddPassageBody(waiter, body, false, true);
            }

            // An admitted body keeps its corridor until its tail has left. A
            // blocked owner cannot silently release its path to another movement.
            foreach (var owner in passageOwners) ReservePassage(owner);
            passageRequests.Sort((a, b) =>
            {
                int entered = b.passedStopLine.CompareTo(a.passedStopLine);
                if (entered != 0) return entered;
                // Rẽ trái nhường xe đi thẳng / rẽ phải đang đứng ở vạch. Chỉ đổi thứ tự cấp đường, không bắt
                // rẽ trái chờ khoảng trống: thử chờ trống 3 s thì rẽ trái chờ tới 240 s và chặn cả làn.
                int left = (a.route.turn == TurnType.Left).CompareTo(b.route.turn == TurnType.Left);
                if (!a.passedStopLine && left != 0) return left;
                int arrival = a.stopLineTime.CompareTo(b.stopLineTime);
                return arrival != 0 ? arrival : a.id.CompareTo(b.id);
            });

            foreach (var vehicle in passageRequests)
            {
                if (vehicle == recoveryWinner)
                {
                    vehicle.junctionCommitted = true;
                    ReservePassage(vehicle);
                    continue;
                }
                bool clear = true;
                // A follower must not claim the path needed by a stopped head
                // choosing another movement from the same incoming lane.
                bool hasLeader = FindLeader(vehicle, 0f, lookAhead, out float leaderGap, out _);
                if (hasLeader)
                {
                    var head = Vehicles.Find(v => v.id == vehicle.leaderId);
                    if (head && (!head.junctionCommitted ||
                        !head.passedStopLine || head.v < 0.1f)) clear = false;
                }
                // Hàng chờ dài: phần lớn xe bị xe trước chặn, không cần dựng hành lang của chúng.
                if (clear)
                {
                    BuildPassageCorridor(vehicle);
                    foreach (var body in passageCorridor)
                        if (PassageBodyBlocked(vehicle, body, false)) { clear = false; break; }
                }
                // Do not let a distant queue head reserve an empty junction long
                // before it can use it. It can still approach on green normally.
                bool nearEntry = vehicle.route.stopS - vehicle.FrontS <= Mathf.Max(3f, vehicle.v * 0.75f);
                if (clear && nearEntry && vehicle.type.desiredSpeed >= 0.5f)
                {
                    vehicle.junctionCommitted = true;
                    vehicle.junctionAdmissionTime = SimTime;
                    foreach (var body in passageCorridor) AddPassageBody(vehicle, body, true);
                    continue;
                }
                if (clear) continue;

                // Advance through the usable prefix of the route. A conflict at
                // the far side of the box is not a stop line at its entrance.
                float hold = vehicle.route.junctionEndS + vehicle.Length * 0.5f;
                // Điểm chờ cuối cùng không vượt quá giới hạn do xe trước / vạch dừng (áp dụng bên dưới),
                // nên ngừng dò khi mọi điểm bị chặn xa hơn cũng cho cùng kết quả.
                float limit = hold;
                if (hasLeader) limit = Mathf.Min(limit, vehicle.s + Mathf.Max(0f, leaderGap - MinGap(vehicle.type)));
                if (!vehicle.passedStopLine) limit = Mathf.Min(limit, vehicle.route.stopS - vehicle.Length * 0.5f);
                for (float distance = vehicle.s; distance <= hold + PassageSampleStep &&
                    distance - PassageSampleStep - junctionHardMargin < limit; distance += PassageSampleStep)
                {
                    var body = PassagePose(vehicle, Mathf.Min(distance, hold));
                    if (!PassageBodyBlocked(vehicle, body, false) &&
                        !PassageBodyBlocked(vehicle, body, true)) continue;
                    hold = Mathf.Max(vehicle.s, distance - PassageSampleStep - junctionHardMargin);
                    break;
                }
                if (hasLeader)
                    hold = Mathf.Min(hold, vehicle.s + Mathf.Max(0f, leaderGap - MinGap(vehicle.type)));
                // Không chặn ngã tư: chưa được cấp đường đi hết thì đứng ở vạch, không nhích vào lòng ngã tư
                // (xe từ nhiều hướng cùng nhích vào sẽ chắn lối ra của nhau và kẹt cứng).
                if (!vehicle.passedStopLine)
                    hold = Mathf.Max(vehicle.s, Mathf.Min(hold, vehicle.route.stopS - vehicle.Length * 0.5f));
                // The entire approach to the holding pose stays outside waiting
                // movements too, so an intermediate stop cannot obstruct an exit.
                vehicle.junctionWaitS = hold;
                // Later requests see this partial movement too; otherwise a new
                // admission could claim the space the creeping vehicle is using.
                if (hold > vehicle.s + startGap)
                {
                    BuildPassageCorridor(vehicle, hold);
                    foreach (var body in passageCorridor) AddPassageBody(vehicle, body, true);
                }
            }
        }

        VehicleCollision.Motion PassagePose(Vehicle vehicle, float distance)
        {
            vehicle.EvaluatePose(distance, vehicle.lateral, vehicle.lateralRatio,
                out var position, out var forward, out var right);
            return new VehicleCollision.Motion(position, forward, right,
                vehicle.Length + collisionClearance + 0.2f,
                vehicle.Width + collisionClearance + 0.2f);
        }

        void ReservePassage(Vehicle vehicle)
        {
            BuildPassageCorridor(vehicle);
            foreach (var body in passageCorridor) AddPassageBody(vehicle, body, true);
        }

        void BuildPassageCorridor(Vehicle vehicle, float limit = float.PositiveInfinity)
        {
            passageCorridor.Clear();
            // Xe đứng chờ đèn đỏ dựng lại đúng hành lang cũ mỗi bước (~150 µs/xe), nên dùng lại khi tư thế không đổi.
            // shortcut: khóa không gồm collisionClearance / junctionHardMargin, đổi hai tham số này lúc đang chạy thì cache cũ còn tới khi xe nhúc nhích.
            var key = new Vector4(vehicle.s, vehicle.lateral, vehicle.lateralRatio, limit);
            // Equals so sánh chính xác (== của Vector4 có sai số), NaN ban đầu không bao giờ khớp.
            if (vehicle.corridorRoute == vehicle.route && vehicle.corridorKey.Equals(key))
            {
                passageCorridor.AddRange(vehicle.corridorCache);
                return;
            }
            float start = Mathf.Max(vehicle.s, vehicle.route.stopS - vehicle.Length * 0.5f);
            float end = Mathf.Min(limit, vehicle.route.junctionEndS + vehicle.Length * 0.5f + junctionHardMargin);
            for (float s = start; s < end; s += PassageSampleStep)
            {
                float next = Mathf.Min(end, s + PassageSampleStep);
                vehicle.EvaluatePose(s, vehicle.lateral, vehicle.lateralRatio, out var p, out var f, out var r);
                vehicle.EvaluatePose(next, vehicle.lateral, vehicle.lateralRatio, out var ep, out var ef, out _);
                vehicle.EvaluatePose((s + next) * 0.5f, vehicle.lateral, vehicle.lateralRatio,
                    out var mp, out var mf, out _);
                var segment = new VehicleCollision.Motion(p, f, r,
                    vehicle.Length + collisionClearance, vehicle.Width + collisionClearance);
                segment.SetEnd(ep, ef, mp, mf);
                // A stationary envelope covers every time in this segment. Two
                // route sweeps compared at matching times would miss conflicts
                // reached at different times and create unsafe holding points.
                var delta = ep - p;
                float padding = segment.padding * 2f + 0.2f;
                passageCorridor.Add(new VehicleCollision.Motion((p + ep) * 0.5f, f, r,
                    vehicle.Length + collisionClearance + Mathf.Abs(Vector3.Dot(delta, f)) + padding,
                    vehicle.Width + collisionClearance + Mathf.Abs(Vector3.Dot(delta, r)) + padding));
            }
            vehicle.corridorKey = key;
            vehicle.corridorRoute = vehicle.route;
            vehicle.corridorCache.Clear();
            vehicle.corridorCache.AddRange(passageCorridor);
        }

        static long PassageCell(int x, int z) => ((long)x << 32) ^ (uint)z;

        static void PassageCells(VehicleCollision.Motion body, out int loX, out int hiX, out int loZ, out int hiZ)
        {
            float x = Mathf.Abs(body.forward.x) * body.halfLength + Mathf.Abs(body.right.x) * body.halfWidth;
            float z = Mathf.Abs(body.forward.z) * body.halfLength + Mathf.Abs(body.right.z) * body.halfWidth;
            loX = Mathf.FloorToInt((body.position.x - x) / PassageCellSize);
            hiX = Mathf.FloorToInt((body.position.x + x) / PassageCellSize);
            loZ = Mathf.FloorToInt((body.position.z - z) / PassageCellSize);
            hiZ = Mathf.FloorToInt((body.position.z + z) / PassageCellSize);
        }

        void AddPassageBody(Vehicle vehicle, VehicleCollision.Motion body, bool reservation, bool potential = false)
        {
            int index = passageBodies.Count;
            passageBodies.Add(new PassageBody { vehicle = vehicle, body = body,
                reservation = reservation, potential = potential });
            PassageCells(body, out int loX, out int hiX, out int loZ, out int hiZ);
            for (int x = loX; x <= hiX; x++)
            for (int z = loZ; z <= hiZ; z++)
            {
                long cell = PassageCell(x, z);
                if (!passageGrid.TryGetValue(cell, out var bucket))
                    passageGrid[cell] = bucket = new List<int>();
                bucket.Add(index);
            }
        }

        bool PassageBodyBlocked(Vehicle vehicle, VehicleCollision.Motion body, bool reservationsOnly)
        {
            PassageCells(body, out int loX, out int hiX, out int loZ, out int hiZ);
            for (int x = loX; x <= hiX; x++)
            for (int z = loZ; z <= hiZ; z++)
            {
                if (!passageGrid.TryGetValue(PassageCell(x, z), out var bucket)) continue;
                foreach (int index in bucket)
                {
                    var other = passageBodies[index];
                    if (other.vehicle == vehicle || (reservationsOnly && !other.reservation && !other.potential) ||
                        (!reservationsOnly && other.potential) ||
                        SamePassageFlow(vehicle, other.vehicle)) continue;
                    if (other.potential && other.vehicle.From == vehicle.From) continue;
                    if (other.potential && vehicle.passedStopLine) continue;
                    if (other.reservation && !other.vehicle.passedStopLine && vehicle.passedStopLine) continue;
                    // A leader already on the shared exit can clear ahead of a
                    // turning follower; the rear vehicle cannot reserve it shut.
                    if (other.reservation && vehicle.route.to == other.vehicle.route.to &&
                        vehicle.route.outLane == other.vehicle.route.outLane &&
                        Vector3.Dot(vehicle.fwd, LaneManager.Dir(vehicle.route.to)) > 0.95f &&
                        Vector3.Dot(vehicle.pos - other.vehicle.pos, vehicle.fwd) > 0f) continue;
                    // Parallel traffic on the same approach is handled by car
                    // following and swept step collisions. Inflated future boxes
                    // must not make side-by-side queue heads wait for each other.
                    if (!other.reservation && other.vehicle.From == vehicle.From &&
                        Vector3.Dot(vehicle.fwd, other.vehicle.fwd) > 0.85f) continue;
                    if (VehicleCollision.Intersects(body, other.body)) return true;
                }
            }
            return false;
        }
    }
}
