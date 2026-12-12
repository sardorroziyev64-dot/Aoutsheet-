using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    public class TextItem
    {
        public ObjectId Src;      // model-space entity the text belongs to
        public string Text;
        public Obb Box;
        public bool Subject;      // checked for 1 mm clearance (dimension/annotation text)
        public bool InBlk;        // came from a block reference (title block, Detail A, symbols)
    }

    public class SegItem
    {
        public ObjectId Src;
        public bool InBlk;
        public Seg S;
        public double MinX, MinY, MaxX, MaxY;
        public SegItem(ObjectId src, Seg s, bool inBlk = false)
        {
            Src = src; S = s; InBlk = inBlk;
            MinX = Math.Min(s.A.X, s.B.X); MaxX = Math.Max(s.A.X, s.B.X);
            MinY = Math.Min(s.A.Y, s.B.Y); MaxY = Math.Max(s.A.Y, s.B.Y);
        }
    }

    public class DimInfo
    {
        public ObjectId Id;
        public string Handle, Kind, Text, Shown;
        public double Value, Lfac, Tol;   // Value = true size (DIMLFAC applied)
        public bool HasTol, Starred, InBlock, InLegend;
        public P A, B, Dir, TextPos, Center;
        public double Radius;             // drawing units, radial dims only
        public bool FixedExtension;       // DIMFXLON: extension lines cut to a fixed length
        public int Decimals;              // DIMDEC
        public char Separator;            // DIMDSEP
    }

    public class ArcInfo
    {
        public ObjectId Src;
        public P Center;
        public double R;
        public P Mid;                     // a point on the arc (sweep midpoint)
    }

    /// <summary>Everything the checks need from Model space, read once.</summary>
    public class Sheet
    {
        internal double GeneratedScale;
        internal (P Min, P Max) GeneratedRegion;
        public readonly List<TextItem> Texts = new List<TextItem>();
        public readonly List<SegItem> Segs = new List<SegItem>();
        public readonly List<DimInfo> Dims = new List<DimInfo>();
        public readonly List<ArcInfo> Arcs = new List<ArcInfo>();          // profile arcs (polylines and ARCs)
        public readonly List<(ObjectId Id, P C, double R, string Layer)> Circles = new List<(ObjectId, P, double, string)>();
        public readonly List<(ObjectId Id, P Tip, P Next, ObjectId Annotation)> Leaders = new List<(ObjectId, P, P, ObjectId)>();
        public readonly Dictionary<ObjectId, ObjectId> LeaderOfText = new Dictionary<ObjectId, ObjectId>();

        static readonly Regex TolRx = new Regex(@"(?:±|%%[pP]|\\U\+00B1)\s*([0-9]*\.?[0-9]+)");

        public static P Pt(Point3d p) => new P(p.X, p.Y);
        public static P Pt(Point2d p) => new P(p.X, p.Y);

        public static Sheet Read(Transaction tr, Database db)
        {
            var s = new Sheet();
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (nod.Contains(ProfileSheet.Metadata))
            {
                var record = (Xrecord)tr.GetObject(nod.GetAt(ProfileSheet.Metadata), OpenMode.ForRead);
                using (var data = record.Data)
                {
                    var values = data?.AsArray();
                    if (values?.Length == 3 && values[0].Value is double scale && scale > 0 &&
                        values[1].Value is Point3d min && values[2].Value is Point3d max)
                    {
                        s.GeneratedScale = scale;
                        s.GeneratedRegion = (Pt(min), Pt(max));
                    }
                }
            }
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            var ents = new List<Entity>();
            foreach (ObjectId id in ms)
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null || Settings.SkipLayers.Contains(e.Layer)) continue;
                ents.Add(e);
                if (e is Leader l && !l.Annotation.IsNull) s.LeaderOfText[l.Annotation] = id;
            }
            foreach (var e in ents)
            {
                bool subject = e is Dimension || e is FeatureControlFrame || e is MLeader
                               || ((e is MText || e is DBText) && (e.Layer == Settings.DimLayer || s.LeaderOfText.ContainsKey(e.ObjectId)));
                s.Add(e, e.ObjectId, subject, 0, tr);
                if (e is Dimension d) s.AddDim(d, null);
                if (e is BlockReference br0 && !br0.BlockTableRecord.IsNull)
                {
                    var btr = (BlockTableRecord)tr.GetObject(br0.BlockTableRecord, OpenMode.ForRead);
                    if (!btr.IsFromExternalReference && !btr.IsLayout)
                        foreach (ObjectId bid in btr)
                            if (tr.GetObject(bid, OpenMode.ForRead) is Dimension bd) s.AddDim(bd, br0.BlockTransform, btr.Name);
                }
                if (e is Circle c) s.Circles.Add((c.ObjectId, Pt(c.Center), c.Radius, c.Layer));
                if (e is Arc a) s.Arcs.Add(new ArcInfo { Src = a.ObjectId, Center = Pt(a.Center), R = a.Radius, Mid = Pt(a.GetPointAtParameter((a.StartParam + a.EndParam) / 2)) });
                if (e is Polyline pl) s.AddPolyArcs(pl);
                if (e is Leader ld && ld.NumVertices >= 2)
                    s.Leaders.Add((ld.ObjectId, Pt(ld.VertexAt(0)), Pt(ld.VertexAt(1)), ld.Annotation));
            }
            return s;
        }

        // ---------- geometry collection ----------

        public void Add(Entity e, ObjectId src, bool subject, int depth, Transaction tr)
        {
            switch (e)
            {
                case Hatch h:
                    AddHatchOutline(src, h);
                    return;
                case Solid _: case DBPoint _: case Wipeout _: case AttributeDefinition _:
                    return;
                case MText m:
                    Texts.Add(new TextItem { Src = src, Text = m.Text, Box = MTextBox(m), Subject = subject, InBlk = _blk > 0 });
                    return;
                case DBText t:
                    if (string.IsNullOrWhiteSpace(t.TextString)) return;
                    Texts.Add(new TextItem { Src = src, Text = t.TextString, Box = TextBox(t), Subject = subject, InBlk = _blk > 0 });
                    return;
                case Leader l:
                    for (int i = 0; i + 1 < l.NumVertices; i++) AddSeg(src, Pt(l.VertexAt(i)), Pt(l.VertexAt(i + 1)));
                    return;
                case Line ln:
                    AddSeg(src, Pt(ln.StartPoint), Pt(ln.EndPoint));
                    return;
                case Polyline pl:
                    AddPolyline(src, pl);
                    return;
                case BlockReference br:
                    if (depth > 4) return;
                    if (tr != null && depth == 0 && IsCentreMark(br, tr)) return;   // centre marks: radius text may sit on their lines
                    if (tr == null) { _blk++; ExplodeInto(br, src, false, depth + 1, null); _blk--; return; }
                    // read the block definition itself and move what it adds to where the block sits
                    // (exploding a block copies its dimensions without moving their geometry)
                    int t0 = Texts.Count, s0 = Segs.Count;
                    var def = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (def == null) return;
                    _blk++;
                    foreach (ObjectId cid in def)
                        if (tr.GetObject(cid, OpenMode.ForRead) is Entity ce && ce.Visible) Add(ce, src, false, depth + 1, tr);
                    _blk--;
                    var bx = br.BlockTransform;
                    for (int i = t0; i < Texts.Count; i++) Texts[i].Box = Move(Texts[i].Box, bx);
                    for (int i = s0; i < Segs.Count; i++) { var g = Segs[i]; Segs[i] = new SegItem(g.Src, new Seg(Move(g.S.A, bx), Move(g.S.B, bx)), g.InBlk); }
                    foreach (ObjectId aid in br.AttributeCollection)
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar && !ar.Invisible && !string.IsNullOrWhiteSpace(ar.TextString))
                            Texts.Add(new TextItem { Src = src, Text = ar.TextString, Box = TextBox(ar), Subject = false, InBlk = true });
                    return;
                case Dimension _: case FeatureControlFrame _: case MLeader _:
                    ExplodeInto(e, src, subject, depth + 1, tr);
                    return;
                case Curve c:
                    AddCurve(src, c, 24);
                    return;
            }
        }

        /// <summary>AutoCAD centre mark: an anonymous (*U) block made only of lines.</summary>
        public static bool IsCentreMark(BlockReference br, Transaction tr)
        {
            var btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || !btr.IsAnonymous || !btr.Name.StartsWith("*U")) return false;
            int n = 0;
            foreach (ObjectId id in btr) { if (!(tr.GetObject(id, OpenMode.ForRead) is Line)) return false; n++; }
            return n > 0 && n <= 8;
        }

        static P Move(P p, Matrix3d m) => Pt(new Point3d(p.X, p.Y, 0).TransformBy(m));

        static Obb Move(Obb b, Matrix3d m)
        {
            var u = new Vector3d(b.U.X, b.U.Y, 0).TransformBy(m);
            var v = new Vector3d(b.V.X, b.V.Y, 0).TransformBy(m);
            return new Obb(Move(b.C, m), new P(u.X, u.Y), b.Hu * u.Length, b.Hv * v.Length);
        }

        int _blk;   // > 0 while collecting the parts of a block reference

        /// <summary>Two items belong together (a dimension and its own lines) unless both come from inside the same block, where each part is separate.</summary>
        public static bool Same(ObjectId a, bool aBlk, ObjectId b, bool bBlk) => a == b && !(aBlk && bBlk);

        void ExplodeInto(Entity e, ObjectId src, bool subject, int depth, Transaction tr)
        {
            var parts = new DBObjectCollection();
            try { e.Explode(parts); } catch { return; }
            foreach (DBObject o in parts)
            {
                if (o is Entity pe) Add(pe, src, subject, depth, tr);
                o.Dispose();
            }
        }

        void AddSeg(ObjectId src, P a, P b)
        {
            if (P.Dist(a, b) > 1e-9) Segs.Add(new SegItem(src, new Seg(a, b), _blk > 0));
        }

        void AddPolyline(ObjectId src, Polyline pl)
        {
            int n = pl.NumberOfVertices, m = pl.Closed ? n : n - 1;
            for (int i = 0; i < m; i++)
            {
                if (Math.Abs(pl.GetBulgeAt(i)) < 1e-9) { AddSeg(src, Pt(pl.GetPoint2dAt(i)), Pt(pl.GetPoint2dAt((i + 1) % n))); continue; }
                var pts = pl.GetArcSegment2dAt(i).GetSamplePoints(9);
                for (int k = 0; k + 1 < pts.Length; k++) AddSeg(src, Pt(pts[k]), Pt(pts[k + 1]));
            }
        }

        void AddCurve(ObjectId src, Curve c, int n)
        {
            try
            {
                double a = c.StartParam, b = c.EndParam;
                var prev = Pt(c.GetPointAtParameter(a));
                for (int k = 1; k <= n; k++)
                {
                    var p = Pt(c.GetPointAtParameter(a + (b - a) * k / n));
                    AddSeg(src, prev, p); prev = p;
                }
            }
            catch { }
        }

        /// <summary>Hatch boundaries (e.g. the solid-filled 1:1 profile) are outlines text must not sit on.</summary>
        void AddHatchOutline(ObjectId src, Hatch h)
        {
            try
            {
                for (int i = 0; i < h.NumberOfLoops; i++)
                {
                    var loop = h.GetLoopAt(i);
                    if (loop.IsPolyline)
                    {
                        var bv = loop.Polyline; int n = bv.Count;
                        for (int k = 0; k < n; k++)
                        {
                            var a = bv[k].Vertex; var b = bv[(k + 1) % n].Vertex; double bulge = bv[k].Bulge;
                            if (Math.Abs(bulge) < 1e-9) { AddSeg(src, Pt(a), Pt(b)); continue; }
                            var pa = Pt(a); var pb = Pt(b); var mid = (pa + pb) * 0.5;
                            var sag = (pb - pa).Perp.Unit * (-bulge * P.Dist(pa, pb) / 2);
                            var m = mid + sag;
                            var pts = new CircularArc2d(a, new Point2d(m.X, m.Y), b).GetSamplePoints(9);
                            for (int q = 0; q + 1 < pts.Length; q++) AddSeg(src, Pt(pts[q]), Pt(pts[q + 1]));
                        }
                    }
                    else
                        foreach (Curve2d cv in loop.Curves)
                        {
                            var pts = cv.GetSamplePoints(9);
                            for (int q = 0; q + 1 < pts.Length; q++) AddSeg(src, Pt(pts[q]), Pt(pts[q + 1]));
                        }
                }
            }
            catch { }
        }

        internal void AddPolyArcs(Polyline pl)
        {
            int n = pl.NumberOfVertices, m = pl.Closed ? n : n - 1;
            for (int i = 0; i < m; i++)
            {
                if (Math.Abs(pl.GetBulgeAt(i)) < 1e-9) continue;
                var arc = pl.GetArcSegment2dAt(i);
                var mid = arc.GetSamplePoints(3)[1];
                Arcs.Add(new ArcInfo { Src = pl.ObjectId, Center = Pt(arc.Center), R = arc.Radius, Mid = Pt(mid) });
            }
        }

        // ---------- text boxes ----------

        public static Obb MTextBox(MText m)
        {
            var u = new P(m.Direction.X, m.Direction.Y);
            double w = m.ActualWidth, h = m.ActualHeight;
            int a = (int)m.Attachment; if (a < 1 || a > 9) a = 1;
            int col = (a - 1) % 3, row = (a - 1) / 3;
            double x0 = col == 0 ? 0 : col == 1 ? -w / 2 : -w;
            double y0 = row == 0 ? -h : row == 1 ? -h / 2 : 0;
            double x1 = x0 + w, y1 = y0 + h;
            // ActualWidth/ActualHeight under-measure dimension text with a ± or stacked
            // tolerance (DIMTOL, DIMTFAC) and can be zero on exploded copies: also measure
            // every text fragment the MText draws and keep the union of both.
            u = u.Unit; var v = u.Perp; var o = Pt(m.Location);
            bool any = false; double fx0 = 0, fx1 = 0, fy0 = 0, fy1 = 0;
            foreach (var c in FragmentCorners(m))
            {
                var d = c - o; double x = d.Dot(u), y = d.Dot(v);
                if (!any) { fx0 = fx1 = x; fy0 = fy1 = y; any = true; continue; }
                fx0 = Math.Min(fx0, x); fx1 = Math.Max(fx1, x); fy0 = Math.Min(fy0, y); fy1 = Math.Max(fy1, y);
            }
            if (any)
            {
                if (w < 1e-6 || h < 1e-6) { x0 = fx0; x1 = fx1; y0 = fy0; y1 = fy1; }
                else { x0 = Math.Min(x0, fx0); x1 = Math.Max(x1, fx1); y0 = Math.Min(y0, fy0); y1 = Math.Max(y1, fy1); }
            }
            return Obb.FromLocal(o, u, x0, x1, y0, y1);
        }

        /// <summary>Corners of the boxes of the single-line texts an MText explodes into.</summary>
        static IEnumerable<P> FragmentCorners(MText m)
        {
            var parts = new DBObjectCollection();
            try { m.Explode(parts); } catch { yield break; }
            var corners = new List<P>();
            foreach (DBObject o in parts)
            {
                try { if (o is DBText t && !string.IsNullOrWhiteSpace(t.TextString)) corners.AddRange(TextBox(t).Corners()); }
                catch { }
                o.Dispose();
            }
            foreach (var c in corners) yield return c;
        }

        public static Obb TextBox(DBText t)
        {
            var pos = t.Position; double r = t.Rotation;
            try
            {
                using (var c = (DBText)t.Clone())
                {
                    c.TransformBy(Matrix3d.Rotation(-r, Vector3d.ZAxis, pos));
                    var e = c.GeometricExtents;
                    return Obb.FromLocal(Pt(pos), new P(Math.Cos(r), Math.Sin(r)),
                        e.MinPoint.X - pos.X, e.MaxPoint.X - pos.X, e.MinPoint.Y - pos.Y, e.MaxPoint.Y - pos.Y);
                }
            }
            catch
            {
                var e = t.GeometricExtents;
                return Obb.FromLocal(new P(e.MinPoint.X, e.MinPoint.Y), new P(1, 0), 0, e.MaxPoint.X - e.MinPoint.X, 0, e.MaxPoint.Y - e.MinPoint.Y);
            }
        }

        // ---------- dimensions ----------

        void AddDim(Dimension d, Matrix3d? xf, string block = null)
        {
            var di = new DimInfo { Id = d.ObjectId, Handle = d.Handle.ToString(), Lfac = d.Dimlfac == 0 ? 1 : d.Dimlfac, Text = d.DimensionText ?? "" };
            di.InBlock = xf.HasValue;
            di.FixedExtension = d.DimfxlenOn; di.Decimals = d.Dimdec; di.Separator = d.Dimdsep;
            di.InLegend = block != null && (block.Equals("линейуа", StringComparison.OrdinalIgnoreCase)
                || block.StartsWith("линейк", StringComparison.OrdinalIgnoreCase)
                || block.Equals("TRANSVERSE CONVEXITY AND CONCAVITY", StringComparison.OrdinalIgnoreCase));
            di.TextPos = Pt(xf.HasValue ? d.TextPosition.TransformBy(xf.Value) : d.TextPosition);
            switch (d)
            {
                case RotatedDimension r:
                    di.Kind = "LIN"; di.A = Pt(r.XLine1Point); di.B = Pt(r.XLine2Point);
                    di.Dir = new P(Math.Cos(r.Rotation), Math.Sin(r.Rotation));
                    di.Value = Math.Abs((di.B - di.A).Dot(di.Dir)) * di.Lfac;
                    break;
                case AlignedDimension al:
                    di.Kind = "LIN"; di.A = Pt(al.XLine1Point); di.B = Pt(al.XLine2Point);
                    di.Dir = (di.B - di.A).Unit;
                    di.Value = P.Dist(di.A, di.B) * di.Lfac;
                    break;
                case RadialDimension rd:
                    di.Kind = "RAD"; di.Center = Pt(rd.Center); di.A = di.Center; di.B = Pt(rd.ChordPoint);
                    di.Radius = P.Dist(di.A, di.B); di.Value = di.Radius * di.Lfac;
                    break;
                case DiametricDimension dd:
                    di.Kind = "DIA"; di.A = Pt(dd.ChordPoint); di.B = Pt(dd.FarChordPoint);
                    di.Value = P.Dist(di.A, di.B) * di.Lfac;
                    break;
                default:
                    di.Kind = "OTHER"; di.A = di.B = di.TextPos;
                    try { di.Value = d.Measurement; } catch { }
                    break;
            }
            if (d.Dimtol && Math.Abs(d.Dimtp - d.Dimtm) < 1e-9 && d.Dimtp > 0) { di.HasTol = true; di.Tol = d.Dimtp; }
            else
            {
                var m = TolRx.Match(di.Text);
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t))
                { di.HasTol = true; di.Tol = t; }
            }
            di.Starred = Ansi.IsReference(di.Text);
            di.Shown = (di.Kind == "RAD" ? "R" : "") + di.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                       + (di.HasTol ? "±" + di.Tol.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "") + (di.Starred ? "*" : "");
            Dims.Add(di);
        }

        /// <summary>Replace all collected geometry of one entity (after a fix moved its text).</summary>
        public void Refresh(Entity e, Transaction tr)
        {
            Texts.RemoveAll(t => t.Src == e.ObjectId);
            Segs.RemoveAll(g => g.Src == e.ObjectId);
            bool subject = e is Dimension || e is FeatureControlFrame || e is MLeader || e.Layer == Settings.DimLayer;
            Add(e, e.ObjectId, subject, 0, tr);
        }
    }
}
