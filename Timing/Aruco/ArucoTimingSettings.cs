using System.Collections.Generic;
using System.ComponentModel;
using System.Xml.Serialization;

namespace Timing.Aruco
{
    public enum ArucoDetectMode
    {
        Original,
        Corrected,
        Hybrid
    }

    public enum MarkerType
    {
        ArUco,
        FGM
    }

    public class ArucoTimingSettings : TimingSystemSettings
    {
        [Category("Marker")]
        [DisplayName("Marker Type")]
        [Description("Primary only. ArUco reacts to the ArUco markers listed in Marker IDs. FGM (FpvGateMarker) reacts to a gate with the striped left and right post markers (or a round ring); it has no IDs, and Marker IDs does not apply to it. Split instances always use ArUco markers, so they keep working with an FGM Primary, on the Primary's Marker Threshold and detection settings. With an FGM Primary and no Splits, ArUco detection does not run at all.")]
        public MarkerType MarkerType { get; set; }

        [Category("Marker")]
        [DisplayName("Marker IDs")]
        [Description("ArUco marker IDs this instance reacts to. Comma-separated for multiple IDs (e.g., \"0\" or \"0,1\"). Any of the listed IDs will trigger this timing system. Not used by a Primary whose Marker Type is FGM.")]
        public string MarkerIds { get; set; }

        /// <summary>
        /// Whether this instance reacts to an FGM gate. Only the Primary can: a Split always
        /// reacts to its ArUco Marker IDs, whatever its Marker Type says (a Split's editor hides
        /// the setting, but an instance demoted from Primary keeps the value).
        /// </summary>
        [XmlIgnore]
        [Browsable(false)]
        public bool IsFgm => MarkerType == MarkerType.FGM && ArucoRoles.IsPrimary(this);

        /// <summary>
        /// The marker count at which the gate is in view. An FGM gate is reported as one
        /// detection while in view, so it is always 1 there.
        /// </summary>
        public static int ThresholdFor(ArucoTimingSettings instance, ArucoTimingSettings reference)
        {
            if (instance != null && instance.IsFgm)
                return 1;
            return (reference ?? instance)?.MarkerThreshold ?? 0;
        }

        /// <summary>What this instance reacts to, for its name and status ("FGM" or "Marker 0,1").</summary>
        [XmlIgnore]
        [Browsable(false)]
        public string MarkerLabel => IsFgm ? "FGM" : "Marker " + (string.IsNullOrWhiteSpace(MarkerIds) ? "-" : MarkerIds);

        [XmlIgnore]
        [Browsable(false)]
        public IReadOnlyList<int> EffectiveMarkerIds
        {
            get
            {
                var list = new List<int>();
                if (!string.IsNullOrWhiteSpace(MarkerIds))
                {
                    foreach (var part in MarkerIds.Split(','))
                    {
                        if (int.TryParse(part.Trim(), out int id))
                            list.Add(id);
                    }
                }
                return list;
            }
        }

        [Category("Detection")]
        [Description("Original uses raw frame, Corrected uses undistorted (requires calibration), Hybrid runs both and merges.")]
        public ArucoDetectMode DetectMode { get; set; }

        [Category("Detection")]
        [Description("Minimum number of the listed Marker IDs that must be detected at the same time, in the same frame, before the gate is considered in-view.")]
        public int MarkerThreshold { get; set; }

        [Category("Detection")]
        [Description("Milliseconds the marker must stay out of view before a lap/sector crossing is emitted.")]
        [DisplayName("Flicker Length (ms)")]
        public int FlickerLengthMs { get; set; }

        [Category("Detection")]
        [Description("Minimum marker area as percent of frame. Filters small/noisy detections.")]
        public float MinMarkerPercent { get; set; }

        [Category("Detection")]
        [Description("ArUco error correction rate (0.0 - 1.0). Higher is more tolerant but can false-positive.")]
        public float ErrorCorrectionRate { get; set; }

