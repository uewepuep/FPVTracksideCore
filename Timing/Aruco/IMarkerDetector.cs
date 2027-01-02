using System;
using System.Collections.Generic;

namespace Timing.Aruco
{
    /// <summary>
    /// Detector settings shared by all channels in one detection pass, taken from the reference
    /// settings (see <see cref="ArucoRoles.Reference"/>). Each detector uses the ones it needs.
    /// </summary>
    public sealed class MarkerDetectorOptions
    {
        public ArucoDetectMode Mode;
        public double ErrorCorrectionRate;
        public int HybridDistance;

        // Rejects sub-threshold candidates inside the detector (perimeter filter) so small
        // noise squares never reach decoding.
        public double MinMarkerPercent;

        // The FGM detector's settings (see ArucoTimingSettings).
        public FgmOptions Fgm = new FgmOptions();
    }

    /// <summary>
    /// The FGM detector's settings. The defaults are those of fgm/detector.py in
    /// chibaron/fpv-gate-marker (474fc14), as d-practice-cam uses them.
    /// </summary>
    public sealed class FgmOptions
    {
        public double MinSizePercent = 4.0;      // narrowest FGM, as percent of the frame height
        public double Tolerance = 0.35;          // stripe spacing error allowed, in modules
        public int LineStep = 4;                 // read every LineStep-th row
        public int MinLines = 3;                 // scan lines a post must be found on
        public double PairSize = 1.5;            // left/right width ratio allowed
        public double CenterPercent = 33.33;     // the gate's centre must be in this middle part of the frame width
    }

    /// <summary>
    /// Finds gate markers of one type on a channel's frames. One instance per channel: a
    /// detector may keep state from the previous frame, which <see cref="Reset"/> clears when
    /// the channel's feed changes.
    /// </summary>
    public interface IMarkerDetector : IDisposable
    {
        /// <summary>Adds this frame's markers to <paramref name="into"/>.</summary>
        void Detect(DetectionFrame frame, MarkerDetectorOptions options, List<MarkerDetection> into);

        /// <summary>Forgets anything kept from earlier frames.</summary>
        void Reset();
    }
}
