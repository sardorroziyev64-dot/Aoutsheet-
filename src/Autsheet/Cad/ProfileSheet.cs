using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    internal static class ProfileSheet
    {
        internal const string Metadata = "AUTSHEET_MAIN_VIEW";
        internal const string Cp009 = "OPC.67.CP009";
        internal const double PropertiesGapMm = 8;
        static readonly Regex Token = new Regex("@([A-Z0-9_]+)@");

        internal static bool Fits(ProfileGeometry g, double scale)
        {
            double width = g.Bounds.MaxPoint.X - g.Bounds.MinPoint.X;
            double height = g.Bounds.MaxPoint.Y - g.Bounds.MinPoint.Y;
            bool tall = height > 83;
            if (width > 178 || height > 165) return false;
            if (scale <= 0 || width * scale > 210 || height * scale > (tall ? 72 : 154)) return false;
            if (tall) return true;
            double fullLeft = Math.Min(350, (height > 60 ? 380 : 407) - width / 2) - width / 2;
            return 152 + width * scale / 2 + 5 < fullLeft || 203 + height * scale / 2 < 247 - height / 2 - 13;
        }

        public static double DefaultScale(ProfileData p, ProfileGeometry g)
        {
            double preferred = p.Art == "OPC.67.A0001" ? 6 : p.Art == Cp009 ? 4 : 2;
            return new[] { preferred, 2, 1, 0.5, 0.25 }.FirstOrDefault(s => Fits(g, s));
        }

        public static string Build(Database db, Database source, ObjectId picked, ProfileData data,
            ProfileGeometry geometry, double scale, string designer, Database assembly, Extents3d? crop)
            => BuildWithOptions(db, source, picked, data, geometry, scale, designer, assembly, crop, false);

        internal static string BuildWithOptions(Database db, Database source, ObjectId picked, ProfileData data,
            ProfileGeometry geometry, double scale, string designer, Database assembly, Extents3d? crop, bool archiveDetail)
        {
            if (!Fits(geometry, scale)) throw new InvalidOperationException("The main view exceeds the A3 view area.");
            double width = geometry.Bounds.MaxPoint.X - geometry.Bounds.MinPoint.X;
            double height = geometry.Bounds.MaxPoint.Y - geometry.Bounds.MinPoint.Y;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (var name in new[] { "Model", "Lines", "Text", "Dimensions" })
                    if (!layers.Has(name)) throw new InvalidOperationException("Template layer missing: " + name);
                var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                var style = styles.Has("ГОСТ тип А") ? styles["ГОСТ тип А"] : db.Textstyle;
                var title = ms.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead)).ToList();
                var center = new Point2d((geometry.Bounds.MinPoint.X + geometry.Bounds.MaxPoint.X) / 2,
                    (geometry.Bounds.MinPoint.Y + geometry.Bounds.MaxPoint.Y) / 2);
                // A tall true-size section occupies the right column; its installation detail
                // moves below the main section so the three measured scales are preserved.
                bool tall = height > 83;
                var mainCentre = new Point2d(152, tall ? 235 : 203);
                // ANSI horizontal text needs ~15 mm between stacked vertical dimensions: CP009 keeps
                // its archive annotation but sits 20 mm further right so the left stack fits.
                if (data.Art == Cp009 && !tall) mainCentre = new Point2d(mainCentre.X + 20, mainCentre.Y);
                var fullCentre = new Point2d(Math.Min(350, (!tall && height > 60 ? 380 : 407) - width / 2), tall ? 194 : 247);
                var main = ViewMatrix(center, mainCentre, scale);
                var full = ViewMatrix(center, fullCentre, 1);
                var scaled = Outlines(tr, ms, geometry, main, .3);
                var lifeSize = Outlines(tr, ms, geometry, full, 0);
                var solid = new Hatch();
                ms.AppendEntity(solid); tr.AddNewlyCreatedDBObject(solid, true);
                solid.SetHatchPattern(HatchPatternType.PreDefined, "SOLID"); solid.Layer = "Model";
                solid.HatchStyle = HatchStyle.Normal; solid.Associative = true;
                foreach (var loop in lifeSize.OrderByDescending(p => Math.Abs(p.Area)))
                    solid.AppendLoop(solid.NumberOfLoops == 0 ? HatchLoopTypes.Outermost : HatchLoopTypes.Default,
                        new ObjectIdCollection(new[] { loop.ObjectId }));
                solid.EvaluateHatch(true);
                var lo = geometry.Bounds.MinPoint.TransformBy(main); var hi = geometry.Bounds.MaxPoint.TransformBy(main);
                var sheet = new Sheet { GeneratedScale = scale, GeneratedRegion = (Sheet.Pt(lo), Sheet.Pt(hi)) };
                foreach (var loop in scaled) sheet.AddPolyArcs(loop);
                foreach (var marker in Checks.Markers(sheet, 1 / scale))
                    Append(tr, ms, new Circle(new Point3d(marker.At.X, marker.At.Y, 0), Vector3d.ZAxis, marker.R), Settings.MarkerLayer);
                Caption(tr, ms, style, mainCentre.X, mainCentre.Y - height * scale / 2 - 8, "SCALE " + ProfileData.Number(scale) + ":1");
                double captionY = fullCentre.Y - height / 2 - 7;
                if (tall && captionY < 111)
                    Caption(tr, ms, style, fullCentre.X, fullCentre.Y + height / 2 + 2, "SCALE 1:1");
                else
                    Caption(tr, ms, style, fullCentre.X, captionY, "SCALE 1:1");

                bool cp009Ansi = data.Art == Cp009 && !tall;
                var beforeDetail = height > 60 || cp009Ansi ? new HashSet<ObjectId>(ms.Cast<ObjectId>()) : null;
                bool detail = false;
                string detailStatus;
                if (archiveDetail && data.Art == Cp009)
                    detail = ArchiveDimensions.TryInstalledDetail(db, tr, ms, scaled, mainCentre, scale, out detailStatus);
                else
                    detailStatus = ProfileDetail.Render(tr, ms, data.Art, source, picked, out detail, assembly, crop);
                if (cp009Ansi && detail)
                {
                    // The main view moved 20 mm right for ANSI text; Detail A follows 16 mm so the
                    // main view's 24.13 dimension line stays clear of the detail's labels.
                    var added = ms.Cast<ObjectId>().Where(id => !beforeDetail.Contains(id)).ToList();
                    var shiftDetail = Matrix3d.Displacement(new Vector3d(16, 0, 0));
                    double detailLeft = double.PositiveInfinity;
                    foreach (ObjectId id in added)
                    {
                        var e = (Entity)tr.GetObject(id, OpenMode.ForWrite);
                        e.TransformBy(shiftDetail);
                        if (e is Polyline || e is Hatch) try { detailLeft = Math.Min(detailLeft, e.GeometricExtents.MinPoint.X); } catch { }
                    }
                    if (!double.IsInfinity(detailLeft))
                    {
                        foreach (ObjectId id in added)
                            if (tr.GetObject(id, OpenMode.ForWrite) is Dimension d) { Ansi.Style(d); d.RecomputeDimensionBlock(true); }
                        Ansi.SpaceLeftStack(tr, ms, detailLeft, 30, 6, 13);
                    }
                }
                else if (beforeDetail != null && detail)
                {
                    var shift = Matrix3d.Displacement(tall ? new Vector3d(-202, -22, 0) : new Vector3d(0, -10, 0));
                    foreach (ObjectId id in ms.Cast<ObjectId>().Where(id => !beforeDetail.Contains(id)))
                        ((Entity)tr.GetObject(id, OpenMode.ForWrite)).TransformBy(shift);
                }
                var fields = data.Fields(geometry, scale, detail, designer);
                var seen = new HashSet<string>();
                DBText scaleField = null;
                string Fill(string text) => Token.Replace(text, m =>
                {
                    string key = m.Groups[1].Value;
                    if (!fields.TryGetValue(key, out var v)) throw new InvalidOperationException("Unknown title token " + key);
                    seen.Add(key); return v;
                });
                foreach (var item in title)
                {
                    if (item is DBText dt && Token.IsMatch(dt.TextString))
                    {
                        dt.UpgradeOpen();
                        string placeholder = dt.TextString;
                        if (placeholder.Contains("@SCALE@")) scaleField = dt;
                        dt.TextString = Fill(placeholder);
                        if (placeholder == "@CIR_CIRCLE_MM@" || placeholder == "@PERIMETER_OUT_MM@" ||
                            placeholder == "@WEIGHT_KG_M@" || placeholder == "@CR_SEC_AREA_MM2@")
                            dt.WidthFactor = 1;
                        if (!dt.IsDefaultAlignment) dt.AdjustAlignment(db);
                    }
                    else if (item is MText mt && Token.IsMatch(mt.Contents))
                    { mt.UpgradeOpen(); mt.Contents = Fill(mt.Contents); }
                }
                foreach (var key in new[] { "ART_NO", "PROFILE_NO", "MATERIAL", "SCALE", "JXX_CM4", "JYY_CM4", "CR_SEC_AREA_MM2", "WEIGHT_KG_M", "PERIMETER_OUT_MM", "CIR_CIRCLE_MM" })
                    if (!seen.Contains(key)) throw new InvalidOperationException("The template is missing its " + key + " field.");
                var c = new Point2d(-20 - geometry.CircleRadius, 190);
                var catalogue = CatalogueReference.Copy(tr, ms, source, picked, geometry.CircleCenter, c);
                Append(tr, ms, new Circle(new Point3d(c.X, c.Y, 0), Vector3d.ZAxis, geometry.CircleRadius), "Lines");
                var properties = new MText
                {
                    Location = new Point3d(c.X, c.Y, 0),
                    TextStyleId = style,
                    TextHeight = 3.5,
                    Width = 0,
                    Contents = data.Properties(fields, geometry)
                };
                Append(tr, ms, properties, catalogue.Layer);
                // Measure laid-out glyphs so differing fonts, names and kern values keep the same gap.
                var textBounds = properties.GeometricExtents;
                properties.Location += new Vector3d(c.X - geometry.CircleRadius - PropertiesGapMm - textBounds.MaxPoint.X,
                    c.Y - (textBounds.MinPoint.Y + textBounds.MaxPoint.Y) / 2, 0);

                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                if (nod.Contains(Metadata)) throw new InvalidOperationException("Start from the blank Autsheet template.");
                var record = new Xrecord();
                nod.SetAt(Metadata, record); tr.AddNewlyCreatedDBObject(record, true);
                record.Data = new ResultBuffer(new TypedValue(40, scale), new TypedValue(10, lo), new TypedValue(10, hi));
                var dimstyles = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                if (!dimstyles.Has("S-Skal-5")) throw new InvalidOperationException("The template is missing S-Skal-5.");
                db.Dimstyle = dimstyles["S-Skal-5"];
                db.SetDimstyleData((DimStyleTableRecord)tr.GetObject(db.Dimstyle, OpenMode.ForRead));
                db.Dimlfac = 1 / scale; db.Dimscale = .7; db.Dimtxt = 4; db.Dimtxsty = style;
                db.Dimasz = 1.5; db.DimfxlenOn = false;
                db.Dimexe = 1; db.Dimexo = .625; db.Dimgap = .625;
                db.Clayer = layers["Dimensions"]; db.Insunits = UnitsValue.Millimeters;
                Ansi.Style(db);
                string dimensionStatus = "";
                if (data.Art == Cp009 && ArchiveDimensions.TryRender(db, tr, ms, scaled, mainCentre, scale, out dimensionStatus))
                    ArchiveDimensions.TryVisibleSurface(db, tr, ms, scaled, mainCentre, scale, fullCentre);
                Ansi.Sheet(tr, ms);   // archive annotation in ANSI style before the automatic set is placed around it
                Ansi.SpaceLeftStack(tr, ms, lo.X);
                // Automatic dimensions also run after the CP009 archive set: features the archive
                // already shows are skipped, so only its missing sizes and radii are added.
                // Datum A first, so that the sizes route around it (J0010 style; the CP009 archive brings its own).
                string datumStatus = data.Art != Cp009 ? Datums.Base(db, tr, ms, geometry, mainCentre, scale) : "";
                var dimensions = ProfileDimensions.Render(db, tr, ms, geometry, mainCentre, scale);
                dimensionStatus = (dimensionStatus.Length == 0 ? "" : dimensionStatus + " ") + dimensions.Summary;
                // J0010 style: parallelism to A on the top face, after the sizes.
                if (data.Art != Cp009)
                    dimensionStatus += "\n" + datumStatus + " " + Datums.Parallel(db, tr, ms, geometry, mainCentre, scale);
                if (dimensions.Unplaced.Count > 0)
                    dimensionStatus += "\nReview these measurements:\n" + string.Join("\n", dimensions.Unplaced);
                if (scaleField != null)
                {
                    var bounds = scaleField.GeometricExtents;
                    var cellEdge = title.OfType<Line>().Where(line =>
                        Math.Abs(line.EndPoint.X - line.StartPoint.X) < .01 && line.StartPoint.X > bounds.MinPoint.X &&
                        Math.Min(line.EndPoint.Y,line.StartPoint.Y) <= bounds.MinPoint.Y &&
                        Math.Max(line.EndPoint.Y,line.StartPoint.Y) >= bounds.MaxPoint.Y)
                        .Select(line => line.StartPoint.X).DefaultIfEmpty(double.PositiveInfinity).Min();
                    // ASME Y14.3: third-angle projection symbol at the right end of the scale cell.
                    if (!double.IsInfinity(cellEdge))
                    {
                        // Centre the symbol between the cell's own top and bottom lines and keep it 1 mm clear of them.
                        double x = cellEdge - 6;
                        var rows = title.OfType<Line>().Where(line => Math.Abs(line.EndPoint.Y - line.StartPoint.Y) < .01 &&
                            Math.Min(line.StartPoint.X, line.EndPoint.X) <= x && Math.Max(line.StartPoint.X, line.EndPoint.X) >= x)
                            .Select(line => line.StartPoint.Y).ToList();
                        double textMid = (bounds.MinPoint.Y + bounds.MaxPoint.Y) / 2;
                        double top = rows.Where(y => y > textMid).DefaultIfEmpty(textMid + 4).Min();
                        double bottom = rows.Where(y => y < textMid).DefaultIfEmpty(textMid - 4).Max();
                        double size = Math.Max(2, Math.Min(4, top - bottom - 2 * Settings.ClearanceMm));
                        Ansi.ThirdAngleSymbol(tr, ms, cellEdge - 1.5, (top + bottom) / 2, scaleField.Layer, size);
                        cellEdge -= 13;
                    }
                    if (bounds.MaxPoint.X > cellEdge - 1)
                    {
                        scaleField.TextString = Regex.Replace(scaleField.TextString, @"\s*:\s*", ":").Replace(" ;", ";");
                        if (!scaleField.IsDefaultAlignment) scaleField.AdjustAlignment(db);
                        bounds = scaleField.GeometricExtents;
                        if (bounds.MaxPoint.X > cellEdge - 1)
                            scaleField.WidthFactor *= (cellEdge - 1 - bounds.MinPoint.X) / (bounds.MaxPoint.X - bounds.MinPoint.X);
                    }
                }
                Ansi.Sheet(tr, ms);
                var finished = Sheet.Read(tr, db);
                var collisions = Checks.DimensionLines(finished)
                    .Concat(Checks.Clearance(finished).Where(i => i.Kind == "OVERLAP")).ToList();
                dimensionStatus += collisions.Count == 0 ? " Dimension overlap check passed." :
                    "\nDimension overlaps to review:\n" + string.Join("\n", collisions.Select(i => i.Msg));
                tr.Commit();
                return detailStatus + " " + dimensionStatus;
            }
        }

        static Matrix3d ViewMatrix(Point2d from, Point2d to, double scale) =>
            Matrix3d.Displacement(new Vector3d(to.X - scale * from.X, to.Y - scale * from.Y, 0)) * Matrix3d.Scaling(scale, Point3d.Origin);

        static List<Polyline> Outlines(Transaction tr, BlockTableRecord ms, ProfileGeometry g, Matrix3d transform, double width)
        {
            var result = new List<Polyline>();
            foreach (var original in g.Loops)
            {
                var outline = new Polyline(original.NumberOfVertices);
                for (int i = 0; i < original.NumberOfVertices; i++)
                    outline.AddVertexAt(i, original.GetPoint2dAt(i), original.GetBulgeAt(i), 0, 0);
                outline.Closed = true; outline.TransformBy(transform);
                outline.ConstantWidth = width; Append(tr, ms, outline, "Model"); result.Add(outline);
            }
            return result;
        }

        static void Caption(Transaction tr, BlockTableRecord ms, ObjectId style, double x, double y, string value)
        {
            var text = new DBText
            {
                TextString = value,
                TextStyleId = style,
                Height = Ansi.Text,
                HorizontalMode = TextHorizontalMode.TextCenter,
                Position = new Point3d(x, y, 0),
                AlignmentPoint = new Point3d(x, y, 0)
            };
            Append(tr, ms, text, "Text"); text.AdjustAlignment(ms.Database);
        }

        static void Append(Transaction tr, BlockTableRecord ms, Entity e, string layer)
        {
            ms.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); e.Layer = layer;
        }
    }
}
