using Unity.Burst;

namespace Engine.Scripts.WorldGen.Height{
    /// <summary>Axis a spline is defined over: C and E over [0,1], PV over [-1,1].</summary>
    public enum SplineAxis : byte{
        Continental = 0,
        Erosion = 1,
        PeaksValleys = 2
    }

    /// <summary>Per-spline interpolation.</summary>
    public enum SplineInterpolation : byte{
        /// <summary>Monotone cubic Hermite with Fritsch–Carlson tangents (default).</summary>
        MonotoneCubic = 0,

        /// <summary>Piecewise linear.</summary>
        Linear = 1
    }

    /// <summary>
    ///     One spline of the flattened tree: its axis, interpolation and the range of its control points in the
    ///     shared point array. Children of a node always have a higher node index than the node (pre-order).
    /// </summary>
    public struct SplineNode{
        public SplineAxis Axis;
        public SplineInterpolation Interpolation;

        /// <summary>First control point in <c>WorldGenConfig.SplinePoints</c>.</summary>
        public int PointStart;

        /// <summary>Number of control points (1 = constant).</summary>
        public int PointCount;
    }

    /// <summary>A control point: position on the parent's axis and either a constant value or a child spline.</summary>
    public struct SplinePoint{
        public float X;

        /// <summary>Constant value; ignored when <see cref="Child" /> is set.</summary>
        public float Value;

        /// <summary>Absolute index of the child spline in <c>WorldGenConfig.SplineNodes</c>, or -1 for a constant.</summary>
        public int Child;
    }

    /// <summary>A root spline (Offset, Amp or J): the pre-ordered node range of its tree.</summary>
    public struct SplineRoot{
        public int NodeStart;

        /// <summary>0 when the root is absent; the evaluation then returns 0.</summary>
        public int NodeCount;
    }

    /// <summary>
    ///     Nested splines: a spline over one axis whose control-point values are constants
    ///     or further splines over other axes, in the style of the Minecraft 1.18+ terrain shaper (offset/factor
    ///     splines documented on the Minecraft Wiki, "World generation"), reduced to the 2D case C → E → PV.
    ///     Interpolation is monotone cubic Hermite after Fritsch &amp; Carlson (1980), as described on Wikipedia,
    ///     "Monotone cubic interpolation", or piecewise linear per spline. A spline returns its end value outside the
    ///     first/last control point. Every spline is C0, so the height field is continuous by construction.
    ///     The jaggedness spline J is an own extension; Minecraft has no 2D equivalent of it.
    /// </summary>
    [BurstCompile]
    public static class NestedSpline{
        /// <summary>Maximum control points per spline (the per-column tangent scratch is a fixed list).</summary>
        public const int MaxPoints = 16;

        /// <summary>Maximum splines in one root tree (the per-column value scratch is a fixed list).</summary>
        public const int MaxNodesPerRoot = 127;
    }
}
