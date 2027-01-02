using OpenCvSharp;

namespace Timing.Aruco
{
    public enum DetectionSource
    {
        Original,    // detected on raw frame (TVPAS2: blue)
        Corrected,   // detected on undistorted frame only (TVPAS2: yellow)
        Both         // detected on both in Hybrid mode (TVPAS2: green)
    }

    public enum MarkerKind
    {
        Aruco,       // an ArUco marker; Id is its dictionary ID
        FgmLeft,     // the left post of an FpvGateMarker gate (drawn, never counted)
        FgmRight,    // the right post of an FpvGateMarker gate (drawn, never counted)
        FgmGate      // an FpvGateMarker gate in view: what an FGM instance counts
    }

    /// <summary>One marker found on a frame, in the frame's coordinates, by any detector.</summary>
    public class MarkerDetection
    {
        public MarkerKind Kind;

        /// <summary>The ArUco ID; -1 for FpvGateMarker detections, which have none.</summary>
        public int Id;
        public Point2f[] Corners;
        public double AreaPx;
        public DetectionSource Source;
    }
}