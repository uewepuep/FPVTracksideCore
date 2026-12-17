using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Tools;

namespace ImageServer
{

    public enum Splits
    {
        SingleChannel,
        TwoByTwo,
        ThreeByTwo,
        ThreeByThree,
        ThreeByFour,
        FourByTwo,
        FourByThree,
        FourByFour,
        Custom
    }

    public enum OverlayAlignment
    {
        TopLeft, TopRight,
        BottomLeft, BottomRight
    }

    public enum FlipMirroreds
    {
        None,
        Flipped,
        Mirrored,
        FlippedAndMirrored
    }

    public class VideoConfig
    {
        [System.ComponentModel.Browsable(true)]
        private string deviceName;

        [Category("Device")]
        [System.ComponentModel.Browsable(false)]
        public string DeviceName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(FilePath))
                {
                    return FilePath;
                }

                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    return "Unknown Device";
                }

                return deviceName;
            }
            set
            {
                deviceName = value;
            }
        }

        [Category("Device")]
        [DisplayName("Any USB Port")]
        public bool AnyUSBPort { get; set; }

        [System.ComponentModel.Browsable(false)]
        public string FilePath { get; set; }

        [System.ComponentModel.Browsable(false)]
        public string DirectShowPath { get; set; }

        [System.ComponentModel.Browsable(false)]
        public string MediaFoundationPath { get; set; }

        [System.ComponentModel.Browsable(false)]
        public string ffmpegId { get; set; }

        // Runtime-only override of the device path used to bind to a connected capture
        // device. Set by VideoManager when the "Legacy UVC Assign" option
        // is enabled, so that identical same-name cameras each bind to a distinct device
        // even when their saved paths have gone stale. Never serialized: the saved
        // DirectShowPath/MediaFoundationPath are left untouched. Null = use the saved path.
        [System.ComponentModel.Browsable(false)]
        [JsonIgnore]
        [XmlIgnore]
        public string RuntimeDevicePath { get; set; }

        [Category("Device")]
        public string URL { get; set; }

        [System.ComponentModel.Browsable(false)]
        public bool IsRTMP => !string.IsNullOrEmpty(URL) && URL.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase);

        [Category("Device")]
        public Mode VideoMode { get; set; }

        [Category("Device")]
        [DisplayName("Flipped / Mirrored")]
        public FlipMirroreds FlipMirrored { get; set; }

        [Browsable(false)]
        public bool Flipped
        {
            get
            {
                return FlipMirrored == FlipMirroreds.Flipped || FlipMirrored == FlipMirroreds.FlippedAndMirrored;
            }
        }

        [Browsable(false)]
        public bool Mirrored
        {
            get
            {
                return FlipMirrored == FlipMirroreds.Mirrored || FlipMirrored == FlipMirroreds.FlippedAndMirrored;
            }
        }

        [Category("Device")]
        [DisplayName("Stop feed when not in use")]
        public bool Pauseable { get; set; }

        [Category("Device")]
        [DisplayName("Hardware Acceleration (where available)")]
        [ConditionalFrameworks(FrameWork.FFmpeg, FrameWork.MediaFoundation)]
        public bool HardwareAcceleration { get; set; }

        [Category("Layout")]
        [DisplayName("Channel Splits")]
        public Splits Splits { get; set; }

        [Category("Layout")]
        [DisplayName("Channel Crop Percent")]

        public float ChannelCoveragePercent { get; set; }

        [DisplayName("Missing GMFBridge")]
        [Category("Video Recording")]
        public bool NeedsGMFBridge
        {
            get
            {
                if (FrameWork == FrameWork.DirectShow)
                {
                    return true;
                }
                return false;
            }
        }

        [Category("Video Recording")]
        public bool RecordVideoForReplays { get; set; }

        [Category("Video Recording")]
        public int RecordResolution { get; set; }

        [Category("Video Recording")]
        public int RecordFrameRate { get; set; }

        [Category("Video Recording")]
        [DisplayName("Device Latency (seconds)")]
        public float DeviceLatency { get; set; }

        [Category("Video Recording")]
        public string AudioDevice { get; set; }

        [System.ComponentModel.Browsable(false)]
        [JsonIgnore]
        [XmlIgnore]
        public FrameTime[] FrameTimes { get; set; }

        [System.ComponentModel.Browsable(false)]
        [JsonIgnore]
        [XmlIgnore]
        public FrameWork FrameWork
        {
            get
            {
                return VideoMode?.FrameWork ?? FrameWork.Undecided;
            }
            set
            {
                if (VideoMode == null)
                    VideoMode = new Mode();
                VideoMode.FrameWork = value;
            }
        }

        public VideoBounds[] VideoBounds { get; set; }

        [System.ComponentModel.Browsable(false)]
        [JsonIgnore]
        [XmlIgnore]
        public bool HasPhotoBooth
        {
            get
            {
                return VideoBounds.Any(vb => vb.SourceType == SourceTypes.PhotoBooth);
            }
        }

        [System.ComponentModel.Browsable(false)]
        [JsonIgnore]
        [XmlIgnore]
        public IEnumerable<string> IDPaths
        {
            get
            {
                if (!string.IsNullOrEmpty(MediaFoundationPath))
                    yield return MediaFoundationPath;

                if (!string.IsNullOrEmpty(DirectShowPath))
                    yield return DirectShowPath;

                if (!string.IsNullOrEmpty(ffmpegId))
                    yield return ffmpegId;
            }
        }

        public VideoConfig()
        {
            VideoMode = new Mode();
            AnyUSBPort = false;
            FlipMirrored = FlipMirroreds.None;
            Splits = Splits.SingleChannel;
            FilePath = null;
            ChannelCoveragePercent = 99f;
            VideoBounds = new VideoBounds[] { new VideoBounds() };
            Pauseable = true;

            RecordVideoForReplays = false;
            RecordResolution = 480;
            RecordFrameRate = 30;
            FrameTimes = new FrameTime[0];
            DeviceLatency = 0;
            AudioDevice = "None";
            HardwareAcceleration = true;
        }

        public override string ToString()
        {
            string name = DeviceName;

            if (VideoBounds != null && VideoMode != null && VideoMode.Index >= 0)
            {
                IEnumerable<SourceTypes> sourceTypesUsed = VideoBounds.Where(vb => vb != null).Select(vb => vb.SourceType).Distinct();
                if (sourceTypesUsed.Count() == 1)
                {
                    name = name + " (" + sourceTypesUsed.First().ToString() + ")";
                }
            }

            return name;
        }

        public string ToStringUnique(IEnumerable<VideoConfig> others)
        {
            string name = ToString();

            VideoConfig[] sameName = others.Where(r => r != this && r.DeviceName.ToLower().Trim() == DeviceName.ToLower().Trim()).ToArray();

            // no other devices
            if (sameName.Length == 0)
                return name;

            // If there are the same device with different frameworks
            int frameworkCount = sameName.Select(o => o.FrameWork).Distinct().Count();
            if (frameworkCount == sameName.Length)
            {
                name += " - " + FrameWork.ToString();
            }

            // End up just hashing the id.
            if (sameName.Any(r => r.FrameWork == FrameWork))
            {
                string toHash = DirectShowPath;
                if (toHash == null)
                    toHash = MediaFoundationPath;
                if (toHash == null)
                    toHash = ffmpegId;

                if (toHash != null)
                {
                    string hashCode = toHash.GetHashCode().ToString("X8");
                    name += " #" + hashCode.Substring(0, 2);
                }
            }

            return name;
        }

        private const string filename = "VideoSettings.xml";

        public VideoConfig Clone()
        {
            VideoConfig c = new VideoConfig();
            c.Splits = Splits;
            c.DirectShowPath = DirectShowPath;
            c.MediaFoundationPath = MediaFoundationPath;
            c.ChannelCoveragePercent = ChannelCoveragePercent;
            c.DeviceName = DeviceName;
            c.FilePath = FilePath;
            c.ffmpegId = ffmpegId;
            c.URL = URL;
            c.AnyUSBPort = AnyUSBPort;
            c.VideoMode = VideoMode;
            c.FlipMirrored = FlipMirrored;
            c.Pauseable = Pauseable;
            c.Splits = Splits;
            c.RecordVideoForReplays = RecordVideoForReplays;
            c.RecordResolution = RecordResolution;
            c.RecordFrameRate = RecordFrameRate;
            c.DeviceLatency = DeviceLatency;
            c.AudioDevice = AudioDevice;
            c.HardwareAcceleration = HardwareAcceleration;
            c.VideoBounds = VideoBounds.Select(vb => vb.Clone()).ToArray();
            return c;
        }

        public static VideoConfig[] Read(Profile profile)
        {
            VideoConfig[] s = null;
            try
            {
                s = Tools.IOTools.Read<VideoConfig>(profile, filename);
                if (s == null)
                {
                    s = new VideoConfig[0];
                }

                return s;
            }
            catch
            {
                return new VideoConfig[0];
            }
        }

        public static void Write(Profile profile, VideoConfig[] sources)
        {
            Tools.IOTools.Write(profile, filename, sources);
        }

        public override bool Equals(object obj)
        {
            if (obj == null)
                return false;

            VideoConfig other = obj as VideoConfig;
            if (other == null)
                return false;

            // VideoMode can be null on configs saved before mode detection was fixed
            if (other.VideoMode?.FrameWork != VideoMode?.FrameWork)
                return false;

            if (!string.IsNullOrEmpty(other.FilePath) && other.FilePath != FilePath)
                return false;

            if (!string.IsNullOrEmpty(other.DirectShowPath) && other.DirectShowPath != DirectShowPath)
                return false;

            if (!string.IsNullOrEmpty(other.MediaFoundationPath) && other.MediaFoundationPath != MediaFoundationPath)
                return false;

            // Compare device names for camera/capture devices
            if (!string.IsNullOrEmpty(other.DeviceName) && other.DeviceName != DeviceName)
                return false;

            return true;
        }

        public override int GetHashCode()
        {
            int hash = 17;
            if (DirectShowPath != null)
                hash += DirectShowPath.GetHashCode();
            if (MediaFoundationPath != null)
                hash += MediaFoundationPath.GetHashCode();
            if (DeviceName != null)
                hash += DeviceName.GetHashCode();

            return hash;
        }

        public bool Matches(VideoConfig other)
        {
            Regex mfds = new Regex("(#[A-z0-9_&#]*)");
            Regex dsff = new Regex("({[A-z0-9-]*}\\\\{[A-z0-9-]*})");

            Regex[] regexes = [mfds, dsff];

            foreach (string path in IDPaths)
            {
                if (string.IsNullOrEmpty(path))
                    continue;

                foreach (Regex regex in regexes)
                {
                    Match match = regex.Match(path);
                    if (match.Success)
                    {
                        string common = match.Groups[1].Value;
                        if (other.IDPaths.Any(p => p.Contains(common)))
                        {
                            return true;
                        }
                    }
                }

            }
            return false;
        }

        public bool Matches(IEnumerable<VideoConfig> others)
        {
            foreach (VideoConfig other in others)
            {
                if (other.Matches(this))
                    return true;
            }
            return false;
        }
    }

    public enum SourceTypes
    {
        FPVFeed,
        Commentators,
        Launch = 3,
        FinishLine,
        PhotoBooth
    }

    public class VideoBounds
    {
        [System.ComponentModel.Browsable(false)]
        public string Channel { get; set; }

        [System.ComponentModel.Browsable(false)]
        public RectangleF RelativeSourceBounds { get; set; }

        [System.ComponentModel.Browsable(false)]
        public SourceTypes SourceType { get; set; }

        [Category("Overlay")]
        public string OverlayText { get; set; }

        [Category("Overlay")]
        public OverlayAlignment OverlayAlignment { get; set; }

        [Category("Other")]
        [DisplayName("Show during Races")]
        public bool ShowInGrid { get; set; }

        [Category("Other")]
        public bool Crop { get; set; }

        public VideoBounds()
        {
            Crop = false;
            ShowInGrid = false;
            Channel = "";
            RelativeSourceBounds = new RectangleF(0, 0, 1, 1);
            OverlayText = "";
            OverlayAlignment = OverlayAlignment.TopLeft;
            SourceType = SourceTypes.FPVFeed;
        }

        public VideoBounds Clone()
        {
            VideoBounds clone = new VideoBounds();
            clone.Crop = Crop;
            clone.ShowInGrid = ShowInGrid;
            clone.Channel = Channel;
            clone.RelativeSourceBounds = RelativeSourceBounds;
            clone.OverlayText = OverlayText;
            clone.OverlayAlignment = OverlayAlignment;
            clone.SourceType = SourceType;

            return clone;
        }
    }

    public static class ExtV
    {
        public static void GetSplits(this Splits splits, out int HorizontalSplits, out int VerticalSplits)
        {
            switch (splits)
            {
                default:
                case Splits.Custom:
                case Splits.SingleChannel:
                    HorizontalSplits = 1;
                    VerticalSplits = 1;
                    break;
                case Splits.TwoByTwo:
                    HorizontalSplits = 2;
                    VerticalSplits = 2;
                    break;
                case Splits.ThreeByTwo:
                    HorizontalSplits = 3;
                    VerticalSplits = 2;
                    break;
                case Splits.ThreeByThree:
                    HorizontalSplits = 3;
                    VerticalSplits = 3;
                    break;
                case Splits.ThreeByFour:
                    HorizontalSplits = 3;
                    VerticalSplits = 4;
                    break;
                case Splits.FourByTwo:
                    HorizontalSplits = 4;
                    VerticalSplits = 2;
                    break;
                case Splits.FourByThree:
                    HorizontalSplits = 4;
                    VerticalSplits = 3;
                    break;
                case Splits.FourByFour:
                    HorizontalSplits = 4;
                    VerticalSplits = 4;
                    break;
            }
        }
    }

    public class ConditionalFrameworksAttribute : Attribute
    {
        public FrameWork[] FrameWorks { get; set; }
        public ConditionalFrameworksAttribute(params FrameWork[] frameWork)
        {
            this.FrameWorks = frameWork;
        }

        public bool Has(FrameWork frameWork)
        {
            return FrameWorks.Contains(frameWork);
        }
    }
}
