using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace Timing.Aruco
{
    /// <summary>
    /// Finds an FpvGateMarker (FGM) gate: a left and a right post marker of vertical stripes, or
    /// a round ring whose horizontal cut gives the same stripes. Ported from fgm/detector.py of
    /// https://github.com/chibaron/fpv-gate-marker (commit 474fc14); see docs/spec.md there.
    ///
    /// Copyright (c) 2026 chibaron, MIT License:
    /// Permission is hereby granted, free of charge, to any person obtaining a copy of this
    /// software and associated documentation files (the "Software"), to deal in the Software
    /// without restriction, including without limitation the rights to use, copy, modify, merge,
    /// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
    /// to whom the Software is furnished to do so, subject to the following conditions: The above
    /// copyright notice and this permission notice shall be included in all copies or
    /// substantial portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY
    /// OF ANY KIND, EXPRESS OR IMPLIED.
    ///
    /// Reads every LineStep-th row only, straight from the BGRA pixels, so it needs no OpenCV and
    /// costs well under the ArUco detector. Reports each post found (<see cref="MarkerKind.FgmLeft"/>
    /// / <see cref="MarkerKind.FgmRight"/>, for drawing) and, while the gate is in view, one
    /// <see cref="MarkerKind.FgmGate"/> - the gate comes into view when both posts are seen together
    /// with the gate's centre in the middle part of the frame (<see cref="FgmOptions.CenterPercent"/>;
    /// this ignores a gate only seen at the edge, far away or passed by), and stays in view until
    /// both are gone, so a post leaving the frame on the way through is not a pass.
    /// That state is why there must be one instance per channel.
    /// The settings come from <see cref="FgmOptions"/>; out-of-range values are clamped.
    /// </summary>
    public sealed class FgmMarkerDetector : IMarkerDetector
    {
        // Black/white widths from left to right (modules), starting with black. At least 1 module
        // of white outside.
        private static readonly int[] Left = { 3, 1, 1, 1, 1 };    // thick black on the outside (left)
        private static readonly int[] Right = { 1, 1, 1, 1, 3 };   // thick black on the outside (right)

        private const int MaxGap = 1;            // unreadable scan lines allowed in a vertical chain
        private const double MinHeight = 0.7;    // vertical extent at least this times the width (rejects OSD text)
        private const double PairGap = 0.2;      // left-right gap at least this times the FGM width
        private const double PairSize = 1.5;     // left/right width ratio within this factor

        private bool seen;

        // Per-row work buffers, sized to the frame width on first use.
        private byte[] gray = new byte[0];
        private byte[] blurred = new byte[0];
        private bool[] black = new bool[0];

        private struct Candidate
        {
            public int Row, X0, X1;
        }

        private sealed class Chain
        {
            public readonly List<int> Rows = new List<int>();
            public readonly List<int> X0 = new List<int>();
            public readonly List<int> X1 = new List<int>();
        }

        /// <summary>One post marker: a chain long enough to count.</summary>
        private struct Post
        {
            public Point2f[] Corners;
            public double Width, X0, X1;
        }

        public void Detect(DetectionFrame frame, MarkerDetectorOptions options, List<MarkerDetection> into)
        {
            int w = frame.Width;
            int h = frame.Height;
            FgmOptions o = options?.Fgm ?? new FgmOptions();
            int lineStep = Math.Max(1, o.LineStep);
            int minLines = Math.Max(1, o.MinLines);
            double tolerance = Math.Max(0, o.Tolerance);
            double center = Math.Min(100, Math.Max(1, o.CenterPercent)) / 100.0;
            // The FGM's black part must be at least this wide (MinSizePercent of the height).
            double minWidth = h * Math.Max(0, o.MinSizePercent) / 100.0;

            var left = new List<Candidate>();
            var right = new List<Candidate>();
            var edges = new List<int>();

            int row = 0;
            for (int y = lineStep / 2; y < h; y += lineStep, row++)
            {
                Binarize(frame.Bgra, w, y);
                FindPatterns(row, w, minWidth, tolerance, edges, left, right);
            }

            List<Post> lefts = Chains(left, lineStep, minLines);
            List<Post> rights = Chains(right, lineStep, minLines);

            bool gate = false;
            foreach (var l in lefts)
            {
                foreach (var r in rights)
                {
                    if (IsGate(l, r, w, center)) { gate = true; break; }
                }
                if (gate) break;
            }

            if (gate)
                seen = true;
            else if (lefts.Count == 0 && rights.Count == 0)
                seen = false;

            foreach (var p in lefts) into.Add(ToDetection(MarkerKind.FgmLeft, p.Corners));
            foreach (var p in rights) into.Add(ToDetection(MarkerKind.FgmRight, p.Corners));

            // The gate's outline is everything found, so it follows the posts while one of them
            // has already left the frame.
            if (seen)
                into.Add(ToDetection(MarkerKind.FgmGate, Bounds(lefts, rights)));
        }

        public void Reset()
        {
            seen = false;
        }

        /// <summary>
        /// Binarizes row y against its local brightness (works when backlit too): gray as OpenCV's
        /// BGR2GRAY, a horizontal [1 4 6 4 1]/16 blur as GaussianBlur((5,1), 0), and black where
        /// that is under the row's moving mean - 5, the mean as blur((k,1), BORDER_REPLICATE).
        /// </summary>
        private void Binarize(byte[] bgra, int w, int y)
        {
            if (gray.Length != w)
            {
                gray = new byte[w];
                blurred = new byte[w];
                black = new bool[w];
            }

            int o = y * w * 4;
            for (int x = 0; x < w; x++, o += 4)
                gray[x] = (byte)((bgra[o] * 3735 + bgra[o + 1] * 19235 + bgra[o + 2] * 9798 + (1 << 14)) >> 15);

            for (int x = 0; x < w; x++)
            {
                int sum = gray[Reflect101(x - 2, w)] + 4 * gray[Reflect101(x - 1, w)] + 6 * gray[x]
                        + 4 * gray[Reflect101(x + 1, w)] + gray[Reflect101(x + 2, w)];
                blurred[x] = (byte)((sum + 8) >> 4);
            }

            int k = Math.Max(31, (w / 4) | 1);
            int half = k / 2;
            int window = 0;
            for (int i = -half; i <= half; i++)
                window += blurred[Clamp(i, w)];

            for (int x = 0; x < w; x++)
            {
                // k is odd, so the mean is never exactly half way and rounding needs no tie rule.
                int mean = (2 * window + k) / (2 * k);
                black[x] = blurred[x] < mean - 5;
                window += blurred[Clamp(x + half + 1, w)] - blurred[Clamp(x - half, w)];
            }
        }

        private static int Reflect101(int x, int w)
        {
            if (w == 1) return 0;
            if (x < 0) return -x;
            if (x >= w) return 2 * w - 2 - x;
            return x;
        }

        private static int Clamp(int x, int w)
        {
            return x < 0 ? 0 : (x >= w ? w - 1 : x);
        }

        /// <summary>
        /// Adds this row's runs that match <see cref="Left"/> / <see cref="Right"/>: black/white
        /// edges e0..e5 starting with black, at least minWidth wide, with white outside. A module
        /// is u = d / s with d = e4 - e0 (start of black to start of black, so robust to bleeding)
        /// and s the modules in it; "x within tolerance*u of a*u" is checked as
        /// |s*x - a*d| &lt;= tolerance*d, without dividing.
        /// </summary>
        private void FindPatterns(int row, int w, double minWidth, double tolerance, List<int> edges,
            List<Candidate> left, List<Candidate> right)
        {
            edges.Clear();
            for (int x = 1; x < w; x++)
            {
                if (black[x] != black[x - 1])
                    edges.Add(x);
            }

            const int n = 5;
            for (int i = 0; i + n < edges.Count; i++)
            {
                int e0 = edges[i];
                int en = edges[i + n];
                if (en - e0 < minWidth) continue;
                if (!black[e0]) continue;

                // White outside; the row ends count as white.
                int prev = e0 - (i > 0 ? edges[i - 1] : 0);
                int next = (i + n + 1 < edges.Count ? edges[i + n + 1] : w) - en;

                if (Matches(Left, edges, i, prev, next, tolerance))
                    left.Add(new Candidate { Row = row, X0 = e0, X1 = en });
                if (Matches(Right, edges, i, prev, next, tolerance))
                    right.Add(new Candidate { Row = row, X0 = e0, X1 = en });
            }
        }

        private static bool Matches(int[] pattern, List<int> edges, int i, int prev, int next, double tolerance)
        {
            int n = pattern.Length;
            int s = 0;
            for (int j = 0; j < n - 1; j++)
                s += pattern[j];

            int d = edges[i + n - 1] - edges[i];
            double tol = tolerance * d;

            if (s * prev < tol || s * next < tol)
                return false;

            // Start of black to the next start of black, and white to the next white: these do not
            // change when the black bleeds wider or narrower (the way barcodes are read).
            for (int j = 0; j < n - 1; j++)
            {
                int a = pattern[j] + pattern[j + 1];
                int x = edges[i + j + 2] - edges[i + j];
                if (Math.Abs(s * x - a * d) > tol)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Chains candidates that continue down the frame, in row then x order, and keeps the
        /// chains of at least minLines rows reaching <see cref="MinHeight"/> times their width.
        /// </summary>
        private static List<Post> Chains(List<Candidate> candidates, int lineStep, int minLines)
        {
            var chains = new List<Chain>();
            foreach (var c in candidates)
            {
                double cx = (c.X0 + c.X1) / 2.0;
                int width = c.X1 - c.X0;

                Chain best = null;
                foreach (var chain in chains)
                {
                    int last = chain.Rows.Count - 1;
                    int gap = c.Row - chain.Rows[last];
                    if (gap < 1 || gap > MaxGap + 1)
                        continue;

                    int pw = chain.X1[last] - chain.X0[last];
                    double ratio = (double)width / pw;

                    // The centre may shift by the scan line spacing so a tilted drone still reads it.
                    if (Math.Abs(cx - (chain.X0[last] + chain.X1[last]) / 2.0) <= lineStep * gap + width / 7.0
                        && ratio >= 0.7 && ratio <= 1.43)
                    {
                        best = chain;
                        break;
                    }
                }

                if (best == null)
                {
                    best = new Chain();
                    chains.Add(best);
                }
                best.Rows.Add(c.Row);
                best.X0.Add(c.X0);
                best.X1.Add(c.X1);
            }

            var posts = new List<Post>();
            foreach (var chain in chains)
            {
                int count = chain.Rows.Count;
                if (count < minLines)
                    continue;

                float y0 = lineStep / 2 + chain.Rows[0] * lineStep;
                float y1 = lineStep / 2 + chain.Rows[count - 1] * lineStep;

                double widthSum = 0, x0Sum = 0, x1Sum = 0;
                for (int i = 0; i < count; i++)
                {
                    widthSum += chain.X1[i] - chain.X0[i];
                    x0Sum += chain.X0[i];
                    x1Sum += chain.X1[i];
                }
                double width = widthSum / count;

                if (y1 - y0 + lineStep < MinHeight * width)
                    continue;

                posts.Add(new Post
                {
                    Corners = new[]
                    {
                        new Point2f(chain.X0[0], y0),
                        new Point2f(chain.X1[0], y0),
                        new Point2f(chain.X1[count - 1], y1),
                        new Point2f(chain.X0[count - 1], y1),
                    },
                    Width = width,
                    X0 = x0Sum / count,
                    X1 = x1Sum / count,
                });
            }
            return posts;
        }

        /// <summary>
        /// Whether a left and a right post look like one gate in front of the drone: similar widths,
        /// apart, and the gate's centre within the middle <paramref name="center"/> of the frame
        /// width <paramref name="w"/>. Rejects adjacent matches such as OSD characters, and gates only
        /// seen at the edge of the frame.
        /// </summary>
        private static bool IsGate(Post left, Post right, int w, double center)
        {
            double wl = left.Width, wr = right.Width;
            if (Math.Max(wl, wr) > PairSize * Math.Min(wl, wr))
                return false;
            if (right.X0 - left.X1 < PairGap * (wl + wr) / 2)
                return false;
            double cx = (left.X0 + left.X1 + right.X0 + right.X1) / 4;
            return Math.Abs(cx - w / 2.0) <= center * w / 2.0;
        }

        private static Point2f[] Bounds(List<Post> lefts, List<Post> rights)
        {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var list in new[] { lefts, rights })
            {
                foreach (var p in list)
                {
                    foreach (var c in p.Corners)
                    {
                        minX = Math.Min(minX, c.X); maxX = Math.Max(maxX, c.X);
                        minY = Math.Min(minY, c.Y); maxY = Math.Max(maxY, c.Y);
                    }
                }
            }
            return new[]
            {
                new Point2f(minX, minY), new Point2f(maxX, minY),
                new Point2f(maxX, maxY), new Point2f(minX, maxY),
            };
        }

        private static MarkerDetection ToDetection(MarkerKind kind, Point2f[] corners)
        {
            return new MarkerDetection
            {
                Kind = kind,
                Id = -1,
                Corners = corners,
                AreaPx = Area(corners),
                Source = DetectionSource.Original,
            };
        }

        private static double Area(Point2f[] pts)
        {
            double area = 0;
            for (int i = 0; i < pts.Length; i++)
            {
                var p1 = pts[i];
                var p2 = pts[(i + 1) % pts.Length];
                area += (p1.X * p2.Y) - (p2.X * p1.Y);
            }
            return Math.Abs(area) * 0.5;
        }

        public void Dispose()
        {
        }
    }
}
