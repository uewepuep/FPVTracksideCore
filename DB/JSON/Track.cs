using RaceLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Tools;

namespace DB.JSON
{
    public class Track : DatabaseObjectT<RaceLib.Track>
    {
        public TrackElement[] TrackElements { get; set; }

        public string Name { get; set; }

        public float Length { get; set; }
        public int GridSize { get; set; }

        // From the website's track editor (see RaceLib.Track). Only written when there's something in them.
        public string Description { get; set; }
        public int? TargetLaps { get; set; }
        public string GateSize { get; set; }
        public float? TimeOfDay { get; set; }
        public TrackLaunch Launch { get; set; }

        public bool ShouldSerializeDescription() { return !string.IsNullOrEmpty(Description); }
        public bool ShouldSerializeTargetLaps() { return TargetLaps != null; }
        public bool ShouldSerializeGateSize() { return !string.IsNullOrEmpty(GateSize); }
        public bool ShouldSerializeTimeOfDay() { return TimeOfDay != null; }
        public bool ShouldSerializeLaunch() { return Launch != null; }

        // Tells the website this app knows element legs, so an element without any really has none (older apps
        // drop them, and the website puts them back)
        public int TrackFormat { get { return 2; } }

        public Track() 
        { 
            GridSize = 5;
        }

        public Track(RaceLib.Track t)
            :base(t)
        {
            ReflectionTools.Copy(t.TrackElements, out TrackElement[] temp);
            TrackElements = temp;

            if (t.Launch != null)
            {
                ReflectionTools.Copy(t.Launch.Elements, out TrackElement[] launchElements);
                Launch = new TrackLaunch()
                {
                    Pad = t.Launch.Pad == null ? null : new TrackPad() { X = t.Launch.Pad.X, Z = t.Launch.Pad.Z },
                    Elements = launchElements ?? new TrackElement[0]
                };
            }
        }

        public override RaceLib.Track GetRaceLibObject(ICollectionDatabase database)
        {
            RaceLib.Track t = base.GetRaceLibObject(database);

            ReflectionTools.Copy(TrackElements, out RaceLib.TrackElement[] temp);
            t.TrackElements = temp;

            if (Launch != null)
            {
                ReflectionTools.Copy(Launch.Elements, out RaceLib.TrackElement[] launchElements);
                t.Launch = new RaceLib.TrackLaunch()
                {
                    Pad = Launch.Pad == null ? null : new RaceLib.TrackPad() { X = Launch.Pad.X, Z = Launch.Pad.Z },
                    Elements = launchElements ?? new RaceLib.TrackElement[0]
                };
            }

            return t;
        }
    }

    public class TrackLaunch
    {
        public TrackPad Pad { get; set; }
        public TrackElement[] Elements { get; set; }

        public bool ShouldSerializePad() { return Pad != null; }
    }

    public class TrackPad
    {
        public float X { get; set; }
        public float Z { get; set; }
    }

    public class TrackElement
    {
        public RaceLib.TrackElement.ElementTypes ElementType { get; set; }

        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }

        public float Tilt { get; set; }
        public float Roll { get; set; }
        public float Scale { get; set; }

        // Per axis (width, height, depth); null on older tracks, which then use Scale
        public float? ScaleX { get; set; }
        public float? ScaleY { get; set; }
        public float? ScaleZ { get; set; }

        public float Rotation { get; set; }
        public bool Visible { get; set; }
        public bool Decorative { get; set; }

        public bool SplitEnd { get; set; }

        // Legs (see RaceLib.TrackElement): only written when they're not the type's default, so tracks without them
        // keep the same file and the same leaderboard hash on the website
        public string Legs { get; set; }
        public float LegLength { get; set; }
        public bool LegsStraightDown { get; set; }

        public bool ShouldSerializeLegs() { return Legs != null && Legs != RaceLib.TrackElement.DefaultLegs(ElementType); }
        public bool ShouldSerializeLegLength() { return Legs == "Length"; }
        public bool ShouldSerializeLegsStraightDown() { return LegsStraightDown; }

        public TrackElement()
        {
            Scale = 1;
            LegLength = 1;
        }

    }
}
