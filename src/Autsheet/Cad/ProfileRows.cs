using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>Slanted straight faces of one angle to the horizontal: one angle callout ("nX" when repeated).</summary>
    public sealed class ProfileAngle
    {
        public double Degrees { get; internal set; }
        /// <summary>Face end points (source mm) and the face's void-side normal.</summary>
        public List<(Point2d A, Point2d B, P Void)> Faces { get; } = new List<(Point2d, Point2d, P)>();
        /// <summary>Distinct faces: pieces of one straight face split by a notch count once.</summary>
        public int Count { get; internal set; }
    }

    /// <summary>J0010-style location sizes that make the section complete (ASME Y14.5: every feature
    /// located): heights of every flat and corner level from datum A (the base), widths between
    /// mirrored faces of a symmetric section (or positions from the left edge when it is not
    /// symmetric), and the angles of slanted faces. Rounded corners are located at their virtual
    /// sharp, the intersection of the two straight faces.</summary>
    public static class ProfileRows
    {
        const double Merge = 0.02;        // levels closer than this (mm) are one level
        const double MinFace = 0.3;       // shorter straight faces do not create a level
        const int MaxHeights = 10, MaxWidths = 8;

        sealed class Level
        {
            public double At;                     // y for heights, x for widths
            public double Weight;                 // length of the faces that create it
            public List<P> Points = new List<P>();
        }

        public static List<ProfileDimensionFeature> Locations(ProfileGeometry geometry)
        {
            var loops = Read(geometry, out var outer);
            var g = geometry.Bounds;
            double x0 = g.MinPoint.X, x1 = g.MaxPoint.X, y0 = g.MinPoint.Y, y1 = g.MaxPoint.Y, cx = (x0 + x1) / 2;
            var heights = new List<Level>(); var columns = new List<Level>();
            foreach (var loop in loops)
                for (int i = 0; i < loop.Count; i++)
                {
                    var (a, b, arc, _) = loop[i];
                    if (arc) continue;
                    var d = b - a; double len = d.Len;
                    if (len < MinFace) continue;
                    if (Math.Abs(d.Y) <= 1e-6 * len) { Add(heights, a.Y, len, a); Add(heights, a.Y, 0, b); }
                    else if (Math.Abs(d.X) <= 1e-6 * len) { Add(columns, a.X, len, a); Add(columns, a.X, 0, b); }
                    // a straight face meeting the next straight face through rounded corners: locate the virtual sharp
                    var next = NextStraight(loop, i, out bool adjacent);
                    if (next.HasValue && !Parallel(d, next.Value.B - next.Value.A) && (Slanted(d) || Slanted(next.Value.B - next.Value.A)))
                    {
                        // a sharp corner is its own location; a rounded one is located at its virtual sharp
                        var q = adjacent ? b : Intersect(a, b, next.Value.A, next.Value.B);
                        if (q.HasValue && P.Dist(q.Value, b) < 6)
                        {
                            Add(heights, q.Value.Y, len * .5, q.Value);
                            Add(columns, q.Value.X, len * .5, q.Value);
                        }
                    }
                }
            var result = new List<ProfileDimensionFeature>();

            // Heights from datum A (the base): witness from the lowest point nearest the level's side.
            var bottom = loops.SelectMany(l => l.Select(s => s.A)).Where(p => Math.Abs(p.Y - y0) < 1e-4).ToList();
            if (bottom.Count > 0)
            {
                P left = bottom.OrderBy(p => p.X).First(), right = bottom.OrderBy(p => -p.X).First();
                foreach (var h in heights.Where(h => h.At > y0 + Merge && h.At < y1 - Merge)
                    .OrderByDescending(h => h.Weight).Take(MaxHeights))
                {
                    var lo = h.Points.OrderBy(p => p.X).First(); var hi = h.Points.OrderBy(p => -p.X).First();
                    result.Add(Feature(ProfileFeatureAxis.Vertical, h.At - y0, 58, "Height from datum A (base)",
                        new[] { (right, hi), (left, lo), (right, lo), (left, hi) }));
                }
            }

            // Horizontal positions: widths between mirrored faces of a symmetric section, else from the left edge.
            bool symmetric = Symmetric(loops, cx);
            if (symmetric)
            {
                foreach (var c in columns.Where(c => c.At < cx - Merge && c.At > x0 + Merge).OrderByDescending(c => c.Weight))
                {
                    var mirror = columns.FirstOrDefault(m => Math.Abs(m.At - (2 * cx - c.At)) < Merge);
                    if (mirror == null) continue;
                    var pairs = c.Points.SelectMany(p => mirror.Points.Where(m => Math.Abs(m.Y - p.Y) < Merge).Select(m => (p, m)))
                        .OrderBy(t => t.p.Y).ToList();
                    if (pairs.Count == 0) continue;
                    var top = pairs.Last(); var low = pairs.First();
                    result.Add(Feature(ProfileFeatureAxis.Horizontal, 2 * (cx - c.At), 57, "Width between mirrored faces (symmetric section)",
                        new[] { (top.p, top.m), (low.p, low.m) }));
                    if (result.Count(f => f.Axis == ProfileFeatureAxis.Horizontal) >= MaxWidths) break;
                }
            }
            else
            {
                var leftmost = loops.SelectMany(l => l.Select(s => s.A)).Where(p => Math.Abs(p.X - x0) < 1e-4).ToList();
                if (leftmost.Count > 0)
                {
                    P lowLeft = leftmost.OrderBy(p => p.Y).First(), highLeft = leftmost.OrderBy(p => -p.Y).First();
                    foreach (var c in columns.Where(c => c.At > x0 + Merge && c.At < x1 - Merge)
                        .OrderByDescending(c => c.Weight).Take(MaxWidths))
                    {
                        var lo = c.Points.OrderBy(p => p.Y).First(); var hi = c.Points.OrderBy(p => -p.Y).First();
                        result.Add(Feature(ProfileFeatureAxis.Horizontal, c.At - x0, 57, "Position from the left edge",
                            new[] { (highLeft, hi), (lowLeft, lo) }));
                    }
                }
            }
            return result;
        }

        public static List<ProfileAngle> Angles(ProfileGeometry geometry)
        {
            var loops = Read(geometry, out _);
            var list = new List<ProfileAngle>();
            foreach (var loop in loops)
                foreach (var (a, b, arc, voidRight) in loop.Select(s => (s.A, s.B, s.Arc, s.VoidRight)))
                {
                    if (arc) continue;
                    var d = b - a;
                    if (d.Len < 1.5 || !Slanted(d)) continue;
                    double deg = Math.Atan(Math.Abs(d.Y) / Math.Abs(d.X)) * 180 / Math.PI;
                    if (deg < 5 || deg > 85) continue;
                    var u = d.Unit;
                    var n = voidRight ? new P(u.Y, -u.X) : new P(-u.Y, u.X);
                    var group = list.FirstOrDefault(x => Math.Abs(x.Degrees - deg) < .01);
                    if (group == null) { group = new ProfileAngle { Degrees = deg }; list.Add(group); }
                    bool sameLine = group.Faces.Any(f =>
                    {
                        var fa = new P(f.A.X, f.A.Y); var fu = (new P(f.B.X, f.B.Y) - fa).Unit;
                        var w = a - fa;
                        return Math.Abs(fu.X * u.Y - fu.Y * u.X) < 1e-6 && Math.Abs(w.X * fu.Y - w.Y * fu.X) < .01;
                    });
                    if (!sameLine) group.Count++;
                    group.Faces.Add((new Point2d(a.X, a.Y), new Point2d(b.X, b.Y), n));
                }
            return list.OrderByDescending(x => x.Faces.Sum(f => f.A.GetDistanceTo(f.B))).ToList();
        }

        // ---------- geometry ----------

        static List<List<(P A, P B, bool Arc, bool VoidRight)>> Read(ProfileGeometry geometry, out int outer)
        {
            var loops = new List<List<(P, P, bool, bool)>>();
            outer = -1; double best = -1;
            for (int k = 0; k < geometry.Loops.Count; k++)
            {
                var pl = geometry.Loops[k];
                double area = Math.Abs(pl.Area);
                if (area > best) { best = area; outer = k; }
            }
            for (int k = 0; k < geometry.Loops.Count; k++)
            {
                var pl = geometry.Loops[k]; int n = pl.NumberOfVertices;
                double signed = 0;
                for (int i = 0; i < n; i++)
                {
                    var p = pl.GetPoint2dAt(i); var q = pl.GetPoint2dAt((i + 1) % n);
                    signed += p.X * q.Y - q.X * p.Y;
                }
                // Outer loop: material on the left of a counter-clockwise loop, so the void is on the right.
                bool voidRight = k == outer ? signed > 0 : signed < 0;
                var segs = new List<(P, P, bool, bool)>();
                for (int i = 0; i < n; i++)
                {
                    var p = pl.GetPoint2dAt(i); var q = pl.GetPoint2dAt((i + 1) % n);
                    if (p.GetDistanceTo(q) < 1e-7) continue;
                    segs.Add((new P(p.X, p.Y), new P(q.X, q.Y), Math.Abs(pl.GetBulgeAt(i)) > 1e-9, voidRight));
                }
                loops.Add(segs);
            }
            return loops;
        }

        static (P A, P B)? NextStraight(List<(P A, P B, bool Arc, bool VoidRight)> loop, int i, out bool adjacent)
        {
            adjacent = false;
            for (int k = 1; k <= 3; k++)
            {
                var s = loop[(i + k) % loop.Count];
                if (!s.Arc) { adjacent = k == 1; return (s.A, s.B); }
            }
            return null;
        }

        static bool Slanted(P d) => Math.Abs(d.X) > 1e-6 * d.Len && Math.Abs(d.Y) > 1e-6 * d.Len;
        static bool Parallel(P u, P v) => Math.Abs(u.Unit.X * v.Unit.Y - u.Unit.Y * v.Unit.X) < 1e-6;

        static P? Intersect(P a, P b, P c, P d)
        {
            var u = b - a; var v = d - c;
            double det = u.X * v.Y - u.Y * v.X;
            if (Math.Abs(det) < 1e-12) return null;
            var w = c - a;
            double t = (w.X * v.Y - w.Y * v.X) / det;
            return a + u * t;
        }

        static void Add(List<Level> levels, double at, double weight, P point)
        {
            var l = levels.FirstOrDefault(x => Math.Abs(x.At - at) < Merge);
            if (l == null) { l = new Level { At = at }; levels.Add(l); }
            l.Weight += weight; l.Points.Add(point);
        }

        static bool Symmetric(List<List<(P A, P B, bool Arc, bool VoidRight)>> loops, double cx)
        {
            var pts = loops.SelectMany(l => l.Select(s => s.A)).ToList();
            return pts.Count > 0 && pts.All(p => pts.Any(q => Math.Abs(q.X - (2 * cx - p.X)) < .005 && Math.Abs(q.Y - p.Y) < .005));
        }

        static ProfileDimensionFeature Feature(ProfileFeatureAxis axis, double value, int priority, string description,
            IEnumerable<(P A, P B)> witnesses)
        {
            var w = witnesses.Select(t => (A: new Point2d(t.A.X, t.A.Y), B: new Point2d(t.B.X, t.B.Y))).ToArray();
            return new ProfileDimensionFeature
            {
                Kind = ProfileFeatureKind.Row, Axis = axis, A = w[0].A, B = w[0].B, Value = value, Priority = priority,
                Description = description, RepeatedAt = new[] { w[0].B }, Witnesses = w
            };
        }
    }
}
