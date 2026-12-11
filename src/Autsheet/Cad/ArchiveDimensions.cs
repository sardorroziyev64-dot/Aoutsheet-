using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Autsheet.Cad
{
    /// <summary>Native callouts from the article 12 drawing for OPC.67.CP009 / OP670070.</summary>
    internal static class ArchiveDimensions
    {
        private const string AssetName = "CP009-archive.dwg";
        private const double SourceScale = 4;
        private static readonly Point2d ArchiveMainCentre = new Point2d(172.78836, 166.26);
        private static readonly Point2d ArchiveDetailCentre = new Point2d(86.44709, 44.065);
        private static readonly Point2d ArchiveFullCentre = new Point2d(355.54709, 263.135);
        private static readonly Point2d DetailCentre = new Point2d(349.5, 172);

        // Article 12's main view has eleven linear dimensions, one angular and
        // seven radii. Preserve both 1.700 dimensions: one is vertical, one horizontal.
        private static readonly int[] MainHandles =
        {
            0x2AE74,0x2AE81,0x2AE8E,0x2AEA8,0x2AEB6,0x2AEC4,0x2AED2,0x2AEDF,
            0x2AEED,0x2AEFA,0x2AF07,0x2AF14,
            0x2AF2E,0x2AF44,0x2AF5A,0x2AF70,0x2AF86,0x2AF9C,0x2AFB2,
            // Two datum symbols and the flatness, parallelism and perpendicularity controls.
            0x2AFC7,0x2AFC8,0x2AFC9,0x2AFCA,0x2AFCB,0x2AFCC,
            0x2AFCD,0x2AFCE,0x2AFCF,0x2AFD0,0x2AFD1,0x2AFD2
        };

        private static readonly int[] DetailHandles =
        {
            // The selected profile, mating hatch, real mating edges, and the six
            // detail dimensions. Retain the archive's explicit reference asterisks.
            0x2AFD3,0x2AFD5,0x2AFD6,0x2AFD7,
            0x2AFD8,0x2AFE5,0x2AFF2,0x2B010,0x2B02E,0x2B04C
        };

        public static bool TryRender(Database db, Transaction tr, BlockTableRecord ms,
            IReadOnlyList<Polyline> scaled, Point2d mainCentre, double scale, out string status)
        {
            if (Math.Abs(scale - SourceScale) > 1e-8)
            {
                status = "The archived CP009 main annotation layout uses 4:1.";
                return false;
            }
            return Render(db, tr, ms, scaled, mainCentre, scale, false, out status);
        }

        public static bool TryInstalledDetail(Database db, Transaction tr, BlockTableRecord ms,
            IReadOnlyList<Polyline> scaled, Point2d mainCentre, double scale, out string status)
        {
            return Render(db, tr, ms, scaled, mainCentre, scale, true, out status);
        }

        public static bool TryVisibleSurface(Database db, Transaction tr, BlockTableRecord ms,
            IReadOnlyList<Polyline> scaled, Point2d mainCentre, double scale, Point2d fullCentre)
        {
            var path = Path.Combine(Path.GetDirectoryName(typeof(ArchiveDimensions).Assembly.Location), AssetName);
            if (!File.Exists(path) || !(scale > 0) || scaled.Count != 1) return false;
            using (var archive = new Database(false, true))
            {
                archive.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                archive.CloseInput(true);
                using (var read = archive.TransactionManager.StartOpenCloseTransaction())
                {
                    var reference = (Polyline)read.GetObject(Id(archive, 0x2AE6F), OpenMode.ForRead);
                    if (!SameContour(reference, scaled[0], mainCentre, scale)) return false;
                    // The measured material face runs from vertex 19 through 24.
                    // The archive's dashed graphical indicator is offset 2 mm from this face.
                    double faceLength = (reference.GetDistanceAtParameter(24) -
                                         reference.GetDistanceAtParameter(19)) / SourceScale;
                    if (Math.Abs(faceLength - 82.87263) > 0.0001) return false;
                    var delta = fullCentre - ArchiveFullCentre;
                    var entities = Copy(archive, tr, ms, new[] {0x2AE73, 0x269E9, 0x269EA, 0x2AE11}, delta);
                    var note = (MText)entities[0x2AE11];
                    note.Location = new Point3d(290,285,0);
                    // Preserve the dashed marker even on a template whose Lines layer is continuous.
                    var srcPath = (Polyline)read.GetObject(Id(archive,0x2AE73),OpenMode.ForRead);
                    var sourceLayer = (LayerTableRecord)read.GetObject(srcPath.LayerId,OpenMode.ForRead);
                    var sourceType = (LinetypeTableRecord)read.GetObject(sourceLayer.LinetypeObjectId,OpenMode.ForRead);
                    var types = (LinetypeTable)tr.GetObject(db.LinetypeTableId,OpenMode.ForRead);
                    if (!types.Has(sourceType.Name))
                    {
                        using (var mapping = new IdMapping())
                            archive.WblockCloneObjects(new ObjectIdCollection(new[] {sourceType.ObjectId}),
                                db.LinetypeTableId, mapping, DuplicateRecordCloning.Ignore, false);
                    }
                    entities[0x2AE73].LinetypeId = types[sourceType.Name];
                }
            }
            return true;
        }

        private static bool Render(Database db, Transaction tr, BlockTableRecord ms,
            IReadOnlyList<Polyline> scaled, Point2d mainCentre, double scale, bool detail, out string status)
        {
            string path = Path.Combine(Path.GetDirectoryName(typeof(ArchiveDimensions).Assembly.Location), AssetName);
            if (!File.Exists(path))
            {
                status = "The CP009 archive drawing is missing beside the plug-in.";
                return false;
            }
            using (var archive = new Database(false, true))
            {
                archive.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                archive.CloseInput(true);
                using (var read = archive.TransactionManager.StartOpenCloseTransaction())
                {
                    var reference = (Polyline)read.GetObject(Id(archive, 0x2AE6F), OpenMode.ForRead);
                    if (!(scale > 0) || scaled.Count != 1 ||
                        !SameContour(reference, scaled[0], mainCentre, scale))
                    {
                        status = "The selected section differs from the archived CP009 contour.";
                        return false;
                    }

                    var handles = detail ? DetailHandles : MainHandles;
                    Vector2d move = detail ? DetailCentre - ArchiveDetailCentre : mainCentre - ArchiveMainCentre;
                    var entities = Copy(archive, tr, ms, handles, move);
                    if (detail)
                    {
                        // Keep native extension origins on the actual mating surfaces.
                        // In the archive the three small gap labels touch the 1:1 silhouette.
                        var width = (RotatedDimension)entities[0x2AFD8];
                        width.DimLinePoint = new Point3d(349.5,204,0);
                        width.TextPosition = new Point3d(349.5,205,0);
                        width.RecomputeDimensionBlock(true);
                        SetDetailLane((RotatedDimension)entities[0x2AFF2],336,180,340,196);
                        SetDetailLane((RotatedDimension)entities[0x2B010],328,188,316,188);
                        SetDetailLane((RotatedDimension)entities[0x2B02E],366,188,382,188);
                    }
                    else
                    {
                        var smallRadius = (RadialDimension)entities[0x2AFB2];
                        // Shorten the existing radial leader along its original bearing.
                        smallRadius.TextPosition = smallRadius.Center +
                            (smallRadius.TextPosition - smallRadius.Center) * 0.5;
                        smallRadius.RecomputeDimensionBlock(true);
                    }
                }
            }
            if (detail)
            {
                var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                var caption = new MText
                {
                    Location = new Point3d(DetailCentre.X, 147, 0),
                    Attachment = AttachmentPoint.TopCenter,
                    TextHeight = 2.5,
                    TextStyleId = styles.Has("ГОСТ тип А") ? styles["ГОСТ тип А"] : db.Textstyle,
                    Contents = "DETAIL A   SCALE 1:1\\PArchive installation / OP670070"
                };
                ms.AppendEntity(caption);
                tr.AddNewlyCreatedDBObject(caption, true);
                caption.Layer = "Text";
                status = "Archived CP009 installation drawn at 1:1 with six source dimensions.";
            }
            else status = "Applied 19 native CP009 archive dimensions, datums A and B and three geometric controls.";
            return true;
        }

        private static ObjectId Id(Database db, int handle) =>
            db.GetObjectId(false, new Handle(handle), 0);

        private static Dictionary<int,Entity> Copy(Database source,Transaction tr,BlockTableRecord ms,
            int[] handles,Vector2d offset)
        {
            var ids = new ObjectIdCollection(handles.Select(h => Id(source,h)).ToArray());
            var move = Matrix3d.Displacement(new Vector3d(offset.X,offset.Y,0));
            using (var mapping = new IdMapping())
            {
                source.WblockCloneObjects(ids,ms.ObjectId,mapping,DuplicateRecordCloning.Ignore,false);
                var copies = mapping.Cast<IdPair>().Where(pair => pair.IsCloned)
                    .ToDictionary(pair => pair.Key,pair => pair.Value);
                var entities = handles.ToDictionary(h => h,
                    h => (Entity)tr.GetObject(copies[Id(source,h)],OpenMode.ForWrite));
                foreach (var hatch in entities.Values.OfType<Hatch>())
                    if (hatch.Associative) hatch.Associative = false;
                foreach (var entity in entities.Values) entity.TransformBy(move);
                return entities;
            }
        }

        private static void SetDetailLane(RotatedDimension d,double x,double y,double tx,double ty)
        {
            d.DimLinePoint = new Point3d(x,y,0);
            // Carry the thin extension lines to the archived witness origins.
            // Their x ranges are disjoint: the left slot ends at 326.845 while
            // the adjacent vertical gap begins at 328.253 paper mm.
            d.DimfxlenOn = false;
            d.Dimtmove = 1;
            d.TextPosition = new Point3d(tx,ty,0);
            d.RecomputeDimensionBlock(true);
        }

        private static bool SameContour(Polyline archive, Polyline current, Point2d centre, double scale)
        {
            if (!archive.Closed || !current.Closed ||
                archive.NumberOfVertices != current.NumberOfVertices) return false;
            int count = archive.NumberOfVertices;
            // The original drawing rounded its coordinates to 0.00001 paper mm.
            // Check individual vertices and signed bulges in true mm, permitting
            // changing the starting vertex or reversing traversal of the same shape.
            for (int start = 0; start < count; start++)
            foreach (int direction in new[] {1,-1})
            {
                bool matches = true;
                for (int i = 0; i < count; i++)
                {
                    int j = (start + direction*i + count) % count;
                    Vector2d a = (archive.GetPoint2dAt(i) - ArchiveMainCentre) / SourceScale;
                    Vector2d b = (current.GetPoint2dAt(j) - centre) / scale;
                    double bulge = direction > 0 ? current.GetBulgeAt(j) : -current.GetBulgeAt((j+count-1)%count);
                    if ((a-b).Length > 0.0001 || Math.Abs(archive.GetBulgeAt(i) - bulge) > 0.000001)
                    {
                        matches = false;
                        break;
                    }
                }
                if (matches) return true;
            }
            return false;
        }
    }
}
