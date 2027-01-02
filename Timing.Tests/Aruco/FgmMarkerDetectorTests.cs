using System.Collections.Generic;
using System.Linq;
using Timing.Aruco;
using Xunit;

namespace Timing.Tests.Aruco
{
    public class FgmMarkerDetectorTests
    {
        private const int Width = 480;
        private const int Height = 360;
        private const int Module = 6;          // pixels per module: a 42 px wide post
        private const int Top = 100;
        private const int PostHeight = 16 * Module;

        private static readonly int[] Left = { 3, 1, 1, 1, 1 };
        private static readonly int[] Right = { 1, 1, 1, 1, 3 };

        private static byte[] White()
        {
            var bgra = new byte[Width * Height * 4];
            for (int i = 0; i < bgra.Length; i++)
                bgra[i] = 255;
            return bgra;
        }

        /// <summary>Draws a post's stripes, black first, from x for PostHeight rows.</summary>
        private static void DrawPost(byte[] bgra, int x, int[] pattern, int top = Top, int module = Module)
        {
            bool isBlack = true;
            foreach (int modules in pattern)
            {
                int w = modules * module;
                if (isBlack)
                {
                    for (int y = top; y < top + 16 * module; y++)
                    {
                        for (int px = x; px < x + w; px++)
                        {
                            int o = (y * Width + px) * 4;
                            bgra[o] = bgra[o + 1] = bgra[o + 2] = 0;
                        }
                    }
                }
                x += w;
                isBlack = !isBlack;
            }
        }

        private static byte[] Gate(bool left = true, bool right = true)
        {
            byte[] bgra = White();
            if (left) DrawPost(bgra, 60, Left);
            if (right) DrawPost(bgra, 360, Right);
            return bgra;
        }

        private static List<MarkerDetection> Detect(FgmMarkerDetector detector, byte[] bgra, FgmOptions fgm = null)
        {
            var found = new List<MarkerDetection>();
            using (var frame = new DetectionFrame(bgra, Width, Height, null))
                detector.Detect(frame, new MarkerDetectorOptions { Fgm = fgm ?? new FgmOptions() }, found);
            return found;
        }

        private static List<MarkerDetection> Detect(FgmMarkerDetector detector, byte[] bgra, double minSizePercent)
        {
            return Detect(detector, bgra, new FgmOptions { MinSizePercent = minSizePercent });
        }

        private static int Count(List<MarkerDetection> found, MarkerKind kind)
        {
            return found.Count(d => d.Kind == kind);
        }

        [Fact]
        public void BothPosts_AreFoundAndMakeAGate()
        {
            var found = Detect(new FgmMarkerDetector(), Gate());

            Assert.Equal(1, Count(found, MarkerKind.FgmLeft));
            Assert.Equal(1, Count(found, MarkerKind.FgmRight));
            Assert.Equal(1, Count(found, MarkerKind.FgmGate));
            Assert.All(found, d => Assert.Equal(-1, d.Id));

            var l = found.Single(d => d.Kind == MarkerKind.FgmLeft).Corners;
            Assert.InRange(l[0].X, 59, 61);          // left edge of the first black
            Assert.InRange(l[1].X, 60 + 7 * Module - 1, 60 + 7 * Module + 1);
            Assert.InRange(l[0].Y, Top, Top + 4);
            Assert.InRange(l[2].Y, Top + PostHeight - 4, Top + PostHeight);
        }

        [Fact]
        public void Gate_StaysInViewUntilBothPostsAreGone()
        {
            var detector = new FgmMarkerDetector();

            Assert.Equal(1, Count(Detect(detector, Gate()), MarkerKind.FgmGate));

            // Flying through: the left post leaves the frame first.
            var oneSide = Detect(detector, Gate(left: false));
            Assert.Equal(1, Count(oneSide, MarkerKind.FgmRight));
            Assert.Equal(1, Count(oneSide, MarkerKind.FgmGate));

            Assert.Empty(Detect(detector, White()));
        }

        [Fact]
        public void OnePost_FromNothing_IsNotAGate()
        {
            var found = Detect(new FgmMarkerDetector(), Gate(right: false));

            Assert.Equal(1, Count(found, MarkerKind.FgmLeft));
            Assert.Equal(0, Count(found, MarkerKind.FgmGate));
        }

        [Fact]
        public void Reset_ForgetsTheGate()
        {
            var detector = new FgmMarkerDetector();
            Detect(detector, Gate());

            detector.Reset();

            Assert.Equal(0, Count(Detect(detector, Gate(left: false)), MarkerKind.FgmGate));
        }

        [Fact]
        public void PostsTooCloseTogether_AreNotAGate()
        {
            // Side by side like OSD characters: 4 px apart, under 0.2 post widths (8.4 px).
            byte[] bgra = White();
            DrawPost(bgra, 196, Left);
            DrawPost(bgra, 242, Right);

            var found = Detect(new FgmMarkerDetector(), bgra);

            Assert.Equal(1, Count(found, MarkerKind.FgmLeft));
            Assert.Equal(1, Count(found, MarkerKind.FgmRight));
            Assert.Equal(0, Count(found, MarkerKind.FgmGate));
        }

