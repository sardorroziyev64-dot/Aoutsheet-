using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    public class Issue
    {
        public string Kind;       // OVERLAP, CLOSE, DUPLICATE, DETAIL-STAR, MARKER-MISSING, MARKER-EXTRA, LEADER-DIR
        public ObjectId Id;
        public P At;
        public string Msg;
        public string Fix;        // what ASFIX did, or null if left
        public double R;          // marker radius (MARKER-MISSING)
    }

    public static class Checks
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static string F(double v) => v.ToString("0.###", Inv);
        static string Who(ObjectId id) => id.IsNull ? "?" : id.ObjectClass.DxfName + " " + id.Handle;

        // ---------- scale and regions ----------

        /// <summary>DIMLFAC used by most linear dimensions = the main view (0.5 for 2:1, 0.25 for 4:1).</summary>
        public static double MainLfac(Sheet s)
        {
            if (s.GeneratedScale > 0) return 1 / s.GeneratedScale;
            var g = s.Dims.Where(d => d.Kind == "LIN" && !d.InBlock).GroupBy(d => Math.Round(d.Lfac, 4)).OrderByDescending(x => x.Count()).FirstOrDefault();
            return g == null ? 1 : g.Key;
        }

        public static (P Min, P Max) MainRegion(Sheet s, double lfac)
        {
            if (s.GeneratedScale > 0 && Math.Abs(lfac - 1 / s.GeneratedScale) < .0001)
                return (s.GeneratedRegion.Min - new P(2, 2), s.GeneratedRegion.Max + new P(2, 2));
            var pts = s.Dims.Where(d => !d.InBlock && Math.Abs(d.Lfac - lfac) < 1e-4).SelectMany(d => new[] { d.A, d.B, d.TextPos }).ToList();
            if (pts.Count == 0) return (new P(0, 0), new P(0, 0));
            return (new P(pts.Min(p => p.X) - 5, pts.Min(p => p.Y) - 5), new P(pts.Max(p => p.X) + 5, pts.Max(p => p.Y) + 5));
        }

        static bool Inside(P p, (P Min, P Max) r) => p.X >= r.Min.X && p.X <= r.Max.X && p.Y >= r.Min.Y && p.Y <= r.Max.Y;

        // ---------- 1. text clearance ----------

        /// <summary>0 = clear, 1 = closer than the clearance, 2 = touching/overlapping. hit = what it runs into.</summary>
        public static int Level(Sheet s, TextItem t, out ObjectId hit, bool overlapOnly = false)
        {
            hit = ObjectId.Null;
            s.LeaderOfText.TryGetValue(t.Src, out var ownLeader);
            var grown = t.Box.Grow(Settings.ClearanceMm);
            var c = grown.Corners();
            double x0 = c.Min(p => p.X), x1 = c.Max(p => p.X), y0 = c.Min(p => p.Y), y1 = c.Max(p => p.Y);
            int worst = 0;
            foreach (var g in s.Segs)
            {
                if (g.MaxX < x0 || g.MinX > x1 || g.MaxY < y0 || g.MinY > y1) continue;
                if (Sheet.Same(g.Src, g.InBlk, t.Src, t.InBlk) || g.Src == ownLeader)
                {
                    // a dimension's own lines may run beside its text, never through it
                    if (t.Subject && t.Box.Hu > 0.3 && t.Box.Hv > 0.3 && new Obb(t.Box.C, t.Box.U, t.Box.Hu - 0.2, t.Box.Hv - 0.2).Hits(g.S)) { hit = g.Src; return 2; }
                    continue;
                }
                if (g.MaxX < x0 || g.MinX > x1 || g.MaxY < y0 || g.MinY > y1) continue;
                if (t.Box.Hits(g.S)) { hit = g.Src; return 2; }
                if (!overlapOnly && worst == 0 && grown.Hits(g.S)) { worst = 1; hit = g.Src; }
            }
            foreach (var o in s.Texts)
            {
                if (ReferenceEquals(o, t) || Sheet.Same(o.Src, o.InBlk, t.Src, t.InBlk) || o.Src == ownLeader) continue;
                if (t.Box.Overlaps(o.Box)) { hit = o.Src; return 2; }
                if (!overlapOnly && worst == 0 && grown.Overlaps(o.Box)) { worst = 1; hit = o.Src; }
            }
            return worst;
        }

        public static List<Issue> Clearance(Sheet s)
        {
            var res = new List<Issue>();
            foreach (var grp in s.Texts.Where(t => t.Subject).GroupBy(t => t.Src))
            {
                int worst = 0; ObjectId hit = ObjectId.Null; TextItem at = null;
                foreach (var t in grp)
                {
                    int l = Level(s, t, out var h);
                    if (l > worst) { worst = l; hit = h; at = t; }
                }
                if (worst == 0) continue;
                res.Add(new Issue
                {
                    Kind = worst == 2 ? "OVERLAP" : "CLOSE", Id = grp.Key, At = at.Box.C,
                    Msg = $"\"{Clean(at.Text)}\" ({Who(grp.Key)}) {(worst == 2 ? "touches" : "is closer than " + F(Settings.ClearanceMm) + " mm to")} {Who(hit)}"
                });
            }
            return res;
        }

        /// <summary>Every other text (title block, notes, texts inside blocks): must not touch lines or other text.</summary>
        public static List<Issue> TextOverlaps(Sheet s)
        {
            var res = new List<Issue>();
            var seen = new HashSet<string>();
            foreach (var t in s.Texts.Where(t => !t.Subject))
            {
                if (Level(s, t, out var hit, overlapOnly: true) < 2) continue;
                string key = t.Src.Handle + "|" + t.Box.C;
                if (!seen.Add(key)) continue;
                res.Add(new Issue
                {
                    Kind = "TEXT-OVERLAP", Id = t.InBlk ? ObjectId.Null : t.Src, At = t.Box.C,
                    Msg = $"\"{Clean(t.Text)}\" ({Who(t.Src)}{(t.InBlk ? ", inside a block" : "")}) runs into {Who(hit)}"
                });
            }
            return res;
        }

        static string Clean(string t) => (t ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        // ---------- 2. duplicate sizes ----------

        /// <summary>Linear dimensions in the same view measuring the same two levels along the same direction.</summary>
        public static List<Issue> Duplicates(Sheet s)
        {
            var res = new List<Issue>();
            var lin = s.Dims.Where(d => d.Kind == "LIN" && !d.InBlock).ToList();
            var dropped = new HashSet<ObjectId>();
            for (int i = 0; i < lin.Count; i++)
                for (int j = i + 1; j < lin.Count; j++)
                {
                    var a = lin[i]; var b = lin[j];
                    if (dropped.Contains(a.Id) || dropped.Contains(b.Id)) continue;
                    if (Math.Abs(a.Lfac - b.Lfac) > 1e-4 || Geo.LineAngle(a.Dir, b.Dir) > 0.5) continue;
                    var ax = a.Dir.Unit;
                    double a0 = Math.Min(a.A.Dot(ax), a.B.Dot(ax)), a1 = Math.Max(a.A.Dot(ax), a.B.Dot(ax));
                    double b0 = Math.Min(b.A.Dot(ax), b.B.Dot(ax)), b1 = Math.Max(b.A.Dot(ax), b.B.Dot(ax));
                    if (Math.Abs(a0 - b0) > 0.01 || Math.Abs(a1 - b1) > 0.01) continue;
                    // keep the toleranced one; otherwise the older (first) one
                    var keep = b.HasTol && !a.HasTol ? b : a;
                    var drop = ReferenceEquals(keep, a) ? b : a;
                    dropped.Add(drop.Id);
                    res.Add(new Issue
                    {
                        Kind = "DUPLICATE", Id = drop.Id, At = drop.TextPos,
                        Msg = $"{drop.Shown} (DIMENSION {drop.Handle}) measures the same two levels as {keep.Shown} (DIMENSION {keep.Handle}); keep {keep.Handle}"
                    });
                }
            return res;
        }

        // ---------- 1b. dimension format (ASME Y14.5) ----------

        static readonly System.Text.RegularExpressions.Regex SplitNumber = new System.Text.RegularExpressions.Regex(@"\d[ ,]\d{3}(?!\d)");

        /// <summary>Extension lines cut to a fixed length (they must reach the feature), more than three
        /// decimals, a decimal separator other than a point, and hand-typed values that look broken.</summary>
        public static List<Issue> Format(Sheet s)
        {
            var res = new List<Issue>();
            foreach (var d in s.Dims.Where(x => !x.InBlock && !x.InLegend))
            {
                var what = new List<string>();
                if (d.FixedExtension) what.Add("fixed-length extension lines that may not reach the feature");
                if (d.Decimals > 3) what.Add(d.Decimals + " decimals");
                if (d.Separator != '.' && d.Separator != '\0') what.Add("decimal separator '" + d.Separator + "'");
                if (what.Count > 0)
                    res.Add(new Issue { Kind = "FORMAT", Id = d.Id, At = d.TextPos, Msg = $"{d.Shown} ({d.Handle}): {string.Join(", ", what)}" });
                else if (SplitNumber.IsMatch(d.Text ?? ""))
                    res.Add(new Issue { Kind = "TYPED-VALUE", Id = d.Id, At = d.TextPos,
                        Msg = $"\"{d.Text}\" ({d.Handle}) is typed text with a space or comma inside a number; retype it as <> so AutoCAD measures it" });
            }
            return res;
        }

        // ---------- 2a. closed dimension chains (ASME Y14.5: no over-dimensioning) ----------

        /// <summary>A size in one view that is also the sum of a chain of other sizes in the same
        /// direction closes a loop. ASME Y14.5 allows only one of them without tolerance, shown as
        /// reference in parentheses. Id = the size to show as reference.</summary>
        public static List<Issue> ClosedLoops(Sheet s)
        {
            const double Snap = 0.01;   // drawing mm
            var res = new List<Issue>();
            var lin = s.Dims.Where(d => d.Kind == "LIN" && !d.InBlock && !d.InLegend && !d.Starred).ToList();
            var broken = new HashSet<ObjectId>();
            foreach (var view in lin.GroupBy(d => Math.Round(d.Lfac, 4)))
                foreach (var whole in view.OrderByDescending(d => d.Value))
                {
                    if (broken.Contains(whole.Id)) continue;
                    var ax = whole.Dir.Unit;
                    (double Lo, double Hi) Span(DimInfo d)
                    {
                        double a = d.A.Dot(ax), b = d.B.Dot(ax);
                        return (Math.Min(a, b), Math.Max(a, b));
                    }
                    var (lo, hi) = Span(whole);
                    var parts = view.Where(d => d.Id != whole.Id && !broken.Contains(d.Id) && Geo.LineAngle(d.Dir, ax) < 0.5)
                        .Select(d => (Dim: d, Span: Span(d)))
                        .Where(p => p.Span.Hi - p.Span.Lo > Snap && p.Span.Lo > lo - Snap && p.Span.Hi < hi + Snap && p.Span.Hi - p.Span.Lo < hi - lo - Snap)
                        .ToList();
                    List<DimInfo> Chain(double from, int depth)
                    {
                        if (Math.Abs(from - hi) < Snap) return new List<DimInfo>();
                        if (depth == 0) return null;
                        foreach (var p in parts.Where(p => Math.Abs(p.Span.Lo - from) < Snap).OrderByDescending(p => p.Span.Hi))
                        {
                            var rest = Chain(p.Span.Hi, depth - 1);
                            if (rest != null) { rest.Insert(0, p.Dim); return rest; }
                        }
                        return null;
                    }
                    var chain = Chain(lo, 8);
                    if (chain == null || chain.Count < 2) continue;
                    // Keep functional (toleranced) sizes: an untoleranced chain member becomes the reference;
                    // otherwise the overall size does.
                    var pick = whole.HasTol ? chain.Where(d => !d.HasTol).OrderBy(d => d.Value).FirstOrDefault() ?? whole : whole;
                    broken.Add(pick.Id);
                    res.Add(new Issue
                    {
                        Kind = "LOOP", Id = pick.Id, At = pick.TextPos,
                        Msg = $"{whole.Shown} ({whole.Handle}) = {string.Join(" + ", chain.Select(d => d.Shown))} closes a dimension loop; show {pick.Shown} ({pick.Handle}) as reference"
                    });
                }
            return res;
        }

        /// <summary>How many times this entity's own lines cross other lines (outline, other dimensions).</summary>
        public static int Crossings(Sheet s, ObjectId id)
        {
            int n = 0;
            foreach (var a in s.Segs.Where(g => g.Src == id))
                foreach (var b in s.Segs)
                {
                    if (b.Src == id || b.MaxX < a.MinX || b.MinX > a.MaxX || b.MaxY < a.MinY || b.MinY > a.MaxY) continue;
                    if (Geo.SegDist(a.S, b.S) < 1e-9 && Geo.PtSeg(a.S.A, b.S) > 1e-6 && Geo.PtSeg(a.S.B, b.S) > 1e-6) n++;
                }
            return n;
        }

        /// <summary>How many other model-space dimensions this dimension's strokes cross or run along (as DimensionLines counts them).</summary>
        public static int DimStrokeHits(Sheet s, ObjectId id)
        {
            var ids = new HashSet<ObjectId>(s.Dims.Where(d => !d.InBlock && d.Id != id).Select(d => d.Id));
            var mine = s.Segs.Where(g => g.Src == id).ToList();
            return s.Segs.Where(g => ids.Contains(g.Src)).GroupBy(g => g.Src)
                .Count(grp => (from a in mine from b in grp
                               where a.MinX <= b.MaxX + .001 && b.MinX <= a.MaxX + .001 && a.MinY <= b.MaxY + .001 && b.MinY <= a.MaxY + .001
                               select StrokeIntersection(a.S, b.S)).Any(x => x.HasValue));
        }

        /// <summary>Check strokes from different native dimensions, allowing their intended end contacts.</summary>
        public static List<Issue> DimensionLines(Sheet s)
        {
            var result = new List<Issue>();
            var ids = new HashSet<ObjectId>(s.Dims.Where(d => !d.InBlock).Select(d => d.Id));
            var strokes = s.Segs.Where(g => ids.Contains(g.Src)).GroupBy(g => g.Src).ToList();
            for (int i = 0; i < strokes.Count; i++)
                for (int j = i + 1; j < strokes.Count; j++)
                {
                    var conflict = (from a in strokes[i] from b in strokes[j]
                                    where a.MinX <= b.MaxX + .001 && b.MinX <= a.MaxX + .001 &&
                                          a.MinY <= b.MaxY + .001 && b.MinY <= a.MaxY + .001
                                    let at = StrokeIntersection(a.S, b.S)
                                    where at.HasValue select at).FirstOrDefault();
                    if (conflict.HasValue)
                        result.Add(new Issue { Kind = "DIM-LINE", Id = strokes[i].Key, At = conflict.Value,
                            Msg = $"{Who(strokes[i].Key)} and {Who(strokes[j].Key)} have crossing or coincident strokes at {conflict.Value}" });
                }
            return result;
        }

        internal static P? StrokeIntersection(Seg a, Seg b)
        {
            var u = a.B - a.A; var v = b.B - b.A; var w = b.A - a.A;
            double Cross(P x, P y) => x.X * y.Y - x.Y * y.X;
            double det = Cross(u, v);
            if (Math.Abs(det) <= 1e-8 * u.Len * v.Len)
            {
                if (Math.Abs(Cross(w, u.Unit)) > .001) return null;
                double x = w.Dot(u.Unit), y = (b.B - a.A).Dot(u.Unit);
                double start = Math.Max(0, Math.Min(x, y)), end = Math.Min(u.Len, Math.Max(x, y));
                if (end - start > .05) return a.A + u.Unit * ((start + end) / 2);
                return null;
            }
            double t = Cross(w, v) / det, q = Cross(w, u) / det;
            if (Math.Min(t, 1 - t) * u.Len > .02 && Math.Min(q, 1 - q) * v.Len > .02) return a.A + u * t;
            return null;
        }

        // ---------- 2b. repeated radii -> "2X R..." ----------

        static readonly System.Text.RegularExpressions.Regex CountRx = new System.Text.RegularExpressions.Regex(@"^\s*(\d+)\s*[XxХх]\s*");

        public static int CountOf(DimInfo d)
        {
            var m = CountRx.Match(d.Text ?? "");
            return m.Success ? int.Parse(m.Groups[1].Value) : 1;
        }

        /// <summary>Radius dimensions of the same size in the same view: one "nX R" is enough. Id = the one to keep; R = total count.</summary>
        public static List<(Issue Issue, List<DimInfo> Drop)> RepeatedRadii(Sheet s)
        {
            var res = new List<(Issue, List<DimInfo>)>();
            var groups = s.Dims.Where(d => d.Kind == "RAD" && !d.InBlock)
                .GroupBy(d => (Math.Round(d.Lfac, 4), Math.Round(d.Value, 3)));
            foreach (var g in groups)
            {
                // keep the copy whose leader stays outside the profile (fewest crossings), then the oldest
                var list = g.OrderByDescending(CountOf).ThenBy(d => Crossings(s, d.Id)).ThenBy(d => d.Handle.Length).ThenBy(d => d.Handle).ToList();
                if (list.Count < 2) continue;
                var keep = list[0]; var drop = list.Skip(1).ToList();
                int total = list.Sum(CountOf);
                res.Add((new Issue
                {
                    Kind = "REPEAT", Id = keep.Id, At = keep.TextPos, R = total,
                    Msg = $"R{F(keep.Value)} is dimensioned {list.Count} times ({string.Join(", ", list.Select(d => d.Handle))}); show once as {total}X R{F(keep.Value)} ({keep.Handle})"
                }, drop));
            }
            return res;
        }

        // ---------- 3. assembly detail: repeated sizes must be reference (*) ----------

        public static List<Issue> DetailStars(Sheet s, double mainLfac)
        {
            var res = new List<Issue>();
            if (Math.Abs(mainLfac - 1) < 1e-4) return res;
            var main = s.Dims.Where(d => !d.InBlock && Math.Abs(d.Lfac - mainLfac) < 1e-4 && d.Kind == "LIN").ToList();
            foreach (var d in s.Dims.Where(d => d.Kind == "LIN" && !d.InLegend &&
                (d.InBlock || Math.Abs(d.Lfac - 1) < 1e-4) && !d.Starred))
            {
                var m = main.FirstOrDefault(x => Math.Abs(x.Value - d.Value) < 0.0015 && (x.HasTol || x.Value >= 1.0));   // small assembly gaps (e.g. 0.254) stay as they are
                if (m == null) continue;
                res.Add(new Issue
                {
                    Kind = "DETAIL-STAR", Id = d.Id, At = d.TextPos,
                    Msg = $"{d.Shown} (DIMENSION {d.Handle}{(d.InBlock ? ", inside a block" : "")}) in the 1:1 assembly detail repeats {m.Shown} (DIMENSION {m.Handle}) of the main view; show it as reference ({F(d.Value)})"
                });
            }
            return res;
        }

        // ---------- 4. R0.254 marker circles (J0009 style) ----------

        public static List<Issue> Markers(Sheet s, double mainLfac)
        {
            var res = new List<Issue>();
            double r = Settings.UnspecifiedRadius / mainLfac;          // drawing radius of R0.254 in the main view
            var region = MainRegion(s, mainLfac);
            var need = new List<P>();
            foreach (var a in s.Arcs)
                if (Math.Abs(a.R - r) < 0.003 && Inside(a.Center, region) && !need.Any(p => P.Dist(p, a.Center) < 0.01))
                    need.Add(a.Center);
            var have = s.Circles.Where(c => Inside(c.C, region)).ToList();
            foreach (var p in need)
                if (!have.Any(c => P.Dist(c.C, p) < 0.01 && Math.Abs(c.R - r) < 0.003))
                    res.Add(new Issue { Kind = "MARKER-MISSING", At = p, R = r, Msg = $"R{F(Settings.UnspecifiedRadius)} corner at {p} has no marker circle" });
            foreach (var c in have)
                if (c.Layer == Settings.MarkerLayer && c.R <= 1.0 && !need.Any(p => P.Dist(c.C, p) < 0.01))
                    res.Add(new Issue { Kind = "MARKER-EXTRA", Id = c.Id, At = c.C, Msg = $"small circle r={F(c.R)} (CIRCLE {c.Id.Handle}) is not on an R{F(Settings.UnspecifiedRadius)} corner" });
            return res;
        }

        // ---------- 5. radius leaders point toward the arc centre ----------

        public static List<Issue> LeaderDirections(Sheet s)
        {
            var res = new List<Issue>();
            foreach (var l in s.Leaders)
            {
                ArcInfo best = null; double bestErr = 0.05;
                foreach (var a in s.Arcs)
                {
                    double err = Math.Abs(P.Dist(l.Tip, a.Center) - a.R);
                    if (err < bestErr) { bestErr = err; best = a; }
                }
                if (best == null) continue;
                double ang = Geo.LineAngle(l.Next - l.Tip, best.Center - l.Tip);
                if (ang > Settings.RadialLeaderMaxDeg)
                    res.Add(new Issue { Kind = "LEADER-DIR", Id = l.Id, At = l.Tip, Msg = $"leader {l.Id.Handle} meets the arc at {F(ang)}° off the radius; it should point toward the centre {best.Center}" });
            }
            return res;
        }

        // ---------- 6. tolerances vs H35.2 (information) ----------

        public static List<string> Tolerances(Sheet s, double mainLfac)
        {
            var lines = new List<string>();
            foreach (var d in s.Dims.Where(d => !d.InBlock && (d.HasTol || d.Kind == "RAD")).OrderBy(d => d.Value))
            {
                if (d.Kind == "RAD")
                {
                    double limit = H352.Radius(d.Value);
                    string band = double.IsNaN(limit) ? "no tabulated band; agree tolerance" : "±" + F(limit) + " (house rounding)";
                    lines.Add($"  R{F(d.Value),-8} drawing ±{(d.HasTol ? F(d.Tol) : "-"),-6} H35.2 T11.13 {band}   ({d.Handle})");
                }
                else if (d.Kind == "LIN")
                {
                    double m = H352.Metal(d.Value), sp = H352.Space(d.Value, 4);
                    lines.Add($"  {F(d.Value),-9} drawing ±{F(d.Tol),-6} H35.2 T11.2 lookup at this nominal: metal ±{(double.IsNaN(m) ? "n/a" : F(m))}, column 4 ±{(double.IsNaN(sp) ? "n/a" : F(sp))}   ({d.Handle})");
                }
            }
            return lines;
        }

        public static List<Issue> All(Sheet s, double lfac) =>
            Clearance(s).Concat(TextOverlaps(s)).Concat(DimensionLines(s)).Concat(Format(s)).Concat(Duplicates(s)).Concat(ClosedLoops(s)).Concat(RepeatedRadii(s).Select(x => x.Issue)).Concat(DetailStars(s, lfac)).Concat(Markers(s, lfac)).Concat(LeaderDirections(s)).ToList();
    }
}
