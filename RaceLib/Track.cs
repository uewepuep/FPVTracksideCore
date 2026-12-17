using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RaceLib
{
    public class Track : BaseObject, ICloneable
    {
        public TrackElement[] TrackElements { get; set; }

        public string Name { get; set; }

        public float Length { get; set; }

        public int GridSize { get; set; }

        // From the website's track editor. The app keeps them so they go back up with the track unchanged.
        public string Description { get; set; }
        public int? TargetLaps { get; set; }       // how many laps in a row the website's leaderboard times
        public string GateSize { get; set; }       // the size the website's editor adds gates at ("multigp", "multigp-champ", "aufpv")
        public float? TimeOfDay { get; set; }      // hours, 6 (sunrise) to 22 (night, sunset at 18): where the website puts the sun
        public TrackLaunch Launch { get; set; }    // where pilots start, and elements flown once on the way to gate 1

        public Track() 
        {
            TrackElements = new TrackElement[0];
            GridSize = 5;
        }

        public object Clone()
        {
            return new Track()
            {
                Name = Name,
                Length = Length,
                TrackElements = TrackElements.Select(x => (TrackElement)x.Clone()).ToArray(),
                GridSize = GridSize,
                Description = Description,
                TargetLaps = TargetLaps,
                GateSize = GateSize,
                TimeOfDay = TimeOfDay,
                Launch = (TrackLaunch)Launch?.Clone()
            };
        }

        public override bool Equals(object obj)
        {
            Track other = obj as Track;
            if (other == null) 
                return false;

            return ID.Equals(other.ID);
        }
    }

    // The website's launch run: the pad pilots take off from (X and Z, on the ground) and elements flown once on the
    // way to gate 1. Not part of the lap.
    public class TrackLaunch : ICloneable
    {
        public TrackPad Pad { get; set; }
        public TrackElement[] Elements { get; set; }

        public TrackLaunch()
        {
            Elements = new TrackElement[0];
        }

        public object Clone()
        {
            return new TrackLaunch()
            {
                Pad = Pad == null ? null : new TrackPad() { X = Pad.X, Z = Pad.Z },
                Elements = (Elements ?? new TrackElement[0]).Select(x => (TrackElement)x.Clone()).ToArray()
            };
        }
    }

    public class TrackPad
    {
        public float X { get; set; }
        public float Z { get; set; }
    }

    public class TrackElement: ICloneable
    {
        public enum ElementTypes
        {
            Invalid,
            Gate,
            Flag,
            Dive,
            Up,
            Wall    // a plain panel, always decorative
        }

        public ElementTypes ElementType { get; set; }

        public Vector3 Position;
        public bool SplitEnd { get; set; }

        public float Tilt { get; set; }
        public float Roll { get; set; }

        public float Rotation { get; set; }
        public bool Visible { get; set; }
        public bool Decorative { get; set; }

        // Legs: poles down to the ground or a set length (the website's ElementLegs). "None", "Ground" or "Length"; null is
        // the type's default (dives and ups stand on legs to the ground, everything else has none). LegLength is metres,
        // for "Length". LegsStraightDown drops them plumb instead of leaning with the element.
        public string Legs { get; set; }
        public float LegLength { get; set; }
        public bool LegsStraightDown { get; set; }

        public static string DefaultLegs(ElementTypes type)
        {
            return type == ElementTypes.Dive || type == ElementTypes.Up ? "Ground" : "None";
        }

        // Only written when they're not the default: a new field on every element would change every track's
        // leaderboard hash on the website
        public bool ShouldSerializeLegs() { return Legs != null && Legs != DefaultLegs(ElementType); }
        public bool ShouldSerializeLegLength() { return Legs == "Length"; }
        public bool ShouldSerializeLegsStraightDown() { return LegsStraightDown; }

        // So we don't have to reference vector3 in db.
        public float X { get { return Position.X; } set { Position.X = value; } }
        public float Y { get { return Position.Y; } set { Position.Y = value; } }
        public float Z { get { return Position.Z; } set { Position.Z = value; } }

        public float Scale { get; set; }

        // Per axis: width, height, depth. Null (older tracks) means use Scale for that axis.
        public float? ScaleX { get; set; }
        public float? ScaleY { get; set; }
        public float? ScaleZ { get; set; }

        public Vector3 GetScale()
        {
            return new Vector3(ScaleX ?? Scale, ScaleY ?? Scale, ScaleZ ?? Scale);
        }

        public TrackElement()
        {
            Scale = 1.0f;
            LegLength = 1.0f;
            Visible = true;
            ElementType = ElementTypes.Gate;
        }

        public IEnumerable<Vector3> GetFlightPath()
        {
            Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.Up, MathHelper.ToRadians(Rotation));

            Vector3 scale = GetScale();
            foreach (Vector3 v in GetLocalFlightPath())
            {
                yield return Position + Vector3.Transform(v * scale, rotation);
            }
        }

        public IEnumerable<Vector3> GetLocalFlightPath()
        {
            switch (ElementType) 
            {
                case ElementTypes.Gate:
                    yield return new Vector3(0, 1, 0);
                    break;

                case ElementTypes.Flag:
                    yield return new Vector3(0, 1, 1);
                    break;

                case ElementTypes.Dive:
                    yield return new Vector3(0, 3, 0);
                    yield return new Vector3(0, 1, 1);
                    break;

                case ElementTypes.Up:
                    yield return new Vector3(0, 1, 1);
                    yield return new Vector3(0, 3, 0);
                    break;
            }
        }

        public override string ToString()
        {
            return ElementType.ToString();
        }

        public object Clone()
        {
            return new TrackElement()
            {
                ElementType = ElementType,
                Position = Position,
                SplitEnd = SplitEnd,
                Tilt = Tilt,
                Roll = Roll,
                Rotation = Rotation,
                Visible = Visible,
                Decorative = Decorative,
                Scale = Scale,
                ScaleX = ScaleX,
                ScaleY = ScaleY,
                ScaleZ = ScaleZ,
                Legs = Legs,
                LegLength = LegLength,
                LegsStraightDown = LegsStraightDown,
            };
        }
    }
}
