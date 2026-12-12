using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>J0010-style geometric controls for a new profile, drawn to ASME Y14.5:
    /// datum feature A on the base face and a parallelism control "// 0.1 A" on the top face.
    /// J0010's profile control is not added: on a sheet whose sizes carry ± tolerances it would
    /// control the same surfaces twice, which Y14.5 does not allow (profile needs basic sizes).</summary>
    public static class Datums
    {
        public const double Parallelism = 0.1;
        const string Layer = "Dimensions";
        static readonly P X = new P(1, 0);
        static readonly Obb Limit = new Obb(new P(153, 190), X, 129, 96);   // same area as the main view dimensions

        struct Face { public P A, B; public double Y, Len; }

        /// <summary>Horizontal straight faces of the outer outline in sheet mm: material above (bottom) or below (top).</summary>
        static bool Faces(ProfileGeometry geometry, Point2d mainCentre, double scale, out List<Face> bottom, out List<Face> top)
        {
            bottom = new List<Face>(); top = new List<Face>();
            var outer = geometry.Loops.OrderByDescending(l => Math.Abs(l.Area)).FirstOrDefault();
            if (outer == null) return false;
            var g = geometry.Bounds;
            var source = new P((g.MinPoint.X + g.MaxPoint.X) / 2, (g.MinPoint.Y + g.MaxPoint.Y) / 2);
            var centre = new P(mainCentre.X, mainCentre.Y);
            P Map(Point2d p) => centre + (new P(p.X, p.Y) - source) * scale;

            // Outward normal of a straight edge: on a counter-clockwise loop it is to the right of the edge.
            double signed = 0;
            int n = outer.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                var a = outer.GetPoint2dAt(i); var b = outer.GetPoint2dAt((i + 1) % n);
                signed += a.X * b.Y - b.X * a.Y;
            }
            bool ccw = signed > 0;
            for (int i = 0; i < n; i++)
            {
                if (Math.Abs(outer.GetBulgeAt(i)) > 1e-9) continue;
                P a = Map(outer.GetPoint2dAt(i)), b = Map(outer.GetPoint2dAt((i + 1) % n));
                double len = P.Dist(a, b);
                // horizontal faces of 1 drawing mm or more: a short foot carries the datum on its extension line
                if (len < 1 || Math.Abs(b.Y - a.Y) > 1e-6 * len) continue;
                bool down = (b.X > a.X) == ccw;
                var f = new Face { A = a.X < b.X ? a : b, B = a.X < b.X ? b : a, Y = a.Y, Len = len };
                (down ? bottom : top).Add(f);
            }
            return true;
        }

        /// <summary>Datum A on the base. Placed before the dimensions, so that they route around it.</summary>
        public static string Base(Database db, Transaction tr, BlockTableRecord ms, ProfileGeometry geometry,
            Point2d mainCentre, double scale)
        {
            if (!Faces(geometry, mainCentre, scale, out var bottom, out _)) return "Datum A: no outline.";
            if (bottom.Count == 0) return "Datum A: the profile has no flat base face; add datums by hand if needed.";
            // Datum A is the base the heights are measured from: the lowest flat, the longest of those.
            double lowest = bottom.Min(f => f.Y);
            var baseFace = bottom.Where(f => f.Y < lowest + .01).OrderByDescending(f => Math.Round(f.Len, 3)).First();
            var scene = Sheet.Read(tr, db);
            int conflicts = PlaceDatum(db, tr, ms, scene, baseFace);
            return conflicts == 0 ? "Datum A placed on the base." :
                $"Datum A placed on the base at the least crowded spot ({conflicts} contact(s) with other items; check it).";
        }

        /// <summary>Parallelism to A on the top face, after the dimensions.</summary>
        public static string Parallel(Database db, Transaction tr, BlockTableRecord ms, ProfileGeometry geometry,
            Point2d mainCentre, double scale)
        {
            if (!Faces(geometry, mainCentre, scale, out _, out var top) || top.Count == 0)
                return "No flat top face for a parallelism control.";
            var topFace = top.OrderByDescending(f => Math.Round(f.Len, 3)).ThenByDescending(f => f.Y).First();
            var scene = Sheet.Read(tr, db);
            return PlaceParallelism(db, tr, ms, scene, topFace)
                ? $"Parallelism {Checks.F(Parallelism)} to A placed on the top face (check the value)."
                : "Parallelism to A: no clear place found; add it by hand.";
        }

        // ---------- datum feature symbol ----------

        /// <summary>ASME Y14.5 datum feature symbol, attached at the block origin and hanging below it:
        /// filled triangle on the surface, stem, 6 mm square with the letter.</summary>
        static ObjectId Symbol(Database db, Transaction tr, double stem)
        {
            string name = "AS-DATUM-A-" + Checks.F(stem);
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];
            table.UpgradeOpen();
            var def = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
            var id = table.Add(def); tr.AddNewlyCreatedDBObject(def, true);
            void Add(Entity e) { e.Layer = "0"; e.ColorIndex = 0; def.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
            Add(new Solid(new Point3d(-1.5, 0, 0), new Point3d(1.5, 0, 0), new Point3d(0, -2.6, 0), new Point3d(0, -2.6, 0)));
            Add(new Line(new Point3d(0, -2.6, 0), new Point3d(0, -stem, 0)));
            var box = new Polyline(4);
            box.AddVertexAt(0, new Point2d(-3, -stem), 0, 0, 0);
            box.AddVertexAt(1, new Point2d(3, -stem), 0, 0, 0);
            box.AddVertexAt(2, new Point2d(3, -stem - 6), 0, 0, 0);
            box.AddVertexAt(3, new Point2d(-3, -stem - 6), 0, 0, 0);
            box.Closed = true; Add(box);
            var letter = new DBText
            {
                TextString = "A", Height = Ansi.Text, TextStyleId = db.Textstyle,
                HorizontalMode = TextHorizontalMode.TextCenter, VerticalMode = TextVerticalMode.TextVerticalMid,
                Position = new Point3d(0, -stem - 3, 0), AlignmentPoint = new Point3d(0, -stem - 3, 0)
            };
            Add(letter); letter.AdjustAlignment(db);
            return id;
        }

        /// <summary>Returns the number of contacts at the chosen spot (0 = clear), or -1 when none is inside the view.</summary>
        static int PlaceDatum(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, Face face)
        {
            var spots = new List<(P At, P? From)>();
            if (face.Len >= 6)   // the 6 mm box hangs under the face itself only where the face is wide enough
                foreach (double t in new[] { .5, .35, .65, .2, .8, .1, .9 })
                    spots.Add((face.A + (face.B - face.A) * t, null));
            // or on an extension line of the base, beyond either end (1.5 mm gap from the outline)
            foreach (double reach in new[] { 6.0, 10, 14, 20, 26 })
            {
                spots.Add((face.B + X * reach, face.B + X * 1.5));
                spots.Add((face.A - X * reach, face.A - X * 1.5));
            }
            (P At, P? From, double Stem, List<Seg> Segs)? best = null; int bestConflicts = int.MaxValue;
            foreach (double stem in new[] { 6.0, 12, 18, 24 })
            {
                foreach (var (at, from) in spots)
                {
                    var segs = new List<Seg>
                    {
                        new Seg(at + new P(0, -2.6), at + new P(0, -stem)),
                        new Seg(at + new P(-3, -stem), at + new P(3, -stem)),
                        new Seg(at + new P(3, -stem), at + new P(3, -stem - 6)),
                        new Seg(at + new P(3, -stem - 6), at + new P(-3, -stem - 6)),
                        new Seg(at + new P(-3, -stem - 6), at + new P(-3, -stem))
                    };
                    var box = new Obb(at + new P(0, -stem - 3), X, 3, 3);
                    int conflicts = Conflicts(scene, segs, box);
                    if (from.HasValue)
                    {
                        // The extension line of the base may lie on the heights' own datum extension line
                        // (ASME: the symbol attaches to it); it must still not cross anything or touch text.
                        var ext = new Seg(from.Value, at + X * (at.X > face.B.X ? 2.5 : -2.5));
                        if (!Inside(ext.A) || !Inside(ext.B)) conflicts += 100;
                        conflicts += scene.Texts.Count(t => t.Box.Grow(Settings.ClearanceMm).Hits(ext));
                        conflicts += scene.Segs.Count(g => ProperCross(ext, g.S));
                        segs.Add(ext);
                    }
                    if (conflicts < bestConflicts) { best = (at, from, stem, segs); bestConflicts = conflicts; }
                    if (conflicts == 0) break;
                }
                if (bestConflicts == 0) break;
            }
            if (!best.HasValue || bestConflicts >= 100) return -1;
            var (bat, bfrom, bstem, bsegs) = best.Value;
            var br = new BlockReference(new Point3d(bat.X, bat.Y, 0), Symbol(db, tr, bstem)) { Layer = Layer };
            br.SetDatabaseDefaults(db); br.Layer = Layer; br.ColorIndex = 3;   // J0010 draws datums green
            ms.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);
            scene.Refresh(br, tr);
            if (bfrom.HasValue)
            {
                var ext = new Line(new Point3d(bfrom.Value.X, bfrom.Value.Y, 0), new Point3d(bsegs.Last().B.X, bsegs.Last().B.Y, 0));
                ext.SetDatabaseDefaults(db); ext.Layer = Layer;
                ms.AppendEntity(ext); tr.AddNewlyCreatedDBObject(ext, true);
                scene.Refresh(ext, tr);
            }
            return bestConflicts;
        }

        // ---------- parallelism control ----------

        static bool PlaceParallelism(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, Face face)
        {
            string text = "{\\Fgdt;f}%%v" + Checks.F(Parallelism) + "%%vA";
            var frame = new FeatureControlFrame(text, Point3d.Origin, Vector3d.ZAxis, Vector3d.XAxis);
            frame.SetDatabaseDefaults(db);
            frame.DimensionStyle = db.Dimstyle; frame.Layer = Layer;
            frame.Dimscale = 1; frame.Dimtxt = Ansi.Text; frame.Dimgap = Ansi.TextGap;
            ms.AppendEntity(frame); tr.AddNewlyCreatedDBObject(frame, true);
            Extents3d e;
            try { e = frame.GeometricExtents; }
            catch { frame.Erase(); return false; }
            // offsets of the frame's extents from its insertion point
            double left = e.MinPoint.X, right = e.MaxPoint.X, low = e.MinPoint.Y, high = e.MaxPoint.Y;
            double midY = (low + high) / 2, width = right - left, half = (high - low) / 2;

            foreach (double rise in new[] { 8.0, 13, 18, 24, 30 })
                foreach (double t in new[] { .5, .3, .7, .15, .85 })
                    foreach (int side in new[] { 1, -1 })
                    {
                        var tip = face.A + (face.B - face.A) * t;
                        var elbow = tip + new P(0, rise);
                        double frameNear = elbow.X + side * 3;                    // 3 mm shoulder to the frame
                        var c = new P(side > 0 ? frameNear + width / 2 : frameNear - width / 2, elbow.Y);
                        var box = new Obb(c, X, width / 2, half);
                        var segs = new List<Seg> { new Seg(tip, elbow), new Seg(elbow, new P(frameNear, elbow.Y)) };
                        segs.AddRange(Edges(box));
                        if (!Clear(scene, segs.Take(2).ToList(), box, extra: Edges(box))) continue;

                        frame.Location = new Point3d(c.X - width / 2 - left, c.Y - midY, 0);
                        frame.RecordGraphicsModified(true);
                        var leader = new Leader();
                        leader.SetDatabaseDefaults(db);
                        leader.AppendVertex(new Point3d(tip.X, tip.Y, 0));
                        leader.AppendVertex(new Point3d(elbow.X, elbow.Y, 0));
                        leader.AppendVertex(new Point3d(frameNear, elbow.Y, 0));
                        leader.DimensionStyle = db.Dimstyle; leader.Layer = Layer;
                        leader.Dimscale = 1; leader.Dimasz = Ansi.Arrow; leader.HasArrowHead = true;
                        ms.AppendEntity(leader); tr.AddNewlyCreatedDBObject(leader, true);
                        // associate the frame so ASFIX never moves it away from its leader
                        try { leader.Annotation = frame.ObjectId; leader.EvaluateLeader(); } catch { }
                        scene.LeaderOfText[frame.ObjectId] = leader.ObjectId;
                        scene.Refresh(frame, tr); scene.Refresh(leader, tr);
                        return true;
                    }
            frame.Erase();
            return false;
        }

        static IEnumerable<Seg> Edges(Obb b)
        {
            var c = b.Corners();
            for (int i = 0; i < c.Length; i++) yield return new Seg(c[i], c[(i + 1) % c.Length]);
        }

        /// <summary>Contacts of a symbol: lines it crosses, text it touches, lines within 1 mm of its box
        /// (100 when it leaves the view).</summary>
        static int Conflicts(Sheet scene, List<Seg> lines, Obb box)
        {
            if (lines.Any(s => !Inside(s.A) || !Inside(s.B))) return 100;
            var grown = box.Grow(Settings.ClearanceMm);
            int n = 0;
            foreach (var t in scene.Texts)
            {
                if (t.Box.Overlaps(grown)) n++;
                var near = t.Box.Grow(Settings.ClearanceMm);
                if (lines.Any(s => near.Hits(s))) n++;
            }
            foreach (var g in scene.Segs)
            {
                if (grown.Hits(g.S)) n++;
                if (lines.Any(s => Crosses(s, g.S))) n++;
            }
            return n;
        }

        /// <summary>The new lines cross nothing and stay off text; the box keeps 1 mm from lines and text.</summary>
        static bool Clear(Sheet scene, List<Seg> lines, Obb box, IEnumerable<Seg> extra = null)
        {
            var all = lines.Concat(extra ?? Enumerable.Empty<Seg>()).ToList();
            if (all.Any(s => !Inside(s.A) || !Inside(s.B))) return false;
            var grown = box.Grow(Settings.ClearanceMm);
            foreach (var t in scene.Texts)
            {
                if (t.Box.Overlaps(grown)) return false;
                var near = t.Box.Grow(Settings.ClearanceMm);
                if (all.Any(s => near.Hits(s))) return false;
            }
            foreach (var g in scene.Segs)
            {
                if (grown.Hits(g.S)) return false;
                if (lines.Any(s => Crosses(s, g.S))) return false;
            }
            return true;
        }

        static bool Inside(P p)
        {
            var d = p - Limit.C;
            return Math.Abs(d.Dot(Limit.U)) <= Limit.Hu && Math.Abs(d.Dot(Limit.V)) <= Limit.Hv;
        }

        /// <summary>Proper crossing or touching away from the new line's first 0.05 mm (its attachment end).</summary>
        static bool Crosses(Seg a, Seg b)
        {
            var u = a.B - a.A; var v = b.B - b.A;
            double det = u.X * v.Y - u.Y * v.X;
            var z = b.A - a.A;
            if (Math.Abs(det) < 1e-9)
                return Math.Abs(z.X * u.Unit.Y - z.Y * u.Unit.X) < .3 && Overlap1D(a, b, u.Unit) > .05;   // runs along it
            double t = (z.X * v.Y - z.Y * v.X) / det, q = (z.X * u.Y - z.Y * u.X) / det;
            return t * u.Len > .05 && t <= 1 && q >= 0 && q <= 1;
        }

        static bool ProperCross(Seg a, Seg b)
        {
            var u = a.B - a.A; var v = b.B - b.A;
            double det = u.X * v.Y - u.Y * v.X;
            if (Math.Abs(det) < 1e-9) return false;
            var z = b.A - a.A;
            double t = (z.X * v.Y - z.Y * v.X) / det, q = (z.X * u.Y - z.Y * u.X) / det;
            return t > .001 && t < .999 && q > .001 && q < .999;
        }

        static double Overlap1D(Seg a, Seg b, P ax)
        {
            double a0 = Math.Min(a.A.Dot(ax), a.B.Dot(ax)), a1 = Math.Max(a.A.Dot(ax), a.B.Dot(ax));
            double b0 = Math.Min(b.A.Dot(ax), b.B.Dot(ax)), b1 = Math.Max(b.A.Dot(ax), b.B.Dot(ax));
            return Math.Min(a1, b1) - Math.Max(a0, b0);
        }
    }
}
