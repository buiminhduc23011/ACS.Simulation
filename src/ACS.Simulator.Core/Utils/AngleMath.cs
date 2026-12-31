namespace ACS.Simulator.API.Core.Utils;

/// <summary>Chuẩn hóa góc về khoảng (-π, π].</summary>
public static class AngleMath
{
    public static double Normalize(double angle)
    {
        while (angle > Math.PI) angle -= 2 * Math.PI;
        while (angle < -Math.PI) angle += 2 * Math.PI;
        return angle;
    }
}
