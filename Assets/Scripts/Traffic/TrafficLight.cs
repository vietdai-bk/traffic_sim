using UnityEngine;

namespace TrafficSim.Traffic
{
    /// <summary>
    /// Cột đèn của một hướng. Bật đèn đỏ/vàng/xanh bằng emission qua MaterialPropertyBlock
    /// (không sửa material dùng chung).
    /// </summary>
    public class TrafficLight : MonoBehaviour
    {
        public Approach approach;
        public TrafficLightController controller;
        public Renderer redLamp, yellowLamp, greenLamp;

        [Header("Hiển thị")]
        public Color redColor = new Color(1f, 0.08f, 0.05f);
        public Color yellowColor = new Color(1f, 0.65f, 0.05f);
        public Color greenColor = new Color(0.1f, 1f, 0.35f);
        [Min(0f)] public float emissionIntensity = 6f;
        [Range(0f, 1f)] public float offBrightness = 0.15f;

        public LightState State { get; private set; }

        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        MaterialPropertyBlock mpb;

        void OnEnable()
        {
            if (!controller) controller = FindFirstObjectByType<TrafficLightController>();
            if (controller) controller.OnPhaseChanged += HandlePhase;
            Refresh();
        }

        void OnDisable()
        {
            if (controller) controller.OnPhaseChanged -= HandlePhase;
        }

        void Start() => Refresh(); // controller có thể Awake sau OnEnable của đèn

        void HandlePhase(Phase oldPhase, Phase newPhase) => Refresh();

        public void Refresh()
        {
            State = controller ? controller.GetLight(approach) : LightState.Red;
            Set(redLamp, redColor, State == LightState.Red);
            Set(yellowLamp, yellowColor, State == LightState.Yellow);
            Set(greenLamp, greenColor, State == LightState.Green);
        }

        void Set(Renderer r, Color c, bool on)
        {
            if (!r) return;
            mpb ??= new MaterialPropertyBlock();
            r.GetPropertyBlock(mpb);
            mpb.SetColor(BaseColorId, on ? c : c * offBrightness);
            mpb.SetColor(EmissionId, on ? c * emissionIntensity : Color.black);
            r.SetPropertyBlock(mpb);
        }
    }
}
