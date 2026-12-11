using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>Geometric controls in the style of the SR005 sheet (ASME Y14.5):
    /// - the two long outer side walls are the mating faces of the profile: each is a datum (A left, B right) and
    ///   gets flatness and parallelism to the opposite wall, because a wall that bows or leans will not seal or
    ///   seat on the part it is screwed or clipped to;
    /// - the overall width and height are datum features of size (C and D) only when an inner feature must be
    ///   centred on them: that feature (a slot or opening sized symmetrically about the centre) gets a position
    ///   control to C or D, so the slot cannot drift sideways inside its tolerance.
    /// Values are 0.2 mm (the SR005 values; H35.2 straightness/flatness for these sizes is of the same order).
    /// Each control is placed only where it clears existing lines and text; otherwise the summary says so.</summary>
    public static class Datums
    {
        public const double Tol = 0.2;
        const string Layer = "Dimensions";
        static readonly P X = new P(1, 0), Y = new P(0, 1);
        static readonly Obb Limit = new Obb(new P(153, 190), X, 129, 96);   // same area as the main view dimensions

        struct Face { public P A, B, N; public double Len; }

        public static string Render(Database db, Transaction tr, BlockTableRecord ms, ProfileGeometry geometry,
            Point2d mainCentre, double scale)
        {
            var outer = geometry.Loops.OrderByDescending(l => Math.Abs(l.Area)).FirstOrDefault();
            if (outer == null) return "Datums: no outline.";
            var g = geometry.Bounds;
            var source = new P((g.MinPoint.X + g.MaxPoint.X) / 2, (g.MinPoint.Y + g.MaxPoint.Y) / 2);
            var centre = new P(mainCentre.X, mainCentre.Y);
            P Map(Point2d p) => centre + (new P(p.X, p.Y) - source) * scale;
            P lo = Map(new Point2d(g.MinPoint.X, g.MinPoint.Y)), hi = Map(new Point2d(g.MaxPoint.X, g.MaxPoint.Y));
            double W = hi.X - lo.X, H = hi.Y - lo.Y, tolPos = Math.Max(.05, .02 * scale);

            double signed = 0; int n = outer.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                var a = outer.GetPoint2dAt(i); var b = outer.GetPoint2dAt((i + 1) % n);
                signed += a.X * b.Y - b.X * a.Y;
            }
            bool ccw = signed > 0;
            var faces = new List<Face>();
            for (int i = 0; i < n; i++)
            {
                if (Math.Abs(outer.GetBulgeAt(i)) > 1e-9) continue;
                P a = Map(outer.GetPoint2dAt(i)), b = Map(outer.GetPoint2dAt((i + 1) % n));
                var d = b - a; double len = d.Len;
                if (len < 4) continue;
                var nrm = ccw ? new P(d.Y, -d.X) * (1 / len) : new P(-d.Y, d.X) * (1 / len);   // outward
                faces.Add(new Face { A = a, B = b, N = nrm, Len = len });
            }
            Face? Wall(P nrm, Func<Face, bool> atEdge) =>
                faces.Where(f => f.N.Dot(nrm) > .9999 && atEdge(f)).OrderByDescending(f => f.Len).Cast<Face?>().FirstOrDefault();
            var left = Wall(X * -1, f => Math.Abs(f.A.X - lo.X) < tolPos); var right = Wall(X, f => Math.Abs(f.A.X - hi.X) < tolPos);
            var bottom = Wall(Y * -1, f => Math.Abs(f.A.Y - lo.Y) < tolPos); var top = Wall(Y, f => Math.Abs(f.A.Y - hi.Y) < tolPos);
            double sideRatio = left.HasValue && right.HasValue ? Math.Min(left.Value.Len, right.Value.Len) / H : 0;
            double capRatio = bottom.HasValue && top.HasValue ? Math.Min(bottom.Value.Len, top.Value.Len) / W : 0;

            var scene = Sheet.Read(tr, db);
            var notes = new List<string>();
            if (Math.Max(sideRatio, capRatio) >= .3)
            {
                bool sides = sideRatio >= capRatio;
                var f1 = sides ? left.Value : bottom.Value; var f2 = sides ? right.Value : top.Value;
                bool a1 = PlaceDatum(db, tr, ms, scene, "A", f1), a2 = PlaceDatum(db, tr, ms, scene, "B", f2);
                notes.Add(a1 && a2 ? $"Datums A and B on the {(sides ? "side" : "top and bottom")} walls."
                                   : "Datums A/B: no clear place for " + (a1 ? "B" : a2 ? "A" : "A and B") + "; add by hand.");
                int frames = 0;
                if (PlaceFrame(db, tr, ms, scene, f1, new[] { Flat(), Par(a2 ? "B" : null) })) frames++;
                if (PlaceFrame(db, tr, ms, scene, f2, new[] { Flat(), Par(a1 ? "A" : null) })) frames++;
                notes.Add(frames == 2 ? $"Flatness {Checks.F(Tol)} and parallelism {Checks.F(Tol)} on both walls."
                                      : $"Flatness/parallelism placed on {frames} of 2 walls; add the rest by hand.");
            }
            else notes.Add("No pair of long opposite outer walls: no flatness/parallelism datums.");

            // every straight edge of the section (all loops), for telling a feature of size from a size between points
            var edges = new List<Seg>();
            foreach (var loop in geometry.Loops)
            {
                int m = loop.NumberOfVertices;
                for (int i = 0; i < m; i++)
                {
                    if (!loop.Closed && i == m - 1) continue;
                    if (Math.Abs(loop.GetBulgeAt(i)) > 1e-9) continue;
                    edges.Add(new Seg(Map(loop.GetPoint2dAt(i)), Map(loop.GetPoint2dAt((i + 1) % m))));
                }
            }
            // A feature of size (ASME Y14.5): the size runs between two parallel faces that stand square to it and
            // look at each other across it. A size between leg tips or corners is not one and cannot be a datum.
            bool OfSize(RotatedDimension d, bool horizontal)
            {
                Seg? Face(Point3d q)
                {
                    var p = new P(q.X, q.Y);
                    foreach (var e in edges)
                    {
                        var v = e.B - e.A; double len = v.Len;
                        if (len < 2) continue;
                        bool square = horizontal ? Math.Abs(v.X) < 1e-4 * len : Math.Abs(v.Y) < 1e-4 * len;
                        if (square && Geo.PtSeg(p, e) < tolPos) return e;
                    }
                    return null;
                }
                var f1 = Face(d.XLine1Point); var f2 = Face(d.XLine2Point);
                if (!f1.HasValue || !f2.HasValue) return false;
                double Lo(Seg e) => horizontal ? Math.Min(e.A.Y, e.B.Y) : Math.Min(e.A.X, e.B.X);
                double Hi(Seg e) => horizontal ? Math.Max(e.A.Y, e.B.Y) : Math.Max(e.A.X, e.B.X);
                return Math.Min(Hi(f1.Value), Hi(f2.Value)) - Math.Max(Lo(f1.Value), Lo(f2.Value)) >= 1;
            }

            // centred inner features of size -> position to the overall width (C) / height (D)
            var dims = ms.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead) as RotatedDimension).Where(d => d != null).ToList();
            foreach (bool horizontal in new[] { true, false })
            {
                double c0 = horizontal ? (lo.X + hi.X) / 2 : (lo.Y + hi.Y) / 2, full = horizontal ? W : H;
                double U(Point3d p) => horizontal ? p.X : p.Y;
                bool Along(RotatedDimension d) => Math.Abs(Math.Abs(Math.Cos(d.Rotation)) - (horizontal ? 1 : 0)) < 1e-6;
                var overall = dims.FirstOrDefault(d => Along(d) && Math.Abs(Math.Abs(U(d.XLine1Point) - U(d.XLine2Point)) - full) < tolPos
                    && Math.Abs((U(d.XLine1Point) + U(d.XLine2Point)) / 2 - c0) < tolPos);
                var inner = dims.Where(d => Along(d) && d != overall && Math.Abs(U(d.XLine1Point) - U(d.XLine2Point)) > 2
                        && Math.Abs(U(d.XLine1Point) - U(d.XLine2Point)) < full - tolPos
                        && Math.Abs((U(d.XLine1Point) + U(d.XLine2Point)) / 2 - c0) < tolPos && OfSize(d, horizontal))
                    .OrderByDescending(d => Math.Abs(U(d.XLine1Point) - U(d.XLine2Point))).FirstOrDefault();
                if (overall == null || inner == null || !OfSize(overall, horizontal)) continue;
                string letter = horizontal ? "C" : "D";
                // the frame first: a datum that no control refers to would be wrong, so no frame, no datum
                if (!FrameOnDimension(db, tr, ms, scene, inner, horizontal, "{\\Fgdt;j}%%v" + Checks.F(Tol) + "%%v" + letter))
                { notes.Add($"Position to {letter}: no clear place by the {Checks.F(inner.Measurement)} size; add it and datum {letter} by hand."); continue; }
                notes.Add(DatumOnDimension(db, tr, ms, scene, letter, overall, horizontal, new P(c0, 0))
                    ? $"Position {Checks.F(Tol)} to {letter} on the centred {Checks.F(inner.Measurement)} size."
                    : $"Datum {letter}: no clear place on the overall {(horizontal ? "width" : "height")}; add by hand (the position frame refers to it).");
            }
            return string.Join(" ", notes);

            string Flat() => "{\\Fgdt;c}%%v" + Checks.F(Tol);
            string Par(string datum) => datum == null ? null : "{\\Fgdt;f}%%v" + Checks.F(Tol) + "%%v" + datum;
        }

        // ---------- datum feature symbol ----------

        /// <summary>ASME Y14.5 datum feature symbol at the block origin: filled triangle on the surface, stem along
        /// the outward normal, 6 mm square with an upright letter.</summary>
        static ObjectId Symbol(Database db, Transaction tr, string letter, P nrm, double stem)
        {
            string dir = nrm.X > .5 ? "R" : nrm.X < -.5 ? "L" : nrm.Y > .5 ? "U" : "D";
            string name = "AS-DATUM-" + letter + "-" + dir + "-" + Checks.F(stem);
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];
            table.UpgradeOpen();
            var def = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
            var id = table.Add(def); tr.AddNewlyCreatedDBObject(def, true);
            void Add(Entity e) { e.Layer = "0"; e.ColorIndex = 0; def.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
            P t = nrm.Perp;
            Point3d Q(P p) => new Point3d(p.X, p.Y, 0);
            P apex = nrm * 2.6, boxC = nrm * (stem + 3);
            Add(new Solid(Q(t * 1.5), Q(t * -1.5), Q(apex), Q(apex)));
            Add(new Line(Q(apex), Q(nrm * stem)));
            var box = new Polyline(4);
            box.AddVertexAt(0, new Point2d(boxC.X - 3, boxC.Y - 3), 0, 0, 0);
            box.AddVertexAt(1, new Point2d(boxC.X + 3, boxC.Y - 3), 0, 0, 0);
            box.AddVertexAt(2, new Point2d(boxC.X + 3, boxC.Y + 3), 0, 0, 0);
            box.AddVertexAt(3, new Point2d(boxC.X - 3, boxC.Y + 3), 0, 0, 0);
            box.Closed = true; Add(box);
            var text = new DBText
            {
                TextString = letter, Height = Ansi.Text, TextStyleId = db.Textstyle,
                HorizontalMode = TextHorizontalMode.TextCenter, VerticalMode = TextVerticalMode.TextVerticalMid,
                Position = Q(boxC), AlignmentPoint = Q(boxC)
            };
            Add(text); text.AdjustAlignment(db);
            return id;
        }

        static List<Seg> SymbolSegs(P at, P nrm, double stem)
        {
            P boxC = at + nrm * (stem + 3);
            var segs = new List<Seg> { new Seg(at + nrm * 2.6, at + nrm * stem) };
            segs.AddRange(Edges(new Obb(boxC, X, 3, 3)));
            return segs;
        }

        static void InsertSymbol(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, string letter, P at, P nrm, double stem)
        {
            var br = new BlockReference(new Point3d(at.X, at.Y, 0), Symbol(db, tr, letter, nrm, stem));
            br.SetDatabaseDefaults(db); br.Layer = Layer; br.ColorIndex = 3;   // datums drawn green, as on J0010
            ms.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);
            scene.Refresh(br, tr);
        }

        /// <summary>Datum on a wall: on the extension of the wall past either end (as on SR005), else on the wall.</summary>
        static bool PlaceDatum(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, string letter, Face face)
        {
            P along = (face.B - face.A).Unit;
            var spots = new List<(P At, P? From, P End)>();
            foreach (double reach in new[] { 8.0, 12, 16, 22 })
            {
                spots.Add((face.B + along * reach, face.B + along * 1.5, face.B + along * (reach + 2.5)));
                spots.Add((face.A - along * reach, face.A - along * 1.5, face.A - along * (reach + 2.5)));
            }
            foreach (double t in new[] { .15, .85, .3, .7, .5 })
                spots.Add((face.A + (face.B - face.A) * t, null, default));
            foreach (double stem in new[] { 6.0, 10, 14 })
                foreach (var (at, from, end) in spots)
                {
                    var segs = SymbolSegs(at, face.N, stem);
                    var ext = from.HasValue ? new Seg(from.Value, end) : (Seg?)null;
                    if (ext.HasValue) segs.Add(ext.Value);
                    if (!Clear(scene, segs.Take(1).Concat(ext.HasValue ? new[] { ext.Value } : new Seg[0]).ToList(),
                        new Obb(at + face.N * (stem + 3), X, 3, 3))) continue;
                    InsertSymbol(db, tr, ms, scene, letter, at, face.N, stem);
                    if (ext.HasValue)
                    {
                        var line = new Line(new Point3d(ext.Value.A.X, ext.Value.A.Y, 0), new Point3d(ext.Value.B.X, ext.Value.B.Y, 0));
                        line.SetDatabaseDefaults(db); line.Layer = Layer;
                        ms.AppendEntity(line); tr.AddNewlyCreatedDBObject(line, true);
                        scene.Refresh(line, tr);
                    }
                    return true;
                }
            return false;
        }

        /// <summary>Datum feature of size: the symbol stands on the dimension line near the end farther from the
        /// profile's centre... it hangs away from the profile, in line with the size it names.</summary>
        static bool DatumOnDimension(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, string letter,
            RotatedDimension dim, bool horizontal, P centre)
        {
            P a = new P(dim.XLine1Point.X, dim.XLine1Point.Y), b = new P(dim.XLine2Point.X, dim.XLine2Point.Y);
            P line = new P(dim.DimLinePoint.X, dim.DimLinePoint.Y);
            // the dimension line runs at line.Y (horizontal) or line.X (vertical); away = side opposite the profile
            P away = horizontal ? (line.Y < a.Y ? Y * -1 : Y) : (line.X < a.X ? X * -1 : X);
            double u1 = horizontal ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y), u2 = horizontal ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
            foreach (double k in new[] { 6.0, 10, 14, 18 })
                foreach (double u in new[] { u2 - k, u1 + k })
                    foreach (double stem in new[] { 6.0, 10 })
                    {
                        P at = horizontal ? new P(u, line.Y) : new P(line.X, u);
                        var segs = SymbolSegs(at, away, stem);
                        if (!Clear(scene, segs.Take(1).ToList(), new Obb(at + away * (stem + 3), X, 3, 3))) continue;
                        InsertSymbol(db, tr, ms, scene, letter, at, away, stem);
                        return true;
                    }
            return false;
        }

        // ---------- feature control frames ----------

        static FeatureControlFrame NewFrame(Database db, Transaction tr, BlockTableRecord ms, string text, out double midX, out double midY, out double w, out double h)
        {
            var frame = new FeatureControlFrame(text, Point3d.Origin, Vector3d.ZAxis, Vector3d.XAxis);
            frame.SetDatabaseDefaults(db);
            frame.DimensionStyle = db.Dimstyle; frame.Layer = Layer;
            frame.Dimscale = 1; frame.Dimtxt = Ansi.Text; frame.Dimgap = Ansi.TextGap;
            ms.AppendEntity(frame); tr.AddNewlyCreatedDBObject(frame, true);
            var e = frame.GeometricExtents;
            midX = (e.MinPoint.X + e.MaxPoint.X) / 2; midY = (e.MinPoint.Y + e.MaxPoint.Y) / 2;
            w = e.MaxPoint.X - e.MinPoint.X; h = e.MaxPoint.Y - e.MinPoint.Y;
            return frame;
        }

        /// <summary>Frames stacked off a wall, each with a straight leader to the wall (as on SR005).</summary>
        static bool PlaceFrame(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, Face face, string[] texts)
        {
            texts = texts.Where(t => t != null).ToArray();
            var frames = new List<(FeatureControlFrame F, double MidX, double MidY, double W, double H)>();
            try
            {
                foreach (var t in texts) { var f = NewFrame(db, tr, ms, t, out var mx, out var my, out var w, out var h); frames.Add((f, mx, my, w, h)); }
            }
            catch { foreach (var f in frames) f.F.Erase(); return false; }
            bool horizontalNormal = Math.Abs(face.N.X) > .5;
            double gap = 3;   // spacing between stacked frames
            foreach (double t in new[] { .5, .35, .65, .2, .8 })
                foreach (double reach in new[] { 8.0, 13, 18, 24, 30 })
                {
                    var placed = new List<(Obb Box, Seg Lead)>();
                    bool ok = true;
                    for (int i = 0; i < frames.Count && ok; i++)
                    {
                        // stacked along the wall, 0.5 frame-height plus gap apart
                        double step = (horizontalNormal ? frames[i].H : frames[i].W) + gap;
                        P along = (face.B - face.A).Unit;
                        P tip = face.A + (face.B - face.A) * t + along * (i - (frames.Count - 1) / 2.0) * step;
                        P end = tip + face.N * reach;
                        double halfN = horizontalNormal ? frames[i].W / 2 : frames[i].H / 2;
                        P c = end + face.N * halfN;
                        var box = new Obb(c, X, frames[i].W / 2, frames[i].H / 2);
                        var lead = new Seg(tip, end);
                        if (!Clear(scene, new List<Seg> { lead }, box, extra: Edges(box)) || placed.Any(p => p.Box.Grow(1).Overlaps(box))) ok = false;
                        else placed.Add((box, lead));
                    }
                    if (!ok) continue;
                    for (int i = 0; i < frames.Count; i++)
                    {
                        var (f, mx, my, _, _) = frames[i];
                        f.Location = new Point3d(placed[i].Box.C.X - mx, placed[i].Box.C.Y - my, 0);
                        f.RecordGraphicsModified(true);
                        var leader = new Leader();
                        leader.SetDatabaseDefaults(db);
                        leader.AppendVertex(new Point3d(placed[i].Lead.A.X, placed[i].Lead.A.Y, 0));
                        leader.AppendVertex(new Point3d(placed[i].Lead.B.X, placed[i].Lead.B.Y, 0));
                        leader.DimensionStyle = db.Dimstyle; leader.Layer = Layer;
                        leader.Dimscale = 1; leader.Dimasz = Ansi.Arrow; leader.HasArrowHead = true;
                        ms.AppendEntity(leader); tr.AddNewlyCreatedDBObject(leader, true);
                        try { leader.Annotation = f.ObjectId; leader.EvaluateLeader(); } catch { }
                        scene.LeaderOfText[f.ObjectId] = leader.ObjectId;
                        scene.Refresh(f, tr); scene.Refresh(leader, tr);
                    }
                    return true;
                }
            foreach (var f in frames) f.F.Erase();
            return false;
        }

        /// <summary>Position frame under (or beside) the size it controls, as "22.225 / ⊕ 0.2 C" on SR005.</summary>
        static bool FrameOnDimension(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, RotatedDimension dim, bool horizontal, string text)
        {
            FeatureControlFrame f; double mx, my, w, h;
            try { f = NewFrame(db, tr, ms, text, out mx, out my, out w, out h); } catch { return false; }
            P tp = new P(dim.TextPosition.X, dim.TextPosition.Y), line = new P(dim.DimLinePoint.X, dim.DimLinePoint.Y);
            var cands = new List<P>();
            foreach (double off in new[] { 3.0, 6, 9 })
                if (horizontal)
                {
                    double y = line.Y - off - h / 2; double y2 = line.Y + off + h / 2 + Ansi.Text + 1;
                    foreach (double dx in new[] { 0.0 }) { cands.Add(new P(tp.X + dx, y)); cands.Add(new P(tp.X + dx, y2)); }
                }
                else
                {
                    double x = line.X + off + w / 2; double x2 = line.X - off - w / 2 - Ansi.Text - 1;
                    foreach (double dy in new[] { 0.0 }) { cands.Add(new P(x, tp.Y + dy)); cands.Add(new P(x2, tp.Y + dy)); }
                }
            foreach (var c in cands)
            {
                var box = new Obb(c, X, w / 2, h / 2);
                if (!Clear(scene, new List<Seg>(), box, extra: Edges(box))) continue;
                f.Location = new Point3d(c.X - mx, c.Y - my, 0);
                f.RecordGraphicsModified(true);
                scene.Refresh(f, tr);
                return true;
            }
            f.Erase();
            return false;
        }

        static IEnumerable<Seg> Edges(Obb b)
        {
            var c = b.Corners();
            for (int i = 0; i < c.Length; i++) yield return new Seg(c[i], c[(i + 1) % c.Length]);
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

        static double Overlap1D(Seg a, Seg b, P ax)
        {
            double a0 = Math.Min(a.A.Dot(ax), a.B.Dot(ax)), a1 = Math.Max(a.A.Dot(ax), a.B.Dot(ax));
            double b0 = Math.Min(b.A.Dot(ax), b.B.Dot(ax)), b1 = Math.Max(b.A.Dot(ax), b.B.Dot(ax));
            return Math.Min(a1, b1) - Math.Max(a0, b0);
        }
    }
}
