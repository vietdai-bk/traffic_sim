using UnityEngine;

namespace TrafficSim.Traffic
{
    /// <summary>
    /// Vạch dừng của một hướng. transform.position nằm giữa các làn vào trên vạch dừng,
    /// transform.forward là chiều xe đi vào ngã tư. Xe hỏi đèn tại đây.
    /// </summary>
    public class StopLine : MonoBehaviour
    {
        public Approach approach;
        public TrafficLightController controller;

        void Awake()
        {
            if (!controller) controller = FindFirstObjectByType<TrafficLightController>();
        }

        public LightState Light => controller ? controller.GetLight(approach) : LightState.Red;

        /// <summary>Xe được qua vạch (chỉ khi xanh).</summary>
        public bool CanPass => Light == LightState.Green;

        /// <summary>Khoảng cách có dấu dọc theo chiều xe chạy tới vạch: dương = còn trước vạch.</summary>
        public float DistanceAhead(Vector3 pos) => Vector3.Dot(transform.position - pos, transform.forward);

        void OnDrawGizmos()
        {
            Gizmos.color = Application.isPlaying
                ? (Light == LightState.Green ? Color.green : Light == LightState.Yellow ? Color.yellow : Color.red)
                : Color.white;
            Gizmos.DrawWireCube(transform.position + Vector3.up * 0.5f, new Vector3(1f, 1f, 1f));
            Gizmos.DrawRay(transform.position + Vector3.up * 0.5f, transform.forward * 3f);
        }
    }
}
