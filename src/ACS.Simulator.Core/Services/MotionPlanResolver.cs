using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Utils;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Kết quả tính hướng đi cho một node kế tiếp.</summary>
public readonly record struct MotionPlan(
    double TargetTheta,
    double? ArrivalTheta,
    bool IsReversing,
    double TravelTheta);

/// <summary>Tách pure logic chọn hướng/hướng đến khỏi VirtualAgv để test được.</summary>
public static class MotionPlanResolver
{
    private const double HeadingAlignmentTolerance = Math.PI / 4.0;

    public static MotionPlan Resolve(
        Node node,
        Edge? edge,
        double currentX,
        double currentY,
        double currentTheta)
    {
        var dx = node.NodePosition!.X - currentX;
        var dy = node.NodePosition.Y - currentY;
        var travelTheta = AngleMath.Normalize(Math.Atan2(dy, dx));

        var nodeTheta = node.NodePosition?.Theta.HasValue == true
            ? AngleMath.Normalize(node.NodePosition.Theta.Value)
            : (double?)null;
        var edgeTheta = edge?.Orientation.HasValue == true
            ? AngleMath.Normalize(edge.Orientation.Value)
            : (double?)null;
        var orientationType = edge?.OrientationType?.Trim();
        var isGlobal = string.Equals(orientationType, "GLOBAL", StringComparison.OrdinalIgnoreCase);
        var isTangential = string.Equals(orientationType, "TANGENTIAL", StringComparison.OrdinalIgnoreCase);

        // VDA: GLOBAL là góc tuyệt đối; TANGENTIAL là offset so với tiếp tuyến của edge.
        var arrivalTheta = nodeTheta;
        if (arrivalTheta == null && edgeTheta.HasValue && isGlobal)
            arrivalTheta = edgeTheta.Value;

        if (edgeTheta.HasValue && isGlobal &&
            TryResolveHeadingPlan(edgeTheta.Value, travelTheta, out var reverseFromEdge))
            return new MotionPlan(edgeTheta.Value, arrivalTheta, reverseFromEdge, travelTheta);

        if (nodeTheta.HasValue && TryResolveHeadingPlan(nodeTheta.Value, travelTheta, out var reverseFromNode))
            return new MotionPlan(nodeTheta.Value, arrivalTheta, reverseFromNode, travelTheta);

        if (edgeTheta.HasValue)
        {
            // TANGENTIAL mặc định 0 => bám đúng hướng di chuyển, không kéo xe về hướng Đông.
            var desiredHeading = isTangential
                ? AngleMath.Normalize(travelTheta + edgeTheta.Value)
                : (isGlobal ? edgeTheta.Value : AngleMath.Normalize(travelTheta + edgeTheta.Value));

            if (TryResolveHeadingPlan(desiredHeading, travelTheta, out var reverseFromOrientation))
                return new MotionPlan(desiredHeading, arrivalTheta, reverseFromOrientation, travelTheta);
        }

        var forwardHeading = travelTheta;
        var reverseHeading = AngleMath.Normalize(travelTheta + Math.PI);
        var forwardRotation = Math.Abs(AngleMath.Normalize(forwardHeading - currentTheta));
        var reverseRotation = Math.Abs(AngleMath.Normalize(reverseHeading - currentTheta));

        if (reverseRotation + 0.05 < forwardRotation)
            return new MotionPlan(reverseHeading, arrivalTheta, true, travelTheta);

        return new MotionPlan(forwardHeading, arrivalTheta, false, travelTheta);
    }

    public static bool TryResolveHeadingPlan(double desiredHeading, double travelTheta, out bool reverse)
    {
        var normalizedDesiredHeading = AngleMath.Normalize(desiredHeading);
        var reverseHeading = AngleMath.Normalize(travelTheta + Math.PI);

        if (Math.Abs(AngleMath.Normalize(normalizedDesiredHeading - travelTheta)) <= HeadingAlignmentTolerance)
        {
            reverse = false;
            return true;
        }

        if (Math.Abs(AngleMath.Normalize(normalizedDesiredHeading - reverseHeading)) <= HeadingAlignmentTolerance)
        {
            reverse = true;
            return true;
        }

        reverse = false;
        return false;
    }
}
