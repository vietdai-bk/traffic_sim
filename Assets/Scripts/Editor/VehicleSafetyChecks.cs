using System;
using System.Collections.Generic;
using TrafficSim.Traffic;
using TrafficSim.Vehicles;
using UnityEditor;
using UnityEngine;

namespace TrafficSim.EditorTools
{
    /// <summary>Repeatable collision regression checks; runs the actual scene simulation without rendering each tick.</summary>
    public static class VehicleSafetyChecks
    {
        static VehicleCollision.Motion Body(float x, float z, float yaw, float length = 4f, float width = 2f)
        {
            var rotation = Quaternion.Euler(0f, yaw, 0f);
            return new VehicleCollision.Motion(new Vector3(x, 0f, z), rotation * Vector3.forward,
                rotation * Vector3.right, length, width);
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        [MenuItem("TrafficSim/Check Vehicle Collision Geometry")]
        public static void CheckGeometry()
        {
            var a = Body(0f, -8f, 0f);
            a.SetEnd(new Vector3(0f, 0f, 8f), Vector3.forward, Vector3.zero, Vector3.forward);
            Require(VehicleCollision.Intersects(a, Body(0f, 0f, 90f)), "Missed tunnelling through a stationary vehicle.");
            var b = Body(-8f, 0f, 90f);
            b.SetEnd(new Vector3(8f, 0f, 0f), Vector3.right, Vector3.zero, Vector3.right);
            Require(VehicleCollision.Intersects(a, b), "Missed simultaneous crossing between endpoints.");
            Require(!VehicleCollision.Intersects(a, Body(4f, 0f, 0f)), "Blocked a separate parallel lane.");
            Require(VehicleCollision.Intersects(Body(0f, 0f, 0f), Body(1.9f, 0f, 0f)), "Missed side overlap.");
            Require(!VehicleCollision.Intersects(Body(0f, 0f, 0f), Body(2.1f, 0f, 0f)), "Separated bodies overlap.");
            var truck = Body(0f, 0f, 0f, 11f, 2.8f);
            truck.SetEnd(Vector3.zero, Vector3.right, Vector3.zero, Quaternion.Euler(0f, 45f, 0f) * Vector3.forward);
            Require(VehicleCollision.Intersects(truck, Body(4f, 0f, 0f, 1.9f, 0.8f)), "Missed a long vehicle's rotating tail.");
            var bike = Body(0f, 0f, 0f, 1.9f, 0.8f);
            bike.SetEnd(new Vector3(2f, 0f, 0.2f), Vector3.forward, new Vector3(1f, 0f, 0.1f), Vector3.forward);
            Require(VehicleCollision.Intersects(bike, Body(1.5f, 0f, 0f)), "Missed a filtering side impact.");
            // A close vehicle turning away must be able to escape, despite a coarse rotation envelope.
            var away = Body(0f, 0f, 0f);
            var endForward = Quaternion.Euler(0f, -1f, 0f) * Vector3.forward;
            var midForward = Quaternion.Euler(0f, -0.5f, 0f) * Vector3.forward;
            away.SetEnd(new Vector3(-0.1f, 0f, 0.1f), endForward, new Vector3(-0.05f, 0f, 0.05f), midForward);
            Require(!VehicleCollision.Intersects(away, Body(2.02f, 0f, 0f)), "Rotation envelope trapped a vehicle moving away.");
            var tinyTurn = Body(0f, 0f, 0f, 11f, 2.8f);
            var tinyEnd = Quaternion.Euler(0f, 0.01f, 0f) * Vector3.forward;
            var tinyMid = Quaternion.Euler(0f, 0.005f, 0f) * Vector3.forward;
            tinyTurn.SetEnd(Vector3.zero, tinyEnd, Vector3.zero, tinyMid);
            Require(tinyTurn.padding > 0.0005f, "Tiny steering angle lost a long vehicle's tail swing.");
            Require(VehicleCollision.Intersects(tinyTurn, Body(1.8003f, 5.4f, 0f, 0.1f, 0.8f)), "Missed contact during a tiny bus turn.");
            Debug.Log("[VehicleSafetyChecks] 10 geometry checks passed.");
        }

        public static string CheckTraffic(int seed = 7, float seconds = 300f, float rate = 0.25f, float step = 0.05f,
            string checkpointPath = null)
        {
            Require(EditorApplication.isPlaying, "Run traffic checks in Play Mode.");
            Require(seconds > 0f && step > 0f, "Duration and step must be positive.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            Require(spawner && spawner.controller, "No traffic simulation in the active scene.");
            var controller = spawner.controller;
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            var oldMode = controller.mode;
            float[] rates = { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            int overlapSamples = 0;
            var pairs = new HashSet<string>();
            var examples = new List<string>();
            var emptyGreens = new List<string>();
            int interiorStopSamples = 0;
            int admittedStopSamples = 0;
            float longestInteriorStop = 0f;
            var interiorStopped = new HashSet<int>();
            var interiorStops = new List<string>();
            var readyStopped = new Dictionary<int, float>();
            var readyStoppedExamples = new List<string>();
            var reportedReadyStops = new HashSet<int>();
            var queuedAtGreenStart = new bool[4];
            var crossingsThisGreen = new int[4];
            int servicedApproachGreens = 0;
            Action<Vehicle> crossed = vehicle =>
            {
                if (controller.GetLight(vehicle.From) == LightState.Green) crossingsThisGreen[(int)vehicle.From]++;
            };
            Action<Phase, Phase> phaseChanged = (previous, next) =>
            {
                if (TrafficLightController.IsGreen(previous))
                {
                    foreach (Approach approach in Enum.GetValues(typeof(Approach)))
                    {
                        int index = (int)approach;
                        if (!queuedAtGreenStart[index]) continue;
                        if (crossingsThisGreen[index] == 0) emptyGreens.Add($"{spawner.SimTime:F1}s {previous} {approach}");
                        else servicedApproachGreens++;
                    }
                }
                Array.Clear(queuedAtGreenStart, 0, 4);
                Array.Clear(crossingsThisGreen, 0, 4);
                if (!TrafficLightController.IsGreen(next)) return;
                bool ns = next == Phase.NS_GREEN;
                foreach (var vehicle in spawner.Vehicles)
                    if (!vehicle.passedStopLine && vehicle.From.IsNS() == ns && vehicle.route.stopS - vehicle.FrontS < 20f)
                        queuedAtGreenStart[(int)vehicle.From] = true;
            };
            try
            {
                spawner.autoTick = controller.autoTick = false;
                controller.SetMode(ControlMode.Auto);
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, rate);
                spawner.ResetSim(seed);
                controller.ResetController();
                spawner.OnVehicleCrossedStopLine += crossed;
                controller.OnPhaseChanged += phaseChanged;
                int ticks = Mathf.CeilToInt(seconds / step);
                for (int tick = 0; tick < ticks; tick++)
                {
                    if (checkpointPath != null && System.IO.File.Exists(checkpointPath + ".cancel"))
                        throw new OperationCanceledException("Traffic check cancelled; live vehicles retained for diagnosis.");
                    float dt = Mathf.Min(step, seconds - tick * step);
                    controller.Tick(dt);
                    spawner.Tick(dt);
                    var vehicles = spawner.Vehicles;
                    foreach (var vehicle in vehicles)
                    {
                        bool ready = vehicle.v < 0.1f && vehicle.freeSpace > spawner.startGap + 0.2f &&
                            (vehicle.passedStopLine || controller.GetLight(vehicle.From) == LightState.Green);
                        readyStopped.TryGetValue(vehicle.id, out float stationary);
                        stationary = ready ? stationary + dt : 0f;
                        readyStopped[vehicle.id] = stationary;
                        if (stationary > 2f && reportedReadyStops.Add(vehicle.id) && readyStoppedExamples.Count < 10)
                            readyStoppedExamples.Add($"{spawner.SimTime:F2}s {vehicle.name} free={vehicle.freeSpace:F2} leader={vehicle.leaderId}");
                        if (vehicle.InJunction) longestInteriorStop = Mathf.Max(longestInteriorStop, vehicle.stuckTime);
                        if (vehicle.passedStopLine && vehicle.v < 0.05f && vehicle.s < vehicle.route.junctionEndS)
                            admittedStopSamples++;
                        if (!vehicle.passedStopLine || vehicle.v >= 0.05f ||
                            vehicle.s <= vehicle.route.junctionStartS + 1f || vehicle.s >= vehicle.route.junctionEndS - 1f) continue;
                        interiorStopSamples++;
                        if (interiorStopped.Add(vehicle.id) && interiorStops.Count < 10)
                            interiorStops.Add($"{spawner.SimTime:F2}s {vehicle.name} free={vehicle.freeSpace:F2} leader={vehicle.leaderId} yielding={vehicle.yielding}");
                    }
                    for (int i = 0; i < vehicles.Count; i++)
                    for (int j = i + 1; j < vehicles.Count; j++)
                    {
                        var a = vehicles[i]; var b = vehicles[j];
                        // Independent four-axis body overlap test, with a 1 mm numeric tolerance.
                        if (!Overlap(a, b)) continue;
                        overlapSamples++;
                        if (pairs.Add(a.id + ":" + b.id) && examples.Count < 8)
                            examples.Add($"{spawner.SimTime:F2}s {a.name} / {b.name}");
                    }
                    if (checkpointPath != null && tick % Mathf.Max(1, Mathf.CeilToInt(30f / step)) == 0)
                        System.IO.File.WriteAllText(checkpointPath, Newtonsoft.Json.JsonConvert.SerializeObject(new {
                            time = spawner.SimTime, spawned = spawner.TotalSpawned, active = vehicles.Count,
                            exited = spawner.TotalSpawned - vehicles.Count, overlapSamples, longestInteriorStop,
                            emptyGreens, readyStoppedExamples }));
                }
                return Newtonsoft.Json.JsonConvert.SerializeObject(new { seed, seconds, rate, step,
                    spawned = spawner.TotalSpawned, active = spawner.Vehicles.Count,
                    exited = spawner.TotalSpawned - spawner.Vehicles.Count,
                    safetyStops = spawner.SafetyStops, recoveries = spawner.DeadlockRecoveries,
                    overlapSamples, uniquePairs = pairs.Count, examples,
                    servicedApproachGreens, emptyGreens, longestInteriorStop,
                    admittedStopSamples, interiorStopSamples, interiorStops, readyStoppedExamples });
            }
            finally
            {
                spawner.OnVehicleCrossedStopLine -= crossed;
                controller.OnPhaseChanged -= phaseChanged;
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, rates[(int)approach]);
                controller.SetMode(oldMode);
                spawner.autoTick = oldAuto;
                controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckGreenQueue()
        {
            Require(EditorApplication.isPlaying, "Run queue checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            var oldMode = controller.mode;
            var oldInitial = controller.initialPhase;
            int crossed = 0;
            var heads = new List<Vehicle>();
            Action<Vehicle> onCross = vehicle => crossed++;
            try
            {
                spawner.autoTick = controller.autoTick = false;
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, 0f);
                spawner.ResetSim(0);
                controller.initialPhase = Phase.NS_GREEN;
                controller.SetMode(ControlMode.External);
                controller.ResetController();
                foreach (var approach in new[] { Approach.N, Approach.S })
                for (int i = 0; i < 4; i++)
                {
                    var vehicle = new GameObject($"GreenQueue_{approach}_{i}").AddComponent<Vehicle>();
                    vehicle.id = 10000 + (int)approach * 4 + i;
                    vehicle.type = new VehicleType();
                    vehicle.route = spawner.lanes.GetRoutes(approach, TurnType.Straight)[0];
                    vehicle.s = vehicle.route.stopS - vehicle.Length * 0.5f - 1f - i * 8f;
                    vehicle.reactionTime = spawner.startReaction.y;
                    vehicle.ApplyTransform();
                    spawner.Vehicles.Add(vehicle);
                    if (i == 0) heads.Add(vehicle);
                }
                spawner.OnVehicleCrossedStopLine += onCross;
                for (int tick = 0; tick < 400; tick++)
                {
                    controller.Tick(0.05f);
                    spawner.Tick(0.05f);
                    if (tick == 0)
                        foreach (var head in heads) Require(head.v > 0f, "A clear queue head did not start on the first green tick.");
                    for (int i = 0; i < spawner.Vehicles.Count; i++)
                    for (int j = i + 1; j < spawner.Vehicles.Count; j++)
                        Require(!Overlap(spawner.Vehicles[i], spawner.Vehicles[j]), "Green queue discharge caused a collision.");
                }
                Require(crossed == 8, $"Only {crossed}/8 queued cars crossed during 20 seconds of green.");
                return "Both queue heads started on the first green tick; 8/8 cars crossed; no body overlap.";
            }
            finally
            {
                spawner.OnVehicleCrossedStopLine -= onCross;
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, rates[(int)approach]);
                controller.initialPhase = oldInitial;
                controller.SetMode(oldMode);
                spawner.ResetSim(spawner.seed);
                controller.ResetController();
                spawner.autoTick = oldAuto;
                controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckParallelMovement()
        {
            Require(EditorApplication.isPlaying, "Run parallel checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            try
            {
                spawner.autoTick = controller.autoTick = false;
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, 0f);
                spawner.ResetSim(0);
                controller.ResetController();
                var routes = spawner.lanes.GetRoutes(Approach.N, TurnType.Straight);
                Require(routes.Count >= 2, "Parallel regression needs two incoming lanes.");
                var me = new GameObject("ParallelFollower").AddComponent<Vehicle>();
                var other = new GameObject("ParallelNeighbour").AddComponent<Vehicle>();
                me.type = other.type = new VehicleType { length = 1.9022f, width = 0.8f, minGap = 0.7f, desiredSpeed = 11.5f, maxAccel = 2.5f };
                me.id = 10000; other.id = 10001;
                me.route = routes[1]; other.route = routes[0];
                me.s = me.route.junctionStartS + 2f;
                other.s = me.s + 0.5f;
                me.lateral = -0.835f; other.lateral = 1.609f;
                me.lateralRatio = 0.0188f; other.lateralRatio = 0.1094f;
                me.v = 2f; other.v = 4.5f;
                me.passedStopLine = other.passedStopLine = true;
                me.stopLineTime = other.stopLineTime = 0f;
                me.ApplyTransform(); other.ApplyTransform();
                spawner.Vehicles.Add(me); spawner.Vehicles.Add(other);
                Require(!Overlap(me, other), "Invalid parallel fixture: bodies overlap.");
                spawner.Tick(0.05f);
                Require(me.accel > 0f && me.v > 2f, "A clear adjacent neighbour incorrectly stopped the through vehicle.");
                Require(!Overlap(me, other), "Parallel movement caused overlap.");
                return "Adjacent tilted bikes keep moving through the junction without false leader braking.";
            }
            finally
            {
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, rates[(int)approach]);
                spawner.ResetSim(spawner.seed);
                controller.ResetController();
                spawner.autoTick = oldAuto;
                controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckGreenMovements()
        {
            Require(EditorApplication.isPlaying, "Run movement checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            var oldMode = controller.mode;
            var oldInitial = controller.initialPhase;
            int passed = 0;
            try
            {
                spawner.autoTick = controller.autoTick = false;
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, 0f);
                controller.initialPhase = Phase.NS_GREEN;
                controller.SetMode(ControlMode.Auto);
                foreach (var approach in new[] { Approach.N, Approach.S })
                foreach (TurnType turn in Enum.GetValues(typeof(TurnType)))
                foreach (bool lateGreen in new[] { false, true })
                {
                    spawner.ResetSim(0);
                    controller.ResetController();
                    if (lateGreen) controller.Tick(controller.greenTime - 0.1f);
                    var me = new GameObject("GreenMovement").AddComponent<Vehicle>();
                    var other = new GameObject("FutureCrossing").AddComponent<Vehicle>();
                    me.id = 10000; other.id = 9999;
                    me.type = other.type = new VehicleType();
                    me.route = spawner.lanes.GetRoutes(approach, turn)[0];
                    other.route = spawner.lanes.GetRoutes(LaneManager.Opposite(approach),
                        turn == TurnType.Left ? TurnType.Straight : TurnType.Left)[0];
                    me.s = me.route.stopS - me.Length * 0.5f - 0.5f;
                    me.reactionTime = 10f; // Green must ignore the former artificial reaction delay.
                    other.s = other.route.junctionStartS + 2f;
                    other.v = 3f;
                    other.passedStopLine = true;
                    other.stopLineTime = 0f;
                    me.ApplyTransform(); other.ApplyTransform();
                    spawner.Vehicles.Add(me); spawner.Vehicles.Add(other);
                    Require(!Overlap(me, other), "Invalid green movement fixture.");
                    spawner.Tick(0.05f);
                    Require(me.v > 0f && me.accel > 0f,
                        $"{approach} {turn} did not start on green with a clear approach (late={lateGreen}).");
                    Require(!Overlap(me, other), "Green movement caused overlap.");
                    for (int tick = 0; tick < 80; tick++)
                    {
                        spawner.Tick(0.05f);
                        Require(!Overlap(me, other), "Green queue clearance caused overlap.");
                    }
                    Require(me.s - me.Length * 0.5f > me.route.stopS,
                        $"{approach} {turn} started but did not clear the stop line for its followers.");
                    passed++;
                }
                return $"{passed}/12 movements started immediately and cleared the stop line for following traffic.";
            }
            finally
            {
                foreach (Approach approach in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(approach, rates[(int)approach]);
                controller.initialPhase = oldInitial;
                controller.SetMode(oldMode);
                spawner.ResetSim(spawner.seed);
                controller.ResetController();
                spawner.autoTick = oldAuto;
                controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckDeadlockRecovery()
        {
            Require(EditorApplication.isPlaying, "Run recovery checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            bool oldRecovery = spawner.deadlockRecovery;
            var results = new List<string>();
            try
            {
                spawner.autoTick = controller.autoTick = false;
                spawner.deadlockRecovery = true;
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
                for (int scenario = 0; scenario < 3; scenario++)
                {
                    spawner.ResetSim(0);
                    var carPath = new LanePath();
                    carPath.Add(new Vector3(0f, 0f, -20f)); carPath.Add(new Vector3(0f, 0f, 40f));
                    var bikePath = new LanePath();
                    var bikeDirection = new Vector3(0.67f, 0f, -0.74f).normalized;
                    var bikePosition = new Vector3(-0.925f, 0f, 0f);
                    bikePath.Add(bikePosition - bikeDirection * 20f); bikePath.Add(bikePosition + bikeDirection * 40f);
                    var carRoute = new Route { from = Approach.S, path = carPath, stopS = 5f,
                        junctionStartS = 10f, junctionEndS = 30f, turnSpeedLimit = 8f };
                    var bikeRoute = new Route { from = Approach.W, path = bikePath, stopS = 5f,
                        junctionStartS = 10f, junctionEndS = 30f, turnSpeedLimit = 8f };
                    var car = RecoveryVehicle(spawner, 10001, carRoute, new VehicleType(), 16.7f, 0f);
                    var bikeType = new VehicleType { kind = VehicleKind.Motorbike, length = 1.9f, width = 0.75f,
                        minGap = 0.7f, maxAccel = 2.5f };
                    var bike = RecoveryVehicle(spawner, 10002, bikeRoute, bikeType, 20f, 1f);
                    var parallelPath = new LanePath();
                    parallelPath.Add(new Vector3(12f, 0f, -20f)); parallelPath.Add(new Vector3(12f, 0f, 200f));
                    var parallelRoute = new Route { from = Approach.S, path = parallelPath, stopS = 5f,
                        junctionStartS = 10f, junctionEndS = 30f, turnSpeedLimit = 1f };
                    var parallel = RecoveryVehicle(spawner, 10005, parallelRoute,
                        new VehicleType { desiredSpeed = 1f }, 16.7f, 3f);
                    Vehicle follower = null;
                    if (scenario == 1) follower = RecoveryVehicle(spawner, 10003, bikeRoute, bikeType, 17.925f, 2f);
                    if (scenario == 2)
                    {
                        // A perpendicular stationary body leaves no usable reverse step.
                        var wallPath = new LanePath();
                        var wallPosition = bikePosition - bikeDirection * 2.04f;
                        wallPath.Add(wallPosition - Vector3.forward * 20f); wallPath.Add(wallPosition + Vector3.forward * 40f);
                        var wallRoute = new Route { from = Approach.S, path = wallPath, stopS = 5f,
                            junctionStartS = 10f, junctionEndS = 30f, turnSpeedLimit = 8f };
                        RecoveryVehicle(spawner, 10004, wallRoute, new VehicleType { width = 0.8f,
                            desiredSpeed = 0.0001f, maxAccel = 0.0001f }, 20f, 2f);
                    }
                    bool reversed = false, followerReversed = false, parallelMovedDuringReverse = false;
                    float firstReverseTime = float.PositiveInfinity;
                    float bikeStart = bike.s;
                    int ticks = Mathf.CeilToInt((scenario == 2 ? 10f : 35f) / 0.05f);
                    for (int tick = 0; tick < ticks; tick++)
                    {
                        float previousParallelS = parallel.s;
                        spawner.Tick(0.05f);
                        reversed |= bike.reversing;
                        if (bike.reversing && float.IsPositiveInfinity(firstReverseTime)) firstReverseTime = spawner.SimTime;
                        followerReversed |= follower && follower.reversing;
                        if (bike.reversing || (follower && follower.reversing))
                        {
                            Require(parallel.s > previousParallelS + 0.0001f,
                                "Unrelated parallel traffic froze while another vehicle reversed.");
                            parallelMovedDuringReverse = true;
                        }
                        foreach (var a in spawner.Vehicles)
                        foreach (var b in spawner.Vehicles)
                            if (a.id < b.id) Require(!Overlap(a, b), "Recovery caused a body overlap.");
                        Require(bikeStart - bike.s <= spawner.maxReverseDistance + 0.001f, "Reverse exceeded its distance limit.");
                        if (car.s - car.Length * 0.5f > car.route.junctionEndS) break;
                    }
                    Require(spawner.DeadlockRecoveries > 0, "Crossing deadlock was not detected: scenario " + scenario);
                    if (scenario == 2)
                    {
                        Require(bikeStart - bike.s < 0.1f, "Bike backed into the occupied rear corridor.");
                        results.Add("Occupied rear corridor: safe stop, no overlap");
                    }
                    else
                    {
                        Require(reversed, "Blocking bike never reversed.");
                        Require(firstReverseTime <= spawner.deadlockDelay + 1f, "Pair recovery reacted too slowly.");
                        Require(parallelMovedDuringReverse, "No concurrent forward/reverse movement was checked.");
                        Require(car.s - car.Length * 0.5f > car.route.junctionEndS, "Priority car never cleared the junction.");
                        if (follower) Require(followerReversed, "Rear queue did not make room first.");
                        float releasedS = bike.s;
                        for (int tick = 0; tick < 80; tick++)
                        {
                            spawner.Tick(0.05f);
                            for (int i = 0; i < spawner.Vehicles.Count; i++)
                            for (int j = i + 1; j < spawner.Vehicles.Count; j++)
                                Require(!Overlap(spawner.Vehicles[i], spawner.Vehicles[j]), "Released traffic overlapped.");
                        }
                        Require(bike.s > releasedS + 0.5f, "Yielding bike did not resume after the priority car cleared.");
                        results.Add((scenario == 0 ? "Car/bike" : "Rear queue") +
                            $": first reverse {firstReverseTime:F2}s, cleared and resumed");
                    }
                }
                return string.Join("; ", results) + "; unrelated traffic kept moving; yielding bikes resumed";
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                spawner.deadlockRecovery = oldRecovery;
                spawner.ResetSim(spawner.seed);
                controller.ResetController();
                spawner.autoTick = oldAuto;
                controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckTurnQueueBypass()
        {
            Require(EditorApplication.isPlaying, "Run bypass checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            var oldInitial = controller.initialPhase;
            var oldMode = controller.mode;
            var results = new List<string>();
            try
            {
                spawner.autoTick = controller.autoTick = false;
                controller.initialPhase = Phase.NS_GREEN;
                controller.SetMode(ControlMode.External);
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
                for (int scenario = 0; scenario < 7; scenario++)
                {
                    controller.initialPhase = scenario == 4 ? Phase.EW_GREEN : Phase.NS_GREEN;
                    spawner.ResetSim(0); controller.ResetController();
                    var turn = scenario == 1 || scenario == 6 ? TurnType.Right : TurnType.Left;
                    var headRoute = spawner.lanes.GetRoutes(Approach.S, turn)[0];
                    int originalLane = headRoute.inLane;
                    var throughRoute = spawner.lanes.GetRoutes(Approach.S, TurnType.Straight)
                        .Find(route => route.inLane == originalLane);
                    var adjacent = spawner.lanes.GetRoutes(Approach.S, TurnType.Straight)
                        .Find(route => route.inLane != originalLane);
                    Require(adjacent != null, "Bypass fixture requires a second incoming lane.");
                    var head = RecoveryVehicle(spawner, 12001, headRoute,
                        new VehicleType { desiredSpeed = 0.001f, maxAccel = 0.001f },
                        headRoute.junctionStartS + (scenario >= 5 ? 3f : -4.55f), 0f);
                    var follower = RecoveryVehicle(spawner, 12002, throughRoute, new VehicleType(),
                        scenario >= 5 ? throughRoute.stopS - 2.5f : head.s - 18f, 1f);
                    follower.passedStopLine = false;
                    var initialPosition = follower.pos;
                    if (scenario == 2)
                        RecoveryVehicle(spawner, 12003, adjacent,
                            new VehicleType { desiredSpeed = 0.001f, maxAccel = 0.001f }, follower.s + 6f, 0f);
                    if (scenario == 3)
                    {
                        var rear = RecoveryVehicle(spawner, 12003, adjacent, new VehicleType(), follower.s - 12f, 0f);
                        rear.v = 12f; rear.passedStopLine = false;
                    }
                    spawner.Tick(0.05f);
                    Require(Vector3.Distance(initialPosition, follower.pos) < 0.1f,
                        "Changing routes teleported a vehicle sideways.");
                    if (scenario == 2 || scenario == 3)
                    {
                        Require(follower.route.inLane == originalLane,
                            "Bypass entered an occupied lane or cut off a fast rear vehicle.");
                        results.Add(scenario == 2 ? "Occupied adjacent lane rejected" : "Fast rear vehicle respected");
                        continue;
                    }
                    Require(follower.route.inLane != originalLane, "Through vehicle did not choose the clear adjacent lane.");
                    if (scenario == 4)
                    {
                        for (int tick = 0; tick < 400; tick++)
                        {
                            spawner.Tick(0.05f);
                            Require(!follower.passedStopLine && follower.FrontS <= follower.route.stopS + 0.001f,
                                "A lane change bypassed the red stop line.");
                            Require(!Overlap(head, follower), "A red-light lane change caused overlap.");
                        }
                        controller.initialPhase = Phase.NS_GREEN;
                        controller.ResetController();
                        results.Add("Lane change preserved red-light stopping");
                    }
                    bool passed = false;
                    for (int tick = 0; tick < 400; tick++)
                    {
                        spawner.Tick(0.05f);
                        for (int i = 0; i < spawner.Vehicles.Count; i++)
                        for (int j = i + 1; j < spawner.Vehicles.Count; j++)
                            Require(!Overlap(spawner.Vehicles[i], spawner.Vehicles[j]), "Bypassing a turning queue caused overlap.");
                        if (!follower || !spawner.Vehicles.Contains(follower) ||
                            Vector3.Dot(follower.pos - head.pos, head.fwd) > head.Length)
                        { passed = true; break; }
                    }
                    Require(passed, "Through vehicle waited for the turner instead of passing in the clear lane.");
                    Require(head.v < 0.1f, "The test turner moved before the follower passed it.");
                    results.Add((scenario >= 5 ? "At stop line: " : "") + turn + " queue passed while its head remained stopped");
                }
                return string.Join("; ", results);
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                controller.initialPhase = oldInitial; controller.SetMode(oldMode);
                spawner.ResetSim(spawner.seed); controller.ResetController();
                spawner.autoTick = oldAuto; controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckProgressiveEntry()
        {
            Require(EditorApplication.isPlaying, "Run entry checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            var oldInitial = controller.initialPhase;
            var oldMode = controller.mode;
            var results = new List<string>();
            try
            {
                spawner.autoTick = controller.autoTick = false;
                controller.initialPhase = Phase.NS_GREEN;
                controller.SetMode(ControlMode.External);
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
                foreach (Approach approach in new[] { Approach.N, Approach.S })
                foreach (bool movingLeader in new[] { false, true })
                {
                    spawner.ResetSim(0); controller.ResetController();
                    var route = spawner.lanes.GetRoutes(approach, TurnType.Left)[0];
                    var otherRoute = spawner.lanes.GetRoutes(movingLeader ? approach : LaneManager.Opposite(approach),
                        TurnType.Straight)[0];
                    Require(route.FirstConflict(route.stopS, otherRoute, otherRoute.stopS, 2f,
                        out _, out float crossS), "No conflict in progressive entry fixture.");
                    var obstacle = RecoveryVehicle(spawner, 12601, otherRoute,
                        new VehicleType { desiredSpeed = movingLeader ? 7f : 0.001f,
                            maxAccel = movingLeader ? 2f : 0.001f },
                        movingLeader ? otherRoute.junctionStartS + 18f : crossS, 0f);
                    obstacle.v = movingLeader ? 6f : 0f;
                    obstacle.junctionDecisionMade = obstacle.junctionCommitted = true;
                    var entry = RecoveryVehicle(spawner, 12602, route, new VehicleType(),
                        route.junctionStartS - 2.5f, 1f);
                    float start = entry.s;
                    for (int tick = 0; tick < 100; tick++)
                    {
                        spawner.Tick(0.05f);
                        Require(!Overlap(entry, obstacle), "Progressive entry overlapped the obstacle.");
                    }
                    Require(entry.s > route.junctionStartS + 1f,
                        $"{approach}: vehicle waited at entrance despite a distant {(movingLeader ? "moving leader" : "crossing obstacle")}.");
                    if (!movingLeader)
                    {
                        Require(entry.v < 0.1f, "Vehicle did not stop before the occupied crossing.");
                        float held = entry.s;
                        spawner.Vehicles.Remove(obstacle); UnityEngine.Object.Destroy(obstacle.gameObject);
                        for (int tick = 0; tick < 80; tick++) spawner.Tick(0.05f);
                        Require(entry.s > held + 3f, "Vehicle failed to resume after crossing cleared.");
                        results.Add($"{approach}: advanced {held - start:F2} m toward occupied crossing, stopped safely, resumed");
                    }
                    else results.Add($"{approach}: advanced {entry.s - start:F2} m behind departing leader");
                }
                return string.Join("; ", results);
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                controller.initialPhase = oldInitial; controller.SetMode(oldMode);
                spawner.ResetSim(spawner.seed); controller.ResetController();
                spawner.autoTick = oldAuto; controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckTurnCreep()
        {
            Require(EditorApplication.isPlaying, "Run creep checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            var oldInitial = controller.initialPhase;
            var oldMode = controller.mode;
            try
            {
                spawner.autoTick = controller.autoTick = false;
                controller.initialPhase = Phase.NS_GREEN;
                controller.SetMode(ControlMode.External);
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
                spawner.ResetSim(0); controller.ResetController();
                var turnRoute = spawner.lanes.GetRoutes(Approach.S, TurnType.Left)[0];
                var oncomingRoute = spawner.lanes.GetRoutes(Approach.N, TurnType.Straight)[0];
                Require(turnRoute.FirstConflict(turnRoute.stopS, oncomingRoute, oncomingRoute.stopS,
                    2f, out _, out float oncomingCrossingS), "No crossing in the creep fixture.");
                var oncoming = RecoveryVehicle(spawner, 12501, oncomingRoute,
                    new VehicleType { desiredSpeed = 1.5f, maxAccel = 0.1f },
                    oncomingCrossingS - 7f, 0f);
                oncoming.v = 1.5f;
                oncoming.junctionDecisionMade = oncoming.junctionCommitted = true;
                var turner = RecoveryVehicle(spawner, 12502, turnRoute, new VehicleType(),
                    turnRoute.junctionStartS - 2.5f, 1f);
                bool advanced = false, waited = false, resumed = false;
                float heldS = 0f;
                for (int tick = 0; tick < 600 && turner && spawner.Vehicles.Contains(turner); tick++)
                {
                    spawner.Tick(0.05f);
                    if (oncoming && spawner.Vehicles.Contains(oncoming))
                        Require(!Overlap(turner, oncoming), "Creeping turner entered the oncoming vehicle.");
                    advanced |= turner.s > turnRoute.junctionStartS;
                    if (!waited && turner.yielding && turner.v < 0.1f)
                    { waited = true; heldS = turner.s; }
                    resumed |= waited && turner.s > heldS + 0.5f;
                }
                Require(advanced,
                    "Turner remained at the junction entrance instead of advancing to the crossing.");
                Require(waited, "Turner did not yield to moving oncoming traffic.");
                Require(resumed, "Turner did not resume when the crossing cleared.");
                return "Turner advanced into junction, waited outside oncoming corridor without overlap, then resumed.";
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                controller.initialPhase = oldInitial; controller.SetMode(oldMode);
                spawner.ResetSim(spawner.seed); controller.ResetController();
                spawner.autoTick = oldAuto; controller.autoTick = oldControllerAuto;
            }
        }

        // Captured from the user's live jam. Keep this fixture so verification
        // measures clearance of the real queue, not only absence of collisions.
        public static string LoadCapturedJam(int[] vehicleIds = null, string fixturePath = null)
        {
            Require(EditorApplication.isPlaying, "Run captured checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            spawner.autoTick = spawner.controller.autoTick = false;
            foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
            spawner.ResetSim(0);
            var rows = Newtonsoft.Json.Linq.JArray.Parse(System.IO.File.ReadAllText(
                fixturePath ?? System.IO.Path.Combine(Application.dataPath, "Tests/Fixtures/TurnQueueJam.json")));
            foreach (Newtonsoft.Json.Linq.JObject row in rows)
            {
                int id = (int)Newtonsoft.Json.Linq.JObject.Parse((string)row["state"])["id"];
                if (vehicleIds != null && Array.IndexOf(vehicleIds, id) < 0) continue;
                var vehicle = new GameObject("CapturedJam").AddComponent<Vehicle>();
                JsonUtility.FromJsonOverwrite((string)row["state"], vehicle);
                vehicle.type = JsonUtility.FromJson<VehicleType>((string)row["type"]);
                var bodyFields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                typeof(Vehicle).GetField("bodyLength", bodyFields).SetValue(vehicle, (float)row["Length"]);
                typeof(Vehicle).GetField("bodyWidth", bodyFields).SetValue(vehicle, (float)row["Width"]);
                var data = row["route"];
                var route = new Route { from = (Approach)(int)data["from"], to = (Approach)(int)data["to"],
                    turn = (TurnType)(int)data["turn"], inLane = (int)data["inLane"], outLane = (int)data["outLane"],
                    stopS = (float)data["stopS"], junctionStartS = (float)data["junctionStartS"],
                    junctionEndS = (float)data["junctionEndS"], turnSpeedLimit = (float)data["turnSpeedLimit"],
                    path = new LanePath() };
                foreach (var p in data["points"]) route.path.Add(new Vector3((float)p[0], (float)p[1], (float)p[2]));
                for (float s = route.stopS; s <= route.junctionEndS + 1f; s += 1f)
                {
                    route.junctionPts.Add(route.path.Eval(s, out var tangent));
                    route.junctionPtS.Add(s);
                    route.junctionRight.Add(new Vector3(tangent.z, 0f, -tangent.x).normalized);
                }
                vehicle.route = route;
                vehicle.junctionCommitted = (bool)row["junctionCommitted"];
                vehicle.junctionDecisionMade = (bool)row["junctionDecisionMade"];
                vehicle.laneChangeEndS = (float)row["laneChangeEndS"];
                vehicle.nextBypassTime = 0f;
                vehicle.ApplyTransform();
                spawner.Vehicles.Add(vehicle);
            }
            return "Loaded " + spawner.Vehicles.Count + " captured vehicles.";
        }

        public static string CheckCapturedProgressiveQueue()
        {
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            try
            {
                LoadCapturedJam(null, System.IO.Path.Combine(Application.dataPath,
                    "Tests/Fixtures/ProgressiveEntryQueue.json"));
                var head = spawner.Vehicles.Find(v => v.id == 27);
                float start = head.s;
                StepCapturedJam(5f);
                Require(!spawner.Vehicles.Contains(head) || head.s > start + 1f,
                    "A follower's reservation trapped the creeping queue head.");
                StepCapturedJam(25f);
                Require(spawner.Vehicles.Count == 0, "Captured creeping queue failed to clear.");
                return "All 4 captured vehicles cleared without overlap; head advanced within 5 seconds.";
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                spawner.ResetSim(spawner.seed); controller.ResetController();
                spawner.autoTick = oldAuto; controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckCapturedMergeLoop()
        {
            Require(EditorApplication.isPlaying, "Run captured checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            try
            {
                LoadCapturedJam(new[] { 48, 189 });
                var leader = spawner.Vehicles.Find(v => v.id == 189);
                var follower = spawner.Vehicles.Find(v => v.id == 48);
                Require(leader && follower, "Captured merge vehicles missing.");
                spawner.Tick(0.05f);
                Require(leader.v > 0f && !leader.yielding,
                    "The physical leader yielded to its rear vehicle's future exit reservation.");
                for (int tick = 0; tick < 600 && spawner.Vehicles.Count > 0; tick++)
                {
                    spawner.Tick(0.05f);
                    if (spawner.Vehicles.Count == 2)
                        Require(!Overlap(leader, follower), "Captured merge caused overlap.");
                }
                Require(spawner.Vehicles.Count == 0, "Captured merge queue did not clear within 30 seconds.");
                return "Captured leader started on first tick; both vehicles cleared without overlap.";
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                spawner.ResetSim(spawner.seed); controller.ResetController();
                spawner.autoTick = oldAuto; controller.autoTick = oldControllerAuto;
            }
        }

        public static string StepCapturedJam(float seconds = 10f)
        {
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            int before = spawner.Vehicles.Count;
            int progressed = 0;
            var starts = new Dictionary<int, float>();
            foreach (var vehicle in spawner.Vehicles) starts[vehicle.id] = vehicle.s;
            for (int tick = 0; tick < Mathf.CeilToInt(seconds / 0.05f); tick++)
            {
                spawner.controller.Tick(0.05f); spawner.Tick(0.05f);
                for (int i = 0; i < spawner.Vehicles.Count; i++)
                for (int j = i + 1; j < spawner.Vehicles.Count; j++)
                    Require(!Overlap(spawner.Vehicles[i], spawner.Vehicles[j]), "Captured jam replay caused overlap.");
            }
            var stopped = new List<string>();
            foreach (var vehicle in spawner.Vehicles)
            {
                if (starts.TryGetValue(vehicle.id, out float startS) && vehicle.s > startS + 0.5f) progressed++;
                if (vehicle.passedStopLine && vehicle.stuckTime > 5f)
                    stopped.Add($"{vehicle.id}: leader={vehicle.leaderId}, wait={vehicle.junctionWaitS:F2}, s={vehicle.s:F2}, free={vehicle.freeSpace:F2}");
            }
            return Newtonsoft.Json.JsonConvert.SerializeObject(new { spawner.SimTime,
                active = spawner.Vehicles.Count, exited = before - spawner.Vehicles.Count,
                progressed, stopped });
        }

        public static string CheckCapturedYieldLoop()
        {
            Require(EditorApplication.isPlaying, "Run captured checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            try
            {
                spawner.autoTick = controller.autoTick = false;
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
                spawner.ResetSim(0);
                // Captured from the live lock: the older through bike backs up for
                // the younger left-turning bike, which must receive effective priority.
                var bikeType = new VehicleType { kind = VehicleKind.Motorbike, length = 1.90221429f,
                    width = 0.8f, minGap = 0.7f, maxAccel = 2.5f, comfortDecel = 3.5f,
                    desiredSpeed = 11.5f, timeHeadway = 0.7f };
                var through = RecoveryVehicle(spawner, 54,
                    spawner.lanes.GetRoutes(Approach.N, TurnType.Straight)[0], bikeType, 98.55432f, 58.44316f);
                through.lateral = -0.8375055f; through.speedFactor = 0.7552913f; through.ApplyTransform();
                var turn = RecoveryVehicle(spawner, 117,
                    spawner.lanes.GetRoutes(Approach.S, TurnType.Left)[0], bikeType, 89.47583f, 58.4568176f);
                turn.lateral = 0.964820445f; turn.speedFactor = 0.799755037f;
                turn.stuckTime = 74.070015f; turn.ApplyTransform();
                var car = RecoveryVehicle(spawner, 122,
                    spawner.lanes.GetRoutes(Approach.S, TurnType.Straight)[0],
                    new VehicleType { length = 4.52892876f, width = 1.93802512f }, 86.56987f, 60.8471451f);
                car.speedFactor = 1.08338034f; car.stuckTime = 72.25704f;
                var follower = RecoveryVehicle(spawner, 140, car.route,
                    new VehicleType { length = 1.90220881f, width = 0.8682901f, kind = VehicleKind.Motorbike,
                        minGap = 0.7f, maxAccel = 2.5f, comfortDecel = 3.5f, desiredSpeed = 11.5f,
                        timeHeadway = 0.7f }, 82.57332f, 62.8470154f);
                follower.lateral = 0.483462065f; follower.speedFactor = 0.8031611f; follower.ApplyTransform();
                var secondFollower = RecoveryVehicle(spawner, 145, car.route, bikeType, 82.57255f, 62.831768f);
                secondFollower.lateral = -0.838132f; secondFollower.speedFactor = 0.8856913f; secondFollower.ApplyTransform();
                float startS = turn.s, firstProgress = float.PositiveInfinity;
                bool backedUp = false;
                for (int tick = 0; tick < 600; tick++)
                {
                    controller.Tick(0.05f); spawner.Tick(0.05f);
                    backedUp |= through && through.reversing;
                    if (turn && turn.s > startS + 0.5f && float.IsPositiveInfinity(firstProgress))
                        firstProgress = spawner.SimTime;
                    for (int i = 0; i < spawner.Vehicles.Count; i++)
                    for (int j = i + 1; j < spawner.Vehicles.Count; j++)
                        Require(!Overlap(spawner.Vehicles[i], spawner.Vehicles[j]), "Captured recovery caused an overlap.");
                    if (tick == 199) Require(firstProgress < 10f,
                        "Captured yield loop: the through bike backed up but the turning bike stayed stopped for 10 seconds.");
                    if (spawner.Vehicles.Count == 0) break;
                }
                Require(backedUp, "Captured fixture did not exercise backing up.");
                Require(spawner.Vehicles.Count == 0, "Captured vehicles did not all leave within 30 seconds.");
                return $"All 5 captured vehicles cleared without overlap; turn advanced after {firstProgress:F2}s.";
            }
            finally
            {
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                spawner.ResetSim(spawner.seed); controller.ResetController();
                spawner.autoTick = oldAuto; controller.autoTick = oldControllerAuto;
            }
        }

        public static string CheckPhysicalCrossingObstacle()
        {
            Require(EditorApplication.isPlaying, "Run entry checks in Play Mode.");
            var spawner = UnityEngine.Object.FindFirstObjectByType<VehicleSpawner>();
            var controller = spawner.controller;
            var rates = new[] { spawner.spawnRate.N, spawner.spawnRate.S, spawner.spawnRate.E, spawner.spawnRate.W };
            bool oldAuto = spawner.autoTick, oldControllerAuto = controller.autoTick;
            bool oldRecovery = spawner.deadlockRecovery;
            try
            {
                spawner.autoTick = controller.autoTick = false;
                spawner.deadlockRecovery = false;
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, 0f);
                spawner.ResetSim(0);
                spawner.controller = null; // Exercise entry reservations with all approaches green.
                var entryRoute = spawner.lanes.GetRoutes(Approach.N, TurnType.Straight)[0];
                var blockedRoute = spawner.lanes.GetRoutes(Approach.E, TurnType.Straight)[0];
                var clearRoute = spawner.lanes.GetRoutes(Approach.E, TurnType.Straight)[1];
                Require(entryRoute.FirstConflict(entryRoute.stopS, blockedRoute, blockedRoute.stopS,
                    0.8f, out _, out float crossingS), "No crossing found for the entry fixture.");
                var blocker = RecoveryVehicle(spawner, 11001, blockedRoute,
                    new VehicleType { maxAccel = 0.001f, desiredSpeed = 0.001f }, crossingS, 0f);
                blocker.stuckTime = 1f;
                var entry = RecoveryVehicle(spawner, 11002, entryRoute, new VehicleType(),
                    entryRoute.stopS - 3.25f, 1f);
                entry.passedStopLine = false;
                var clear = RecoveryVehicle(spawner, 11003, clearRoute, new VehicleType(),
                    clearRoute.stopS - 3.25f, 1f);
                clear.passedStopLine = false;
                spawner.Tick(0.05f);
                Require(entry.v > 0f,
                    "A green newcomer did not immediately approach a distant crossing.");
                Require(clear.v > 0f, "A separate corridor was blocked by the entry guard.");
                for (int tick = 0; tick < 200; tick++)
                {
                    spawner.Tick(0.05f);
                    Require(!Overlap(entry, blocker), "A green vehicle drove into a physical crossing obstacle.");
                }
                Require(entry.passedStopLine && entry.v < 0.1f && entry.freeSpace < spawner.startGap + 0.01f,
                    "The vehicle did not stop at the physical crossing obstacle.");
                blocker.s = blocker.route.junctionEndS + blocker.Length + 3f;
                blocker.ApplyTransform();
                spawner.Tick(0.05f);
                Require(entry.v > 0f, "Entry did not resume after the physical obstacle cleared.");
                foreach (var a in spawner.Vehicles)
                foreach (var b in spawner.Vehicles)
                    if (a.id < b.id) Require(!Overlap(a, b), "Entry guard caused an overlap.");
                return "Green entry advanced, stopped only at the physical obstacle, and resumed on the first clear tick.";
            }
            finally
            {
                spawner.controller = controller;
                spawner.deadlockRecovery = oldRecovery;
                foreach (Approach a in Enum.GetValues(typeof(Approach))) spawner.SetSpawnRate(a, rates[(int)a]);
                spawner.ResetSim(spawner.seed);
                controller.ResetController();
                spawner.autoTick = oldAuto;
                controller.autoTick = oldControllerAuto;
            }
        }

        static Vehicle RecoveryVehicle(VehicleSpawner spawner, int id, Route route, VehicleType type, float s, float entered)
        {
            var vehicle = new GameObject("RecoveryCheck_" + id).AddComponent<Vehicle>();
            vehicle.id = id; vehicle.type = type; vehicle.route = route; vehicle.s = s;
            vehicle.passedStopLine = true; vehicle.stopLineTime = entered;
            vehicle.ApplyTransform(); spawner.Vehicles.Add(vehicle);
            return vehicle;
        }

        static bool Overlap(Vehicle a, Vehicle b)
        {
            var d = b.pos - a.pos;
            float reach = a.Length + b.Length + a.Width + b.Width;
            if (d.sqrMagnitude > reach * reach) return false;
            return OverlapAxis(a, b, d, a.fwd) && OverlapAxis(a, b, d, a.rgt) &&
                OverlapAxis(a, b, d, b.fwd) && OverlapAxis(a, b, d, b.rgt);
        }

        static bool OverlapAxis(Vehicle a, Vehicle b, Vector3 d, Vector3 axis)
        {
            float extent = Mathf.Abs(Vector3.Dot(a.fwd, axis)) * a.Length * 0.5f +
                Mathf.Abs(Vector3.Dot(a.rgt, axis)) * a.Width * 0.5f +
                Mathf.Abs(Vector3.Dot(b.fwd, axis)) * b.Length * 0.5f +
                Mathf.Abs(Vector3.Dot(b.rgt, axis)) * b.Width * 0.5f;
            return Mathf.Abs(Vector3.Dot(d, axis)) < extent - 0.001f;
        }
    }
}
