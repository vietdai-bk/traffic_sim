namespace TrafficSim.Traffic
{
    /// <summary>Hướng xe đi tới ngã tư (nhánh mà xe xuất phát).</summary>
    public enum Approach { N, S, E, W }

    /// <summary>Pha của cả ngã tư. ALL_RED dùng chung cho cả hai lần chuyển.</summary>
    public enum Phase { NS_GREEN, NS_YELLOW, ALL_RED, EW_GREEN, EW_YELLOW }

    public enum LightState { Red, Yellow, Green }

    /// <summary>Auto: chu kỳ cố định. External: chỉ đổi pha khi có lệnh (API Python).</summary>
    public enum ControlMode { Auto, External }

    public static class ApproachExt
    {
        public static bool IsNS(this Approach a) => a == Approach.N || a == Approach.S;
    }
}
