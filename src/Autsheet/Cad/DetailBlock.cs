using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Autsheet.Cad
{
    /// <summary>Detail A as one block reference named "Detail A", like the house drawings (J0002, J0010).
    /// The caption ("DETAIL A  SCALE 1:1 ...") stays outside the block.</summary>
    public static class DetailBlock
    {
        const string App = "AUTSHEET";
        const string Mark = "DETAIL-A";
        public const string Name = "Detail A";

        static void EnsureApp(Transaction tr, Database db)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(App)) return;
            rat.UpgradeOpen();
            var r = new RegAppTableRecord { Name = App };
            rat.Add(r); tr.AddNewlyCreatedDBObject(r, true);
        }

        static bool IsCaption(Entity e)
        {
            string t = e is MText m ? m.Contents : e is DBText d ? d.TextString : null;
            return t != null && t.TrimStart('{', ' ').ToUpperInvariant().Contains("DETAIL A");
        }

        public static void Tag(Transaction tr, Database db, IEnumerable<ObjectId> ids)
        {
            EnsureApp(tr, db);
            foreach (var id in ids.ToList())
            {
                var e = (Entity)tr.GetObject(id, OpenMode.ForWrite);
                if (IsCaption(e)) continue;
                e.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App),
                                           new TypedValue((int)DxfCode.ExtendedDataAsciiString, Mark));
            }
        }

        static bool Tagged(Entity e)
        {
            var rb = e.GetXDataForApplication(App);
            if (rb == null) return false;
            using (rb) return rb.AsArray().Any(v => v.Value as string == Mark);
        }

        /// <summary>Move every tagged model-space entity into a new block and insert it in place. Returns the count moved.</summary>
        public static int Make(Transaction tr, Database db)
        {
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
            var ids = new ObjectIdCollection();
            foreach (ObjectId id in ms)
                if (tr.GetObject(id, OpenMode.ForRead) is Entity e && !e.IsErased && Tagged(e))
                {
                    if (e is Dimension)                 // sizes stay outside the block, like the caption, so they can be edited
                    { e.UpgradeOpen(); e.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App)); continue; }
                    ids.Add(id);
                }
            if (ids.Count == 0) return 0;

            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
            string name = Name; int n = 2;
            while (bt.Has(name)) name = Name + " " + n++;
            var btr = new BlockTableRecord { Name = name, Origin = Point3d.Origin, Units = UnitsValue.Millimeters };
            var btrId = bt.Add(btr); tr.AddNewlyCreatedDBObject(btr, true);

            foreach (ObjectId id in ids)
                if (tr.GetObject(id, OpenMode.ForWrite) is Hatch h && h.Associative) h.Associative = false;
            var map = new IdMapping();
            db.DeepCloneObjects(ids, btrId, map, false);
            foreach (ObjectId id in ids)
            {
                var e = (Entity)tr.GetObject(id, OpenMode.ForWrite);
                e.Erase();
            }
            foreach (IdPair pair in map)
                if (pair.IsCloned && pair.IsPrimary && tr.GetObject(pair.Value, OpenMode.ForWrite) is Entity c) c.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App));

            var br = new BlockReference(Point3d.Origin, btrId);
            br.SetDatabaseDefaults(db);
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has("Dimensions")) br.Layer = "Dimensions";
            ms.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);
            return ids.Count;
        }
    }
}