        [Category("Detection")]
        [Description("Pixel distance under which duplicate detections (Hybrid mode) are merged.")]
        public int HybridDistanceThreshold { get; set; }

        [Category("Detection")]
        [DisplayName("Multi-thread Detection")]
        [Description("Run ArUco detection for each channel in parallel (recommended for 4+ cores).")]
        public bool UseMultiThreadDetection { get; set; }

        [Category("Detection")]
        [DisplayName("Ignore Lost-Signal Frames")]
        [Description("During a race, feed a black frame to the detector when a racing pilot's channel has lost signal (RF snow or a no-signal screen). Prevents the huge contour counts that cause CPU spikes and false detections. Only affects detection input, not the displayed video.")]
        public bool IgnoreLostSignal { get; set; }

        [Category("Detection")]
        [DisplayName("Lost Signal Threshold")]
        [Description("Signal ratio below which a frame is treated as lost signal (0.0 - 1.0). RF snow ~0.01-0.07, live video ~0.6-0.85. Lower = less aggressive. Only used when Ignore Lost-Signal Frames is enabled.")]
        public float LostSignalThreshold { get; set; }

        [Category("Lap Validation")]
        [DisplayName("Validation Time (s)")]
        [Description("During a race, a crossing less than this many seconds after the pilot's previous lap is not recorded as a new lap (see Correct Flicker Laps). While ArUco is doing the timing, Add Lap (shortcut, Alt + click, Add Lap Now) records a lap that gives way to ArUco: ignored within this time after a crossing or another such lap, and replaced by a crossing within this time of it. After that, a crossing that would make a lap shorter than the event's Min Lap Time is not recorded either. 0 turns all of this off: every crossing is recorded and checked against the Min Lap Time as with an RF timer, and Add Lap is the standard manual lap. Only the reference (Primary) instance's setting is used.")]
        public float ValidationSeconds { get; set; }

        [Category("Lap Validation")]
        [DisplayName("Correct Flicker Laps")]
        [Description("During a race, when a crossing arrives less than Validation Time after the previous ArUco lap, keep the new one and disqualify the previous one. A gate pass ends when the marker leaves view, so if it drops out on the way through, the later crossing is the real one. Off, the new crossing is dropped instead. A crossing that close after a standard manual lap is always dropped. Dropped crossings stay in the marker count log for the Marshal / Lap Editor. Only the reference (Primary) instance's setting is used, and only while ArUco is doing the timing.")]
        public bool CorrectFlickerLaps { get; set; }

        [Category("Marshal")]
        [DisplayName("Record Marker Count Log")]
        [Description("Record the number of markers seen on each pilot's channel, every frame, for the whole race. This is what the Marshal / Lap Editor plots behind the lap times, and what its recalculate button reads, so a race recorded without it can only be marshalled by hand afterwards. Written to events/<EventID>/aruco_waveform/<RaceID>.json - roughly 100KB per pilot per minute - and kept until the event folder is deleted. Only the reference (Primary) instance records; Split instances ignore this.")]
        public bool RecordMarkerCountLog { get; set; }

        [Category("Overlay")]
        [DisplayName("Show Marker Box")]
        [Description("Draw the detected marker outline on both live video and Replay recording.")]
        public bool ShowMarkerBox { get; set; }

        [Category("Overlay")]
        [DisplayName("Show Marker ID")]
        [Description("Draw the marker ID label on both live video and Replay recording.")]
        public bool ShowMarkerId { get; set; }

        [Category("Overlay")]
        [DisplayName("Show Marker Size (%)")]
        [Description("Draw the marker area as a percentage of the detection frame.")]
        public bool ShowMarkerSizePercent { get; set; }

        [Category("Overlay")]
        [DisplayName("Show Detection FPS")]
        [Description("Draw the ArUco detection thread's iterations-per-second on each channel's overlay.")]
        public bool ShowFps { get; set; }

        [Category("Overlay")]
        [DisplayName("Show Signal Ratio")]
        [Description("Draw each channel's live signal ratio and the threshold (measured/threshold) on its overlay. Red when below threshold (treated as lost signal). Useful for tuning Lost Signal Threshold.")]
        public bool ShowSignalRatio { get; set; }

