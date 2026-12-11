using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>Angle sizes for straight profile edges that are not exactly horizontal or vertical (for example an
    /// 89.9° corner): each such edge gets one angular dimension to the next straight edge along the outline.
    /// ASFIX, which runs after ASSHEET, moves any text that lands on a line.</summary>
    public static class Angles
    {
        const double MinTilt = .05;          // degrees off the axis that still shows at one decimal
        const double MaxTilt = 5;            // beyond this the edge is a real slope or chamfer, sized by its own dimensions
        const double MinLength = 1;          // drawing mm

        public static string Render(Database db, Transaction tr, BlockTableRecord ms, ProfileGeometry geometry,
            Point2d mainCentre, double scale)
        {
            var g = geometry.Bounds;
            var source = new P((g.MinPoint.X + g.MaxPoint.X) / 2, (g.MinPoint.Y + g.MaxPoint.Y) / 2);
            var centre = new P(mainCentre.X, mainCentre.Y);
            P Map(Point2d p) => centre + (new P(p.X, p.Y) - source) * scale;
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            string layer = layers.Has("Dimensions") ? "Dimensions" : "0";

            // existing angular sizes (catalogue or earlier runs): their corners are not measured again
            var existing = new List<P>();
            foreach (ObjectId id in ms)
                if (tr.GetObject(id, OpenMode.ForRead) is LineAngularDimension2 ad)
                    existing.Add(new P(ad.ArcPoint.X, ad.ArcPoint.Y));

            int added = 0, unplaced = 0; Sheet scene = null;
            foreach (var loop in geometry.Loops)
            {
                int n = loop.NumberOfVertices;
                var edges = new List<(P A, P B)?>();
                for (int i = 0; i < n; i++)
                {
                    if (!loop.Closed && i == n - 1) { edges.Add(null); continue; }
                    if (Math.Abs(loop.GetBulgeAt(i)) > 1e-9) { edges.Add(null); continue; }
                    P a = Map(loop.GetPoint2dAt(i)), b = Map(loop.GetPoint2dAt((i + 1) % n));
                    edges.Add(P.Dist(a, b) < MinLength ? ((P, P)?)null : (a, b));
                }
                for (int i = 0; i < edges.Count; i++)
                {
                    if (!edges[i].HasValue) continue;
                    var (a, b) = edges[i].Value;
                    if (Tilt(a, b) < MinTilt || Tilt(a, b) > MaxTilt) continue;
                    // next straight edge along the outline, across a corner radius if there is one
                    (P A, P B)? next = null;
                    for (int k = 1; k <= 3 && next == null; k++)
                    {
                        var e = edges[(i + k) % edges.Count];
                        if (e.HasValue) next = e;
                    }
                    if (!next.HasValue) continue;
                    var (c, d) = next.Value;
                    var corner = Cross(a, b, c, d);
                    if (!corner.HasValue) continue;
                    P k1 = P.Dist(corner.Value, a) > P.Dist(corner.Value, b) ? a : b;    // far end of each edge
                    P k2 = P.Dist(corner.Value, c) > P.Dist(corner.Value, d) ? c : d;
                    P u1 = Unit(k1 - corner.Value), u2 = Unit(k2 - corner.Value);
                    var bis = u1 + u2;
                    if (Len(bis) < 1e-6) continue;                                 // straight on: no corner
                    double r = Math.Min(8, Math.Max(4, Math.Min(P.Dist(corner.Value, k1), P.Dist(corner.Value, k2)) * .6));
                    P arc = corner.Value + Unit(bis) * r;
                    if (existing.Any(x => P.Dist(x, corner.Value) < 12)) continue;
                    var dim = new LineAngularDimension2(Pt(corner.Value), Pt(k1), Pt(corner.Value), Pt(k2), Pt(arc), "", db.Dimstyle);
                    dim.SetDatabaseDefaults(db);
                    dim.DimensionStyle = db.Dimstyle; dim.Layer = layer;
                    ms.AppendEntity(dim); tr.AddNewlyCreatedDBObject(dim, true);
                    dim.Dimscale = 1; dim.Dimtxt = Ansi.Text; dim.Dimasz = Ansi.Arrow; dim.Dimadec = 1; dim.Dimtol = false;
                    // arc and text where they touch nothing: inside the corner or in the opposite (equal) angle,
                    // nearer first
                    scene = scene ?? Sheet.Read(tr, db);
                    bool placed = false;
                    foreach (double rr in new[] { r, 6.0, 9, 12, 16, 20 })
                        foreach (int sign in new[] { 1, -1 })
                        {
                            P ap = corner.Value + Unit(bis) * (rr * sign);
                            dim.ArcPoint = Pt(ap);
                            dim.RecomputeDimensionBlock(true); scene.Refresh(dim, tr);
                            if (Checks.Clearance(scene).Any(x => x.Id == dim.ObjectId) || Checks.DimStrokeHits(scene, dim.ObjectId) > 0
                                || Checks.OutlineCrossings(scene, dim.ObjectId) > 0) continue;
                            placed = true; break;
                        }
                    if (!placed) { scene.Texts.RemoveAll(t => t.Src == dim.ObjectId); scene.Segs.RemoveAll(g => g.Src == dim.ObjectId); scene.Dims.RemoveAll(x => x.Id == dim.ObjectId); dim.Erase(); unplaced++; continue; }
                    existing.Add(corner.Value);
                    added++;
                }
            }
            return (added == 0 ? "" : $"Angle sizes added for {added} edge(s) that are not exactly horizontal or vertical.")
                + (unplaced == 0 ? "" : $" {unplaced} angle size(s) had no clear place; add by hand.");
        }

        static double Len(P v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);
        static Point3d Pt(P p) => new Point3d(p.X, p.Y, 0);
        static P Unit(P v) => v * (1 / Len(v));
        static double Tilt(P a, P b)
        {
            double deg = Math.Abs(Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI) % 90;
            return Math.Min(deg, 90 - deg);
        }
        static P? Cross(P a, P b, P c, P d)
        {
            P r = b - a, s = d - c;
            double den = r.X * s.Y - r.Y * s.X;
            if (Math.Abs(den) < 1e-9 * Len(r) * Len(s)) return null;
            double t = ((c.X - a.X) * s.Y - (c.Y - a.Y) * s.X) / den;
            return a + r * t;
        }
    }
}
