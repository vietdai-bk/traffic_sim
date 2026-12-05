using UnityEngine;

namespace TrafficSim.Vehicles
{
    /// <summary>Continuous separating-axis test for the XZ footprint of a simulation step.
    /// Vehicles are moved by the traffic model, so Unity's physics solver cannot prevent overlaps.
    /// </summary>
    public static class VehicleCollision
    {
        public struct Motion
        {
            public Vector3 position, forward, right, delta;
            public float halfLength, halfWidth, padding;
            Vector3 endForward, middlePosition, middleForward;
            Vehicle vehicle;
            float s0, s1, lat0, lat1, steer0, steer1;

            public Motion(Vector3 position, Vector3 forward, Vector3 right, float length, float width)
            {
                this.position = position;
                this.forward = forward;
                this.right = right;
                delta = Vector3.zero;
                halfLength = length * 0.5f;
                halfWidth = width * 0.5f;
                padding = 0f;
                endForward = middleForward = forward;
                middlePosition = position;
                vehicle = null;
                s0 = s1 = lat0 = lat1 = steer0 = steer1 = 0f;
            }

            public Motion Stationary()
            {
                var result = this;
                result.delta = Vector3.zero;
                result.padding = 0f;
                result.vehicle = null;
                result.middlePosition = position;
                result.endForward = result.middleForward = forward;
                return result;
            }

            public void Track(Vehicle source, float startS, float startLat, float startSteer,
                float endS, float endLat, float endSteer)
            {
                vehicle = source;
                s0 = startS; s1 = endS; lat0 = startLat; lat1 = endLat; steer0 = startSteer; steer1 = endSteer;
            }

            public void SetEnd(Vector3 end, Vector3 endForward, Vector3 middle, Vector3 middleForward)
            {
                delta = end - position;
                this.endForward = endForward;
                middlePosition = middle;
                this.middleForward = middleForward;
                // acos(dot) rounds tiny steering angles to zero in float precision, which
                // can miss millimetres of tail swing on a long bus. atan2 stays accurate.
                float angle = AngleRadians(forward, middleForward) + AngleRadians(middleForward, endForward);
                // Enclose rotation of every corner, plus deviation of a curved route from its chord.
                float radius = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth);
                padding = radius * angle + Vector3.Distance(middle, (position + end) * 0.5f);
            }

            static float AngleRadians(Vector3 a, Vector3 b) =>
                Mathf.Atan2(Vector3.Cross(a, b).magnitude, Vector3.Dot(a, b));

            void PoseAt(float t, out Vector3 p, out Vector3 f, out Vector3 r)
            {
                if (vehicle)
                {
                    vehicle.EvaluatePose(Mathf.Lerp(s0, s1, t), Mathf.Lerp(lat0, lat1, t),
                        Mathf.Lerp(steer0, steer1, t), out p, out f, out r);
                    return;
                }
                p = position + delta * t + (middlePosition - position - delta * 0.5f) * (4f * t * (1f - t));
                f = t < 0.5f ? Vector3.Slerp(forward, middleForward, t * 2f) : Vector3.Slerp(middleForward, endForward, t * 2f - 1f);
                r = new Vector3(f.z, 0f, -f.x);
            }

            public Motion Slice(float from, float to)
            {
                PoseAt(from, out var p, out var f, out var r);
                PoseAt(to, out var end, out var ef, out _);
                PoseAt((from + to) * 0.5f, out var mid, out var mf, out _);
                var result = new Motion(p, f, r, halfLength * 2f, halfWidth * 2f);
                result.SetEnd(end, ef, mid, mf);
                if (vehicle) result.Track(vehicle, Mathf.Lerp(s0, s1, from), Mathf.Lerp(lat0, lat1, from), Mathf.Lerp(steer0, steer1, from),
                    Mathf.Lerp(s0, s1, to), Mathf.Lerp(lat0, lat1, to), Mathf.Lerp(steer0, steer1, to));
                return result;
            }

            public float RadiusOn(Vector3 axis) =>
                Mathf.Abs(Vector3.Dot(forward, axis)) * halfLength +
                Mathf.Abs(Vector3.Dot(right, axis)) * halfWidth + padding;
        }

        public static bool Intersects(Motion a, Motion b)
            => Intersects(a, b, 0);

        static bool Intersects(Motion a, Motion b, int depth)
        {
            if (!EnvelopeIntersects(a, b)) return false;
            // Refine curved sweeps so the rotation envelope cannot trap a vehicle that is
            // turning away from a nearby stopped vehicle. Straight sweeps are already exact.
            if (a.padding + b.padding < 1e-6f || depth >= 10) return true;
            return Intersects(a.Slice(0f, 0.5f), b.Slice(0f, 0.5f), depth + 1) ||
                Intersects(a.Slice(0.5f, 1f), b.Slice(0.5f, 1f), depth + 1);
        }

        static bool EnvelopeIntersects(Motion a, Motion b)
        {
            Vector3 relative = b.position - a.position;
            Vector3 velocity = b.delta - a.delta;
            float reach = a.halfLength + a.halfWidth + b.halfLength + b.halfWidth +
                a.padding + b.padding + a.delta.magnitude + b.delta.magnitude;
            if (relative.sqrMagnitude > reach * reach) return false;
            float enter = 0f, exit = 1f;
            return Axis(a.forward, a, b, relative, velocity, ref enter, ref exit) &&
                Axis(a.right, a, b, relative, velocity, ref enter, ref exit) &&
                Axis(b.forward, a, b, relative, velocity, ref enter, ref exit) &&
                Axis(b.right, a, b, relative, velocity, ref enter, ref exit);
        }

        static bool Axis(Vector3 axis, Motion a, Motion b, Vector3 relative, Vector3 velocity, ref float enter, ref float exit)
        {
            float distance = Vector3.Dot(relative, axis);
            float speed = Vector3.Dot(velocity, axis);
            float radius = a.RadiusOn(axis) + b.RadiusOn(axis);
            if (Mathf.Abs(speed) < 1e-6f) return Mathf.Abs(distance) < radius;
            float t0 = (-radius - distance) / speed, t1 = (radius - distance) / speed;
            enter = Mathf.Max(enter, Mathf.Min(t0, t1));
            exit = Mathf.Min(exit, Mathf.Max(t0, t1));
            return enter < exit;
        }
    }
}