        // FGM: only used when the Primary's Marker Type is FGM. The defaults are those of
        // chibaron/fpv-gate-marker (474fc14), as d-practice-cam uses them.

        [Category("FGM")]
        [DisplayName("FGM Scan Line Step (px)")]
        [Description("FGM is looked for on every Nth pixel row of the detection frame. Smaller reads short (distant) markers better but costs more CPU. Only used when the Primary's Marker Type is FGM.")]
        public int FgmLineStep { get; set; }

        [Category("FGM")]
        [DisplayName("FGM Min Scan Lines")]
        [Description("A post marker must be found on at least this many scan lines in a row. Higher rejects more false matches, but distant markers need to be taller in the frame. Only used when the Primary's Marker Type is FGM.")]
        public int FgmMinLines { get; set; }

        [Category("FGM")]
        [DisplayName("FGM Min Size (%)")]
        [Description("Narrowest FGM (FpvGateMarker) accepted: the width of its black part as percent of the detection frame height. Lower reads the gate from further away, but lets smaller stripe patterns through. Min Marker Percent does not apply to the FGM gate. Only used when the Primary's Marker Type is FGM.")]
        public float FgmMinSizePercent { get; set; }

        [Category("FGM")]
        [DisplayName("FGM Stripe Tolerance")]
        [Description("How far the stripe spacing may differ from the FGM pattern, in modules (stripe widths). Smaller rejects more false matches such as OSD characters, but small (distant) markers become harder to read. Only used when the Primary's Marker Type is FGM.")]
        public float FgmTolerance { get; set; }

        [Category("FGM")]
        [DisplayName("FGM Left/Right Size Ratio")]
        [Description("How many times wider one post may look than the other. A gate seen at an angle has one post nearer and so larger: raise this when both posts are found (yellow and green boxes) but no blue gate box appears. Too high also times gates that are not flown through. 1 or more. Only used when the Primary's Marker Type is FGM.")]
        public float FgmPairSize { get; set; }

        [Category("FGM")]
        [DisplayName("FGM Gate Center (%)")]
        [Description("The gate only comes into view when its centre (between the left and right posts) is within this middle part of the frame width, so a gate only seen at the edge - far away, or from the side while flying past - is ignored. 100 turns this off. Only used when the Primary's Marker Type is FGM.")]
        public float FgmCenterPercent { get; set; }

        [Category("Overlay")]
        [DisplayName("Character Flip Vertical")]
        [Description("Render the overlay text (ID / size % / FPS) upside-down. Useful when the camera or display is mounted vertically inverted. Text position is unchanged; only the glyphs are flipped.")]
        public bool CharacterFlipVertical { get; set; }

        public ArucoTimingSettings()
        {
            MarkerType = MarkerType.ArUco;
            MarkerIds = "0";
            DetectMode = ArucoDetectMode.Hybrid;
            MarkerThreshold = 2;
            FlickerLengthMs = 150;
            MinMarkerPercent = 0.1f;
            FgmLineStep = 4;
            FgmMinLines = 3;
            FgmMinSizePercent = 4.0f;
            FgmTolerance = 0.35f;
            FgmPairSize = 1.5f;
            FgmCenterPercent = 33.33f;
            ErrorCorrectionRate = 0.6f;
            HybridDistanceThreshold = 20;
            UseMultiThreadDetection = true;
            IgnoreLostSignal = false;
            LostSignalThreshold = 0.4f;
            ValidationSeconds = 3;
            CorrectFlickerLaps = false;
            RecordMarkerCountLog = false;
            ShowMarkerBox = true;
            ShowMarkerId = true;
            ShowMarkerSizePercent = true;
            ShowFps = false;
            ShowSignalRatio = false;
            CharacterFlipVertical = true;
        }

        public override string ToString()
        {
            return "ArUco (" + MarkerLabel + ")";
        }
    }
}
