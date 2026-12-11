using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>Draws a full-size installed cut, or an explicitly selected 4:1 SR section.</summary>
    public static class ProfileDetail
    {
        const double ViewWidth = 111, ViewHeight = 66, Contact = 0.5;
        static readonly P PaperCentre = new P(349.5, 172);

        sealed class Part
        {
            public string Name, Path;
            public bool Red;
            public readonly List<List<P>> Strokes = new List<List<P>>();
            public readonly List<List<P>> Loops = new List<List<P>>();
            public readonly Dictionary<List<P>, NativePath> Curves = new Dictionary<List<P>, NativePath>();
            public readonly List<Seg> Edges = new List<Seg>();
            public Box Bounds;

            public void Add(List<P> chain)
            {
                if (chain.Count < 2) return;
                var b = Box.Around(chain);
                // Source hatches often repeat explicitly drawn boundary polylines.
                bool closed = chain.Count >= 4 && P.Dist(chain[0], chain[chain.Count - 1]) < 1e-5;
                if (closed && Loops.Any(s => SameRing(s, chain, b))) return;
                if (closed) Loops.Add(chain);
                Strokes.Add(chain);
                Bounds = Strokes.Count == 1 ? b : Bounds.Union(b);
                for (int i = 1; i < chain.Count; i++) Edges.Add(new Seg(chain[i - 1], chain[i]));
            }

            static bool SameRing(List<P> a, List<P> b, Box bb)
            {
                var ab = Box.Around(a);
                return P.Dist(ab.Mid, bb.Mid) < .002 && Math.Abs(ab.Width - bb.Width) < .004
                    && Math.Abs(ab.Height - bb.Height) < .004 && Math.Abs(Length(a) - Length(b)) < .01
                    && Math.Abs(Area(a) - Area(b)) < .02;
            }
        }

        sealed class NativePath
        {
            public P[] Vertices;
            public double[] Bulges;
            public bool Closed;
        }

        struct Box
        {
            public double X0, Y0, X1, Y1;
            public double Width => X1 - X0;
            public double Height => Y1 - Y0;
            public P Mid => new P((X0 + X1) / 2, (Y0 + Y1) / 2);
            public Box(double x0, double y0, double x1, double y1) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
            public static Box Around(IEnumerable<P> p) => new Box(p.Min(a => a.X), p.Min(a => a.Y), p.Max(a => a.X), p.Max(a => a.Y));
            public Box Union(Box b) => new Box(Math.Min(X0, b.X0), Math.Min(Y0, b.Y0), Math.Max(X1, b.X1), Math.Max(Y1, b.Y1));
            public Box Grow(double d) => new Box(X0 - d, Y0 - d, X1 + d, Y1 + d);
            public bool Touches(Box b) => b.X0 <= X1 && b.X1 >= X0 && b.Y0 <= Y1 && b.Y1 >= Y0;
            public static Box At(P c, double w, double h) => new Box(c.X - w / 2, c.Y - h / 2, c.X + w / 2, c.Y + h / 2);
        }

        sealed class Occurrence
        {
            public ObjectId Ref, Definition;
            public string Name, Path;
            public Matrix3d World;
            public UnitsValue Units;
        }

        /// <param name="profileMmPerUnit">Millimetres per unscaled source block-definition unit.</param>
        /// <param name="localDetailBox">User's SR detail window in picked-profile WCS.</param>
        /// <param name="assemblyPick">Optional WCS point to choose among installed occurrences.</param>
        public static string Render(Transaction outputTr, BlockTableRecord target, string profileName,
            Database profileDb, ObjectId pickedProfileId, out bool drawn, Database assemblyDb = null,
            Extents3d? localDetailBox = null, Point3d? assemblyPick = null, double profileMmPerUnit = 0, bool installedCut = false, Extents3d? installedWindow = null)
        {
            drawn = false;
            using (var source = profileDb.TransactionManager.StartOpenCloseTransaction())
            {
                var picked = (BlockReference)source.GetObject(pickedProfileId, OpenMode.ForRead);
                var record = (BlockTableRecord)source.GetObject(picked.BlockTableRecord, OpenMode.ForRead);
                if (profileMmPerUnit == 0) profileMmPerUnit = record.Units == UnitsValue.Undefined ? 1 :
                    UnitsConverter.GetConversionFactor(record.Units, UnitsValue.Millimeters);
                if (!(profileMmPerUnit > 0) || double.IsInfinity(profileMmPerUnit))
                    throw new ArgumentOutOfRangeException(nameof(profileMmPerUnit));
                var reference = ReadPart(source, picked.BlockTableRecord, Matrix3d.Identity, profileMmPerUnit, profileName);
                if (reference.Edges.Count == 0) return "Detail omitted: selected block has no supported 2D section outline.";
                if (!installedCut && profileName.StartsWith("OPC.67.SR", StringComparison.OrdinalIgnoreCase))
                {
                    if (!localDetailBox.HasValue) return "SR detail omitted: select two corners of a local detail window for M 4:1.";
                    var size = PlanarScale(picked.BlockTransform);
                    if (size == 0) return "SR detail omitted: selected instance has a nonuniform scale or tilted section plane.";
                    double mm = profileMmPerUnit / size;
                    var part = ReadPart(source, picked.BlockTableRecord, picked.BlockTransform, mm, profileName);
                    var bounds = ToBox(localDetailBox.Value, Matrix3d.Identity, mm);
                    if (bounds.Width < .001 || bounds.Height < .001 || bounds.Width * 4 > ViewWidth || bounds.Height * 4 > ViewHeight)
                        return "SR detail omitted: select a nonzero window up to 27.75 × 16.50 mm for M 4:1.";
                    if (!part.Edges.Any(e => Clip(e, bounds, out _)))
                        return "SR detail omitted: the selected window contains no profile edge.";
                    DrawEdges(outputTr, target, part, bounds, 4, true);
                    Caption(outputTr, target, "DETAIL A   SCALE 4:1", profileName + "   /   selected local section");
                    drawn = true;
                    return "Selected SR detail drawn at M 4:1.";
                }
                if (assemblyDb == null) return "Installed detail omitted: no assembly drawing supplied.";
                using (var tr = assemblyDb.TransactionManager.StartOpenCloseTransaction())
                {
                    var model = SymbolUtilityServices.GetBlockModelSpaceId(assemblyDb);
                    var instances = new List<Occurrence>();
                    Find(tr, model, Matrix3d.Identity, "", profileName, instances, new HashSet<ObjectId>());
                    bool same = assemblyDb == profileDb && instances.Any(o => o.Ref == pickedProfileId);
                    IEnumerable<Occurrence> ordered = same ? instances.Where(o => o.Ref == pickedProfileId) : instances;
                    if (installedWindow.HasValue && !assemblyPick.HasValue)
                    {
                        var w = installedWindow.Value;
                        assemblyPick = new Point3d((w.MinPoint.X + w.MaxPoint.X) / 2, (w.MinPoint.Y + w.MaxPoint.Y) / 2, 0);
                    }
                    if (assemblyPick.HasValue) ordered = ordered.OrderBy(o => o.World.CoordinateSystem3d.Origin.DistanceTo(assemblyPick.Value));
                    foreach (var occurrence in ordered)
                    {
                        double scale = PlanarScale(occurrence.World);
                        if (scale == 0) continue;
                        var raw = ReadPart(tr, occurrence.Definition, Matrix3d.Identity, 1, profileName);
                        if (raw.Edges.Count == 0) continue;
                        double intrinsic = IntrinsicMm(raw, reference, occurrence.Units, profileMmPerUnit);
                        double mm = intrinsic / scale;
                        var subject = ReadPart(tr, occurrence.Definition, occurrence.World, mm, profileName);
                        Box? window = installedWindow.HasValue ? ToBox(installedWindow.Value, Matrix3d.Identity, mm) : (Box?)null;
                        if (window.HasValue && !subject.Bounds.Touches(window.Value)) continue;   // the chosen area shows another occurrence
                        var neighbours = new List<Part>();
                        Nearby(tr, model, Matrix3d.Identity, "", occurrence.Path, mm,
                            window.HasValue ? window.Value.Union(subject.Bounds).Grow(5) : subject.Bounds.Grow(35), neighbours, new HashSet<ObjectId>());
                        // A nearby annotation or an isolated catalogue section cannot establish an installed view.
                        neighbours.RemoveAll(n => SamePlacedPart(subject, n));
                        var direct = neighbours.Where(n => Close(subject, n)).ToList();
                        if (direct.Count == 0) continue;
                        var related = neighbours.Where(n => direct.Contains(n) || direct.Any(d => Close(d, n))).ToList();
                        P focus = subject.Bounds.Mid;
                        if (subject.Bounds.Width > ViewWidth - 16 || subject.Bounds.Height > ViewHeight - 16)
                            focus = ContactPoint(subject, direct[0]);
                        var crop = window ?? Box.At(focus, Math.Min(ViewWidth, Math.Max(40, subject.Bounds.Width + 24)),
                            Math.Min(ViewHeight, Math.Max(32, subject.Bounds.Height + 22)));
                        if (window.HasValue) related = neighbours;          // the user's area shows every part inside it
                        int sign = 1;
                        foreach (var neighbour in related.Where(n => n.Bounds.Touches(crop)))
                        {
                            if (neighbour.Red || IsProfile(neighbour.Name))
                            {
                                SectionLines(outputTr, target, neighbour, crop, sign);
                                sign = -sign;
                            }
                            DrawEdges(outputTr, target, neighbour, crop, 1, false);
                        }
                        DrawEdges(outputTr, target, subject, crop, 1, true);
                        if (installedCut) LocationDims(outputTr, target, subject, related.Where(n => IsProfile(n.Name) && n.Bounds.Touches(crop)).ToList(), crop);
                        bool changed = !(assemblyDb == profileDb && picked.BlockTableRecord == occurrence.Definition)
                            && !SameContour(reference, raw, intrinsic);
                        var names = direct.Select(n => n.Name).Where(n => !string.IsNullOrWhiteSpace(n))
                            .Distinct(StringComparer.OrdinalIgnoreCase).Take(3);
                        string list = string.Join(", ", names.Select(n => n.Replace("OPC.67.", "")));
                        if (list.Length > 65) list = list.Substring(0, 64) + "…";
                        Caption(outputTr, target, "DETAIL A   SCALE 1:1   /   " + profileName,
                            (changed ? "Assembly contour differs from selected profile. " : "") + "Adjacent: " + list);
                        drawn = true;
                        return "Installed section drawn at M 1:1, source occurrence " + occurrence.Path +
                            (changed ? ". Assembly contour differs from selected profile." : ".");
                    }
                    return instances.Count == 0 ? "Installed detail omitted: no matching " + profileName + " instance found in the assembly."
                        : "Installed detail omitted: no mating section verified within 0.5 mm of the selected profile occurrence.";
                }
            }
        }

        static bool IsProfile(string name) => name.StartsWith("OPC.", StringComparison.OrdinalIgnoreCase);
        static bool AnnotationLayer(string name) => new[] { "Dimensions", "Defpoints", "Text", "Attributes", "Lines", "Autsheet-Flags" }
            .Contains(name, StringComparer.OrdinalIgnoreCase) || name.StartsWith("Frame (", StringComparison.OrdinalIgnoreCase);

        static bool Shown(Transaction tr, Entity e)
        {
            if (!e.Visible || AnnotationLayer(e.Layer)) return false;
            var layer = (LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead);
            return !layer.IsOff && !layer.IsFrozen;
        }

        static string Name(Transaction tr, BlockReference br)
        {
            var def = (BlockTableRecord)tr.GetObject(br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord, OpenMode.ForRead);
            foreach (ObjectId id in br.AttributeCollection)
                if (tr.GetObject(id, OpenMode.ForRead) is AttributeReference a &&
                    string.Equals(a.Tag, "ART_NO", StringComparison.OrdinalIgnoreCase) && IsProfile(a.TextString.Trim()))
                    return a.TextString.Trim();
            if (IsProfile(def.Name) && !def.Name.Contains(" ")) return def.Name;
            foreach (ObjectId id in def)
                if (tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && ad.Constant &&
                    string.Equals(ad.Tag, "ART_NO", StringComparison.OrdinalIgnoreCase) && IsProfile(ad.TextString.Trim()))
                    return ad.TextString.Trim();
            return def.Name;
        }

        static void Find(Transaction tr, ObjectId owner, Matrix3d parent, string path, string name,
            List<Occurrence> found, HashSet<ObjectId> trail)
        {
            if (!trail.Add(owner)) return;
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(owner, OpenMode.ForRead))
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br) || !Shown(tr, br)) continue;
                var def = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                if (def.IsFromExternalReference && def.IsUnloaded) continue;
                string art = Name(tr, br), key = path + "/" + br.Handle;
                var xf = parent * br.BlockTransform;
                if (string.Equals(art, name, StringComparison.OrdinalIgnoreCase))
                    found.Add(new Occurrence { Ref = id, Definition = br.BlockTableRecord, Name = art, Path = key, World = xf, Units = def.Units });
                else Find(tr, br.BlockTableRecord, xf, key, name, found, trail);
            }
            trail.Remove(owner);
        }

        static double PlanarScale(Matrix3d matrix)
        {
            var c = matrix.CoordinateSystem3d;
            double x = c.Xaxis.Length, y = c.Yaxis.Length;
            return x > 1e-12 && Math.Abs(x - y) < x * 1e-7 && Math.Abs(c.Xaxis.DotProduct(c.Yaxis)) < x * x * 1e-7
                && Math.Abs(c.Xaxis.Z) + Math.Abs(c.Yaxis.Z) < x * 1e-7 ? x : 0;
        }

        static double Length(List<P> ring)
        {
            double sum = 0;
            for (int i = 1; i < ring.Count; i++) sum += P.Dist(ring[i - 1], ring[i]);
            return sum;
        }

        static double Area(List<P> ring)
        {
            double sum = 0;
            var o = ring[0];
            for (int i = 1; i < ring.Count; i++)
            {
                var p = ring[i - 1] - o; var q = ring[i] - o;
                sum += p.X * q.Y - p.Y * q.X;
            }
            return Math.Abs(sum) / 2;
        }

        static double IntrinsicMm(Part raw, Part reference, UnitsValue units, double fallback)
        {
            // INSUNITS can describe the host rather than imported profile geometry.
            // Prefer the calibrated source units when both definitions use comparable coordinates.
            double a = reference.Edges.Sum(s => (s.B - s.A).Len), b = raw.Edges.Sum(s => (s.B - s.A).Len);
            if (b < 1e-10 || a / b / fallback > .75 && a / b / fallback < 1.33) return fallback;
            double named = units == UnitsValue.Undefined ? fallback : UnitsConverter.GetConversionFactor(units, UnitsValue.Millimeters);
            return named > 0 && Math.Abs(Math.Log(a / b / named)) < Math.Abs(Math.Log(a / b / fallback)) ? named : fallback;
        }

        static bool SameContour(Part reference, Part raw, double mm)
        {
            // Shape comparison takes place in definition space, independently of the installed pose.
            if (reference.Loops.Count != raw.Loops.Count) return false;
            var a = reference.Loops.OrderByDescending(Area).ToList();
            var b = raw.Loops.OrderByDescending(Area).ToList();
            for (int i = 0; i < a.Count; i++)
                if (Math.Abs(Area(a[i]) - Area(b[i]) * mm * mm) > .08 || Math.Abs(Length(a[i]) - Length(b[i]) * mm) > .03) return false;
            P Centre(Part part)
            {
                P sum = new P(); double length = 0;
                foreach (var e in part.Edges)
                {
                    double distance = (e.B - e.A).Len;
                    sum = sum + (e.A + e.B) * (distance / 2);
                    length += distance;
                }
                return sum * (1 / length);
            }
            var r = Centre(reference);
            var c = Centre(raw);
            var source = reference.Edges;
            var longest = raw.Edges.OrderByDescending(s => (s.B - s.A).Len).First();
            var axis = (longest.B - longest.A).Unit;
            double maxLength = (longest.B - longest.A).Len * mm;
            // Compare independently of the definition's origin, rotation and mirroring.
            foreach (var edge in source.Where(s => Math.Abs((s.B - s.A).Len - maxLength) < .025))
            foreach (int sign in new[] { 1, -1 })
            foreach (int reflection in new[] { 1, -1 })
                {
                    var targetAxis = (edge.B - edge.A).Unit * sign;
                    P Map(P p)
                    {
                        p = (p - c) * mm;
                        return r + targetAxis * p.Dot(axis) + targetAxis.Perp * (reflection * p.Dot(axis.Perp));
                    }
                    var mapped = raw.Edges.Select(s => new Seg(Map(s.A), Map(s.B))).ToList();
                    if (mapped.All(s => source.Any(t => Geo.PtSeg(s.A, t) < .025)) &&
                        source.All(s => mapped.Any(t => Geo.PtSeg(s.A, t) < .025))) return true;
                }
            return false;
        }

        static Box ToBox(Extents3d ext, Matrix3d map, double mm)
        {
            ext.TransformBy(map);
            return new Box(ext.MinPoint.X * mm, ext.MinPoint.Y * mm, ext.MaxPoint.X * mm, ext.MaxPoint.Y * mm);
        }

        static bool Near(Entity e, Matrix3d parent, double mm, Box window)
        {
            try { return ToBox(e.GeometricExtents, parent, mm).Touches(window); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return false; }
        }

        static Part ReadPart(Transaction tr, ObjectId definition, Matrix3d xf, double mm, string name)
        {
            var part = new Part { Name = name };
            Collect(tr, definition, xf, mm, part, new HashSet<ObjectId>());
            // Some section definitions consist of touching native LINE and ARC entities rather
            // than a closed polyline. Only unambiguous cycles can bound a section hatch.
            var loose = part.Strokes.Where(s => P.Dist(s[0], s[s.Count - 1]) >= 1e-5)
                .Select(s => new List<P>(s)).ToList();
            while (loose.Count > 0)
            {
                var path = loose[loose.Count - 1]; loose.RemoveAt(loose.Count - 1);
                while (P.Dist(path[0], path[path.Count - 1]) >= 1e-5)
                {
                    P end = path[path.Count - 1];
                    var candidates = loose.Where(s => P.Dist(s[0], end) < 1e-5 || P.Dist(s[s.Count - 1], end) < 1e-5).Take(2).ToList();
                    if (candidates.Count != 1) break;
                    var next = candidates[0]; loose.Remove(next);
                    if (P.Dist(next[0], end) >= 1e-5) next.Reverse();
                    path.AddRange(next.Skip(1));
                }
                if (path.Count >= 4 && P.Dist(path[0], path[path.Count - 1]) < 1e-5 && Area(path) > 1e-6 &&
                    !part.Loops.Any(s => Math.Abs(Area(s) - Area(path)) < .005 && P.Dist(Box.Around(s).Mid, Box.Around(path).Mid) < .002))
                    part.Loops.Add(path);
            }
            if (IsProfile(name)) part.Red = false;
            return part;
        }

        static void Collect(Transaction tr, ObjectId def, Matrix3d xf, double mm, Part part, HashSet<ObjectId> trail)
        {
            if (!trail.Add(def)) return;
            foreach (ObjectId id in ((BlockTableRecord)tr.GetObject(def, OpenMode.ForRead))
                .Cast<ObjectId>().OrderBy(i => i.ObjectClass.DxfName == "HATCH" ? 1 : 0))
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || !Shown(tr, e)) continue;
                if (e is BlockReference br) Collect(tr, br.BlockTableRecord, xf * br.BlockTransform, mm, part, trail);
                else AddGeometry(tr, e, xf, mm, part);
            }
            trail.Remove(def);
        }

        static void AddGeometry(Transaction tr, Entity e, Matrix3d xf, double mm, Part part)
        {
            if (!(e is Curve || e is Hatch) || e is Xline || e is Ray) return;
            // Sheet.Add also supplies tessellated native hatch edges and nested CAD curve types.
            var sheet = new Sheet();
            sheet.Add(e, e.ObjectId, false, 1, tr);
            if (sheet.Segs.Count == 0) return;
            var coordinates = xf;
            double elevation = 0;
            if (e is Polyline poly) { coordinates = xf * Matrix3d.PlaneToWorld(poly.Normal); elevation = poly.Elevation; }
            if (e is Hatch hatch) { coordinates = xf * Matrix3d.PlaneToWorld(hatch.Normal); elevation = hatch.Elevation; }
            P Map(P p) => Sheet.Pt(new Point3d(p.X, p.Y, elevation).TransformBy(coordinates)) * mm;
            var chain = new List<P>();
            foreach (var g in sheet.Segs)
            {
                var a = Map(g.S.A); var b = Map(g.S.B);
                if (chain.Count > 0 && P.Dist(chain[chain.Count - 1], a) > 1e-5)
                { part.Add(chain); chain = new List<P>(); }
                if (chain.Count == 0) chain.Add(a);
                chain.Add(b);
            }
            part.Add(chain);
            if (e is Polyline pl && part.Strokes.Contains(chain) && PlanarScale(xf * Matrix3d.PlaneToWorld(pl.Normal)) > 0)
            {
                var axes = (xf * Matrix3d.PlaneToWorld(pl.Normal)).CoordinateSystem3d;
                double orientation = axes.Xaxis.CrossProduct(axes.Yaxis).Z > 0 ? 1 : -1;
                var path = new NativePath { Closed = pl.Closed, Vertices = new P[pl.NumberOfVertices], Bulges = new double[pl.NumberOfVertices] };
                for (int i = 0; i < pl.NumberOfVertices; i++)
                {
                    path.Vertices[i] = Sheet.Pt(pl.GetPoint3dAt(i).TransformBy(xf)) * mm;
                    path.Bulges[i] = orientation * pl.GetBulgeAt(i);
                }
                part.Curves[chain] = path;
            }
            if (e.ColorIndex == 1 || e.ColorIndex == 256 &&
                ((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).Color.ColorIndex == 1) part.Red = true;
        }

        static void Nearby(Transaction tr, ObjectId definition, Matrix3d parent, string path, string pickedPath,
            double mm, Box crop, List<Part> parts, HashSet<ObjectId> trail)
        {
            if (!trail.Add(definition)) return;
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(definition, OpenMode.ForRead))
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || !Shown(tr, e)) continue;
                string key = path + "/" + e.Handle;
                if (key == pickedPath || !Near(e, parent, mm, crop)) continue;
                if (e is BlockReference br)
                {
                    var def = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                    if (def.IsFromExternalReference && def.IsUnloaded) continue;
                    var xf = parent * br.BlockTransform;
                    string name = Name(tr, br);
                    bool ancestor = pickedPath.StartsWith(key + "/", StringComparison.Ordinal);
                    bool nested = def.Cast<ObjectId>().Any(j => j.ObjectClass.DxfName == "INSERT");
                    if (ancestor || !IsProfile(name) && nested)
                        Nearby(tr, br.BlockTableRecord, xf, key, pickedPath, mm, crop, parts, trail);
                    else
                    {
                        var q = ReadPart(tr, br.BlockTableRecord, xf, mm, name);
                        q.Path = key;
                        q.Red |= !IsProfile(name) && br.ColorIndex == 1;
                        if (q.Edges.Count > 0) parts.Add(q);
                    }
                }
                else if (e is Hatch || e is Polyline p && p.Closed || e is Circle)
                {
                    // Standalone closed strips are common in these assemblies. Loose
                    // dimensions, leaders, centre marks and arbitrary lines are excluded.
                    var q = new Part { Path = key };
                    AddGeometry(tr, e, parent, mm, q);
                    if (q.Loops.Count == 0) continue;
                    q.Name = q.Red ? "insert" : "section " + e.Handle;
                    var duplicate = parts.FirstOrDefault(s => s.Name != null && (s.Name == "insert" || s.Name.StartsWith("section ")) &&
                        P.Dist(s.Bounds.Mid, q.Bounds.Mid) < .002 && Math.Abs(s.Bounds.Width - q.Bounds.Width) < .004 &&
                        Math.Abs(s.Bounds.Height - q.Bounds.Height) < .004 && Math.Abs(s.Loops.Sum(Area) - q.Loops.Sum(Area)) < .04);
                    if (duplicate == null) parts.Add(q);
                    else if (q.Red) { duplicate.Red = true; duplicate.Name = "insert"; }
                }
            }
            trail.Remove(definition);
        }

        static bool Close(Part a, Part b)
        {
            if (!a.Bounds.Grow(Contact).Touches(b.Bounds)) return false;
            foreach (var x in a.Edges)
                foreach (var y in b.Edges)
                    if (Geo.SegDist(x, y) <= Contact) return true;
            return false;
        }

        static bool SamePlacedPart(Part a, Part b)
        {
            if (a.Loops.Count == 0 || b.Loops.Count == 0 || !a.Bounds.Touches(b.Bounds)) return false;
            // A loose hatch can repeat just the outer boundary of the selected hollow part.
            return b.Edges.All(e => a.Edges.Any(f => Geo.PtSeg(e.A, f) < .005)
                && a.Edges.Any(f => Geo.PtSeg((e.A + e.B) * .5, f) < .005));
        }

        static P ContactPoint(Part a, Part b)
        {
            double best = double.PositiveInfinity; P found = a.Bounds.Mid;
            foreach (var x in a.Edges) foreach (var y in b.Edges)
                {
                    var v = x.B - x.A;
                    foreach (var p in new[] { y.A, y.B })
                    {
                        var q = x.A + v * Math.Max(0, Math.Min(1, (p - x.A).Dot(v) / Math.Max(1e-20, v.Dot(v))));
                        double d = P.Dist(q, p);
                        if (d < best) { best = d; found = q; }
                    }
                }
            return found;
        }

        static bool Clip(Seg s, Box b, out Seg clipped)
        {
            double lo = 0, hi = 1;
            P delta = s.B - s.A;
            bool Edge(double p, double q)
            {
                if (Math.Abs(p) < 1e-12) return q >= 0;
                double t = q / p;
                if (p < 0) lo = Math.Max(lo, t); else hi = Math.Min(hi, t);
                return lo <= hi;
            }
            clipped = default;
            if (!Edge(-delta.X, s.A.X - b.X0) || !Edge(delta.X, b.X1 - s.A.X) ||
                !Edge(-delta.Y, s.A.Y - b.Y0) || !Edge(delta.Y, b.Y1 - s.A.Y) || (hi - lo) * delta.Len < 1e-7) return false;
            clipped = new Seg(s.A + delta * lo, s.A + delta * hi);
            return true;
        }

        static void DrawEdges(Transaction tr, BlockTableRecord target, Part part, Box crop, double scale, bool subject)
        {
            foreach (var stroke in part.Strokes)
            {
                if (part.Curves.TryGetValue(stroke, out var native) && PlotNative(native)) continue;
                var chain = new List<P>();
                for (int i = 1; i < stroke.Count; i++)
                {
                    if (!Clip(new Seg(stroke[i - 1], stroke[i]), crop, out var line)) continue;
                    if (chain.Count > 0 && P.Dist(chain[chain.Count - 1], line.A) > 1e-6)
                    { Plot(chain); chain.Clear(); }
                    if (chain.Count == 0) chain.Add(line.A);
                    chain.Add(line.B);
                }
                Plot(chain);
            }
            bool PlotNative(NativePath path)
            {
                var pl = new Polyline(path.Vertices.Length);
                for (int i = 0; i < path.Vertices.Length; i++)
                {
                    var p = PaperCentre + (path.Vertices[i] - crop.Mid) * scale;
                    pl.AddVertexAt(i, new Point2d(p.X, p.Y), path.Bulges[i], 0, 0);
                }
                pl.Closed = path.Closed;
                Box window = Box.At(PaperCentre, crop.Width * scale, crop.Height * scale);
                var ext = ToBox(pl.GeometricExtents, Matrix3d.Identity, 1);
                if (ext.X0 >= window.X0 - 1e-8 && ext.X1 <= window.X1 + 1e-8 && ext.Y0 >= window.Y0 - 1e-8 && ext.Y1 <= window.Y1 + 1e-8)
                {
                    Insert(tr, target, pl, "Model", subject ? LineWeight.LineWeight025 : LineWeight.LineWeight013);
                    return true;
                }
                // A clipped path is drawn only between genuine source points on the crop.
                // Fall back to the section strokes when AutoCAD cannot split a tangent.
                using (pl)
                {
                    if (!ext.Touches(window)) return true;
                    var outPieces = new List<Curve>();
                    bool prepared = false;
                    try
                    {
                        var corners = new[]{new Point3d(window.X0,window.Y0,0),new Point3d(window.X1,window.Y0,0),
                            new Point3d(window.X1,window.Y1,0),new Point3d(window.X0,window.Y1,0)};
                        var hits = new Point3dCollection();
                        for (int i = 0; i < 4; i++)
                            using (var border = new Line(corners[i], corners[(i + 1) % 4]))
                                pl.IntersectWith(border, Intersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero);
                        var cuts = new List<double>();
                        foreach (Point3d hit in hits)
                        {
                            var at = pl.GetParameterAtPoint(pl.GetClosestPointTo(hit, false));
                            if (at > pl.StartParam + 1e-8 && at < pl.EndParam - 1e-8 && cuts.All(a => Math.Abs(a - at) > 1e-8)) cuts.Add(at);
                        }
                        if (cuts.Count == 0) return false;
                        cuts.Sort();
                        using (var pieces = pl.GetSplitCurves(new DoubleCollection(cuts.ToArray())))
                            foreach (DBObject obj in pieces)
                            {
                                if (!(obj is Curve c)) { obj.Dispose(); continue; }
                                var mid = c.GetPointAtParameter((c.StartParam + c.EndParam) / 2);
                                if (mid.X >= window.X0 - 1e-8 && mid.X <= window.X1 + 1e-8 &&
                                   mid.Y >= window.Y0 - 1e-8 && mid.Y <= window.Y1 + 1e-8) outPieces.Add(c);
                                else c.Dispose();
                            }
                        prepared = true;
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { foreach (var c in outPieces) c.Dispose(); }
                    if (!prepared) return false;
                    foreach (var c in outPieces) Insert(tr, target, c, "Model", subject ? LineWeight.LineWeight025 : LineWeight.LineWeight013);
                    return true;
                }
            }
            void Plot(List<P> chain)
            {
                if (chain.Count < 2) return;
                bool closed = chain.Count >= 4 && P.Dist(chain[0], chain[chain.Count - 1]) < 1e-6;
                int n = chain.Count - (closed ? 1 : 0);
                var pl = new Polyline(n);
                for (int i = 0; i < n; i++)
                {
                    var p = PaperCentre + (chain[i] - crop.Mid) * scale;
                    pl.AddVertexAt(i, new Point2d(p.X, p.Y), 0, 0, 0);
                }
                pl.Closed = closed;
                Insert(tr, target, pl, "Model", subject ? LineWeight.LineWeight025 : LineWeight.LineWeight013);
            }
        }

        static void SectionLines(Transaction tr, BlockTableRecord target, Part part, Box crop, int sign)
        {
            if (part.Loops.Count == 0) return;
            // Metric ANSI31 at 0.5 has 1.5875 mm perpendicular spacing. Holes use even/odd crossings.
            // A red source insert receives a compact horizontal hatch that stays distinct in monochrome.
            double slope = part.Red ? 0 : sign;
            double spacing = part.Red ? .35 : 1.5875 * Math.Sqrt(2);
            var corners = new[] { new P(crop.X0, crop.Y0), new P(crop.X0, crop.Y1), new P(crop.X1, crop.Y0), new P(crop.X1, crop.Y1) };
            double U(P p) => p.Y - slope * p.X;
            double u0 = corners.Min(U), u1 = corners.Max(U);
            // Phase relative to crop centre keeps arithmetic stable for far-offset assemblies.
            double phase = U(crop.Mid);
            for (int k = (int)Math.Ceiling((u0 - phase) / spacing); k <= (int)Math.Floor((u1 - phase) / spacing); k++)
            {
                double level = phase + k * spacing;
                var xs = new List<double>();
                foreach (var ring in part.Loops) for (int i = 1; i < ring.Count; i++)
                    {
                        P p = ring[i - 1], q = ring[i]; double a = U(p), b = U(q);
                        if (Math.Min(a, b) <= level && level < Math.Max(a, b))
                            xs.Add(p.X + (q.X - p.X) * (level - a) / (b - a));
                    }
                xs.Sort();
                for (int j = 1; j < xs.Count; j += 2)
                {
                    var span = new Seg(new P(xs[j - 1], level + slope * xs[j - 1]), new P(xs[j], level + slope * xs[j]));
                    if (!Clip(span, crop, out var line)) continue;
                    var a = PaperCentre + (line.A - crop.Mid); var b = PaperCentre + (line.B - crop.Mid);
                    var e = new Line(new Point3d(a.X, a.Y, 0), new Point3d(b.X, b.Y, 0));
                    Insert(tr, target, e, "Model", LineWeight.LineWeight009);
                    if (part.Red) e.ColorIndex = 1;
                }
            }
        }

        static void Insert(Transaction tr, BlockTableRecord target, Entity e, string layer, LineWeight weight)
        {
            target.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
            e.Layer = layer; e.LineWeight = weight;
        }

        /// <summary>Sizes that locate the picked profile between the profiles round it: for every neighbouring profile in
        /// the detail, the gap (or face offset) to it across X and across Y, measured between parallel straight faces.</summary>
        static void LocationDims(Transaction tr, BlockTableRecord target, Part subject, List<Part> others, Box crop)
        {
            var db = target.Database;
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            string layer = layers.Has("Dimensions") ? "Dimensions" : "0";
            List<Seg> Faces(Part part, bool vertical)
            {
                var list = new List<Seg>();
                foreach (var e in part.Edges)
                {
                    if (!Clip(e, crop, out var c)) continue;
                    double len = P.Dist(c.A, c.B);
                    if (len < 1.5) continue;
                    if (vertical ? Math.Abs(c.B.X - c.A.X) < 1e-4 * len : Math.Abs(c.B.Y - c.A.Y) < 1e-4 * len) list.Add(c);
                }
                return list;
            }
            P Out(P p) => PaperCentre + (p - crop.Mid);
            var done = new HashSet<string>();
            // every line in the detail, in sheet coordinates, for keeping size text clear of the sections
            var strokes = new List<Seg>();
            foreach (var part in others.Concat(new[] { subject }))
                foreach (var e in part.Edges)
                    if (Clip(e, crop, out var c)) strokes.Add(new Seg(Out(c.A), Out(c.B)));
            var texts = new List<Box>();
            var window = Box.At(PaperCentre, crop.Width, crop.Height);
            double h = Ansi.Text;
            bool Clear(Box t) => t.X0 >= window.X0 && t.X1 <= window.X1 && t.Y0 >= window.Y0 && t.Y1 <= window.Y1
                && !texts.Any(o => o.Touches(t)) && !strokes.Any(sg => Clip(sg, t, out _));
            foreach (bool vertical in new[] { true, false })     // vertical faces give a size across X, horizontal faces across Y
            {
                var mine = Faces(subject, vertical);
                foreach (var other in others)
                {
                    double bestScore = double.MaxValue; Seg bs = default, bo = default; double bestD = 0;
                    foreach (var f in mine)
                        foreach (var g in Faces(other, vertical))
                        {
                            double d = vertical ? Math.Abs(f.A.X - g.A.X) : Math.Abs(f.A.Y - g.A.Y);
                            if (d < .05 || d > 20) continue;
                            Range(f, g, vertical, out double lo, out double hi);
                            if (hi - lo < .5) continue;                        // only faces that look at each other across a gap
                            double score = d;
                            if (score < bestScore) { bestScore = score; bs = f; bo = g; bestD = d; }
                        }
                    if (bestScore == double.MaxValue) continue;
                    if (!done.Add((vertical ? "X" : "Y") + Checks.F(bestD))) continue;
                    // assembly sizes are reference only (ASME Y14.5): they are not features of the part and are not inspected
                    string label = "(" + Checks.F(bestD) + ")";
                    double u1 = vertical ? bs.A.X : bs.A.Y, u2 = vertical ? bo.A.X : bo.A.Y;   // measured coordinate of each face
                    Range(bs, bo, vertical, out double lo2, out double hi2);
                    double min = Math.Min(Lo(bs, vertical), Lo(bo, vertical)), max = Math.Max(Hi(bs, vertical), Hi(bo, vertical));
                    // where the dimension line runs (across the faces' length), nearest first
                    var lanes = new List<double>();
                    if (hi2 > lo2) lanes.Add((lo2 + hi2) / 2);
                    foreach (double k in new[] { 4.0, 7, 10, 13, 16, 20 }) { lanes.Add(max + k); lanes.Add(min - k); }
                    double tw = label.Length * .75 * h + 1, th = h + 1;
                    double uMid = (u1 + u2) / 2, uLo = Math.Min(u1, u2), uHi = Math.Max(u1, u2);
                    var along = new List<double> { uMid };
                    foreach (double k in new[] { 2.0, 5, 8, 12 }) { along.Add(uHi + k + (vertical ? tw : th) / 2); along.Add(uLo - k - (vertical ? tw : th) / 2); }
                    P? lineAt = null, textAt = null;
                    foreach (double lane in lanes)
                    {
                        foreach (double u in along)
                        {
                            if (u == uMid && uHi - uLo < (vertical ? tw : th) + 2 * Ansi.Arrow) continue;   // no room between the arrows
                            P tLocal = vertical ? new P(u, lane + th / 2 + .5) : new P(lane - th / 2 - .5, u);
                            P t = Out(tLocal);
                            var box = vertical ? Box.At(t, tw, th) : Box.At(t, th, tw);
                            if (!Clear(box)) continue;
                            texts.Add(box); textAt = t; lineAt = Out(vertical ? new P(uMid, lane) : new P(lane, uMid));
                            break;
                        }
                        if (textAt.HasValue) break;
                    }
                    if (!textAt.HasValue) continue;     // no clear place for this size in the detail
                    P a = Out(vertical ? new P(u1, (Lo(bs, true) + Hi(bs, true)) / 2) : new P((Lo(bs, false) + Hi(bs, false)) / 2, u1));
                    P b = Out(vertical ? new P(u2, (Lo(bo, true) + Hi(bo, true)) / 2) : new P((Lo(bo, false) + Hi(bo, false)) / 2, u2));
                    if (hi2 > lo2)
                    {
                        double mid = (lo2 + hi2) / 2;
                        a = Out(vertical ? new P(u1, mid) : new P(mid, u1)); b = Out(vertical ? new P(u2, mid) : new P(mid, u2));
                    }
                    var dim = new RotatedDimension(vertical ? 0 : Math.PI / 2, new Point3d(a.X, a.Y, 0), new Point3d(b.X, b.Y, 0),
                        new Point3d(lineAt.Value.X, lineAt.Value.Y, 0), label, db.Dimstyle);
                    Insert(tr, target, dim, layer, LineWeight.ByLayer);
                    dim.Dimtmove = 0;
                    dim.TextPosition = new Point3d(textAt.Value.X, textAt.Value.Y, 0);
                }
            }
            double Lo(Seg x, bool v) => v ? Math.Min(x.A.Y, x.B.Y) : Math.Min(x.A.X, x.B.X);
            double Hi(Seg x, bool v) => v ? Math.Max(x.A.Y, x.B.Y) : Math.Max(x.A.X, x.B.X);
            void Range(Seg f, Seg g, bool v, out double lo, out double hi) { lo = Math.Max(Lo(f, v), Lo(g, v)); hi = Math.Min(Hi(f, v), Hi(g, v)); }
            P Mid(Seg x) => new P((x.A.X + x.B.X) / 2, (x.A.Y + x.B.Y) / 2);
        }

        static void Caption(Transaction tr, BlockTableRecord target, string title, string description)
        {
            var styleTable = (TextStyleTable)tr.GetObject(target.Database.TextStyleTableId, OpenMode.ForRead);
            var style = styleTable.Has("ГОСТ тип А") ? styleTable["ГОСТ тип А"] : target.Database.Textstyle;
            void Label(string text, double y, double height)
            {
                var t = new MText
                {
                    Location = new Point3d(PaperCentre.X, y, 0),
                    Attachment = AttachmentPoint.TopCenter,
                    TextHeight = height,
                    Width = ViewWidth,
                    TextStyleId = style,
                    Contents = text.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                };
                Insert(tr, target, t, "Text", LineWeight.ByLayer);
            }
            Label(title, 135, 3.5);
            Label(description, 129, 2.5);
        }
    }
}