        [Fact]
        public void ShortStripes_AreRejected()
        {
            // Two scan lines tall: shorter than MinLines and than 0.7 x the width.
            byte[] bgra = White();
            bool isBlack = true;
            int x = 60;
            foreach (int modules in Left)
            {
                int w = modules * Module;
                if (isBlack)
                {
                    for (int y = Top; y < Top + 8; y++)
                        for (int px = x; px < x + w; px++)
                        {
                            int o = (y * Width + px) * 4;
                            bgra[o] = bgra[o + 1] = bgra[o + 2] = 0;
                        }
                }
                x += w;
                isBlack = !isBlack;
            }

            Assert.Empty(Detect(new FgmMarkerDetector(), bgra));
        }

        [Fact]
        public void TooSmallPosts_AreIgnored()
        {
            // 2 px modules: 14 px drawn (about 16 px measured), under 5% of the 360 px frame height.
            byte[] bgra = White();
            DrawPost(bgra, 60, Left, module: 2);
            DrawPost(bgra, 360, Right, module: 2);

            Assert.Empty(Detect(new FgmMarkerDetector(), bgra, minSizePercent: 5.0));
        }

        [Fact]
        public void MinSize_IsTheSetting()
        {
            // 3 px modules: 21 px drawn, measured 23 px (6.4% of the height) as the blur bleeds the black.
            byte[] bgra = White();
            DrawPost(bgra, 60, Left, module: 3);
            DrawPost(bgra, 360, Right, module: 3);

            Assert.Equal(1, Count(Detect(new FgmMarkerDetector(), bgra, minSizePercent: 5.0), MarkerKind.FgmGate));
            Assert.Empty(Detect(new FgmMarkerDetector(), bgra, minSizePercent: 7.0));
        }

        [Fact]
        public void Defaults_AreThoseOfFpvGateMarker()
        {
            var o = new FgmOptions();
            Assert.Equal(4.0, o.MinSizePercent);
            Assert.Equal(0.35, o.Tolerance);
            Assert.Equal(4, o.LineStep);
            Assert.Equal(3, o.MinLines);
            Assert.Equal(1.5, o.PairSize);
            Assert.Equal(33.33, o.CenterPercent);

            var s = new ArucoTimingSettings();
            Assert.Equal(4.0f, s.FgmMinSizePercent);
            Assert.Equal(0.35f, s.FgmTolerance);
            Assert.Equal(4, s.FgmLineStep);
            Assert.Equal(3, s.FgmMinLines);
            Assert.Equal(1.5f, s.FgmPairSize);
            Assert.Equal(33.33f, s.FgmCenterPercent);
        }

        [Fact]
        public void GateAtTheEdge_IsNotInView_UnlessGateCenterAllowsIt()
        {
            // Both posts at the left of the frame: the gate's centre is at x 87, 153 px from the
            // middle, outside the middle third (80 px either side).
            byte[] bgra = White();
            DrawPost(bgra, 8, Left);
            DrawPost(bgra, 124, Right);

            var found = Detect(new FgmMarkerDetector(), bgra);
            Assert.Equal(1, Count(found, MarkerKind.FgmLeft));
            Assert.Equal(1, Count(found, MarkerKind.FgmRight));
            Assert.Equal(0, Count(found, MarkerKind.FgmGate));

            Assert.Equal(1, Count(Detect(new FgmMarkerDetector(), bgra, new FgmOptions { CenterPercent = 100 }), MarkerKind.FgmGate));
        }

        [Fact]
        public void GateAtAnAngle_IsInView_WhenPairSizeAllowsIt()
        {
            // The right post is nearer: 10 px modules against 5, about twice as wide.
            byte[] bgra = White();
            DrawPost(bgra, 130, Left, module: 5);
            DrawPost(bgra, 290, Right, module: 10);

            var found = Detect(new FgmMarkerDetector(), bgra);
            Assert.Equal(1, Count(found, MarkerKind.FgmLeft));
            Assert.Equal(1, Count(found, MarkerKind.FgmRight));
            Assert.Equal(0, Count(found, MarkerKind.FgmGate));

            Assert.Equal(1, Count(Detect(new FgmMarkerDetector(), bgra, new FgmOptions { PairSize = 2.5 }), MarkerKind.FgmGate));
        }

        [Fact]
        public void MinLines_IsTheSetting()
        {
            // 16 modules tall = 96 px = 24 scan lines at the default step of 4.
            Assert.Equal(1, Count(Detect(new FgmMarkerDetector(), Gate(), new FgmOptions { MinLines = 24 }), MarkerKind.FgmGate));
            Assert.Empty(Detect(new FgmMarkerDetector(), Gate(), new FgmOptions { MinLines = 30 }));
        }

        [Fact]
        public void OutOfRangeSettings_AreClamped()
        {
            var fgm = new FgmOptions { LineStep = 0, MinLines = 0, Tolerance = -1, PairSize = 0, CenterPercent = 0 };
            // Clamped to step 1, 1 line, tolerance 0 (exact stripes, as drawn), equal posts and the middle 1%.
            Detect(new FgmMarkerDetector(), Gate(), fgm);
        }

        [Fact]
        public void BlackFrame_FindsNothing()
        {
            Assert.Empty(Detect(new FgmMarkerDetector(), new byte[Width * Height * 4]));
        }
    }
}
