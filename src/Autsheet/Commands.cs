using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autsheet.Cad;
using Autsheet.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(Autsheet.Commands))]

namespace Autsheet
{
    public class Commands
    {
        static Document Doc => AcApp.DocumentManager.MdiActiveDocument;

        /// <summary>ASCHECK: report problems on the current sheet. Changes nothing.</summary>
        [CommandMethod("ASCHECK", CommandFlags.Modal)]
        public void Check()
        {
            var doc = Doc; var ed = doc.Editor;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var s = Sheet.Read(tr, doc.Database);
                double lfac = Checks.MainLfac(s);
                var issues = Checks.All(s, lfac);
                Report(doc, "ASCHECK", s, lfac, issues, null);
                tr.Commit();
            }
        }

        /// <summary>ASFIX: fix what is safe, mark the rest with red circles on layer Autsheet-Flags, write the report.</summary>
        [CommandMethod("ASFIX", CommandFlags.Modal)]
        public void Fix() => RunFix();

        /// <summary>AS: shortcut for ASFIX.</summary>
        [CommandMethod("AS", CommandFlags.Modal)]
        public void FixShort() => RunFix();

        static void RunFix()
        {
            var doc = Doc; var db = doc.Database;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                ClearFlags(tr, db);
                var s = Sheet.Read(tr, db);
                double lfac = Checks.MainLfac(s);
                var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                var done = new List<Issue>();

                foreach (var i in Checks.Format(s).Where(x => x.Kind == "FORMAT"))
                {
                    var d = (Dimension)tr.GetObject(i.Id, OpenMode.ForWrite);
                    d.DimfxlenOn = false; d.Dimdsep = '.';
                    if (d.Dimdec > 3) d.Dimdec = 3;
                    d.RecomputeDimensionBlock(true); s.Refresh(d, tr);
                    var info = s.Dims.FirstOrDefault(x => x.Id == i.Id);
                    if (info != null) { info.FixedExtension = false; info.Decimals = d.Dimdec; info.Separator = '.'; }
                    i.Fix = "extension lines reach the feature, 3 decimals at most, point as decimal separator"; done.Add(i);
                }
                foreach (var i in Checks.Duplicates(s))
                {
                    var e = (Entity)tr.GetObject(i.Id, OpenMode.ForWrite);
                    s.Texts.RemoveAll(t => t.Src == i.Id); s.Segs.RemoveAll(g => g.Src == i.Id); s.Dims.RemoveAll(d => d.Id == i.Id);
                    e.Erase(); i.Fix = "erased"; done.Add(i);
                }
                foreach (var i in Checks.ClosedLoops(s))
                {
                    var d = (Dimension)tr.GetObject(i.Id, OpenMode.ForWrite);
                    var t = d.DimensionText ?? "";
                    d.DimensionText = Ansi.Reference(t.Length == 0 ? "<>*" : t.Contains("<>") ? t.Replace("<>", "<>*") : t + "*");
                    d.Dimtol = false;
                    if (d.Dimclrt.ColorIndex == 1) d.Dimclrt = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7);
                    d.RecomputeDimensionBlock(true); s.Refresh(d, tr);
                    var info = s.Dims.FirstOrDefault(x => x.Id == i.Id);
                    if (info != null) { info.Starred = true; info.HasTol = false; info.Text = d.DimensionText; }
                    i.Fix = "shown as reference (in parentheses), tolerance removed"; done.Add(i);
                }
                foreach (var (i, drop) in Checks.RepeatedRadii(s))
                {
                    // candidates in preference order; take the first whose "nX" text is clear (or can be moved clear)
                    var cands = new List<ObjectId> { i.Id }; cands.AddRange(drop.Select(d => d.Id));
                    ObjectId chosen = ObjectId.Null; string moved = null;
                    foreach (var cid in cands)
                    {
                        var dc = (Dimension)tr.GetObject(cid, OpenMode.ForWrite);
                        string before = dc.DimensionText ?? "";
                        var t = System.Text.RegularExpressions.Regex.Replace(before, @"^\s*\d+\s*[XxХх]\s*", "");
                        dc.DimensionText = $"{(int)i.R}X " + (t.Length == 0 ? "<>" : t);
                        dc.RecomputeDimensionBlock(true); s.Refresh(dc, tr);
                        var others = cands.Where(x => x != cid).ToList();
                        // ignore the copies that will be erased
                        var hold = s.Texts.Where(x => others.Contains(x.Src)).ToList(); var holdS = s.Segs.Where(x => others.Contains(x.Src)).ToList();
                        s.Texts.RemoveAll(x => others.Contains(x.Src)); s.Segs.RemoveAll(x => others.Contains(x.Src));
                        bool clear = s.Texts.Where(x => x.Src == cid && x.Subject).All(x => Checks.Level(s, x, out _) == 0);
                        if (!clear && TryMoveText(s, tr, cid, out var how)) { clear = true; moved = how; }
                        if (clear || cid == cands.Last() && chosen.IsNull) { chosen = cid; break; }
                        s.Texts.AddRange(hold); s.Segs.AddRange(holdS);
                        dc.DimensionText = before; dc.RecomputeDimensionBlock(true); s.Refresh(dc, tr);
                    }
                    if (chosen.IsNull) chosen = i.Id;
                    var erased = new List<string>();
                    foreach (var cid in cands.Where(x => x != chosen))
                    {
                        s.Texts.RemoveAll(x => x.Src == cid); s.Segs.RemoveAll(g => g.Src == cid); s.Dims.RemoveAll(x => x.Id == cid);
                        ((Entity)tr.GetObject(cid, OpenMode.ForWrite)).Erase(); erased.Add(cid.Handle.ToString());
                    }
                    i.Id = chosen;
                    i.Fix = $"kept {chosen.Handle} as {(int)i.R}X{(moved != null ? ", " + moved : "")}, erased {string.Join(", ", erased)}"; done.Add(i);
                }
                foreach (var i in Checks.DetailStars(s, lfac))
                {
                    var d = (Dimension)tr.GetObject(i.Id, OpenMode.ForWrite);
                    var t = d.DimensionText ?? "";
                    d.DimensionText = Ansi.Reference(t.Length == 0 ? "<>*" : t.Contains("<>") ? t.Replace("<>", "<>*") : t + "*");
                    d.Dimtol = false; d.RecomputeDimensionBlock(true);
                    if (d.OwnerId == ms.ObjectId) s.Refresh(d, tr);
                    i.Fix = "shown as reference (in parentheses), tolerance removed"; done.Add(i);
                }
                foreach (var i in Checks.Markers(s, lfac))
                {
                    if (i.Kind == "MARKER-MISSING")
                    {
                        var c = new Circle(new Point3d(i.At.X, i.At.Y, 0), Vector3d.ZAxis, i.R);
                        if (LayerExists(tr, db, Settings.MarkerLayer)) c.Layer = Settings.MarkerLayer;
                        ms.AppendEntity(c); tr.AddNewlyCreatedDBObject(c, true);
                        i.Fix = "circle added";
                    }
                    else { ((Entity)tr.GetObject(i.Id, OpenMode.ForWrite)).Erase(); i.Fix = "erased"; }
                    done.Add(i);
                }
                for (int pass = 0; pass < 3; pass++)          // a move can disturb a neighbour, so repeat until stable
                {
                    int moved = 0;
                    var todo = Checks.Clearance(s);
                    foreach (var i in todo.Where(x => x.Kind == "OVERLAP").Concat(todo.Where(x => x.Kind == "CLOSE")))
                        if (TryMoveText(s, tr, i.Id, out var how)) { i.Fix = how; done.Add(i); moved++; }
                    if (moved == 0) break;
                }

                // a radius leader that crosses another dimension: swing its text round the corner
                foreach (var dim in s.Dims.Where(x => !x.InBlock).ToList())
                    if (tr.GetObject(dim.Id, OpenMode.ForRead) is RadialDimension && Checks.DimStrokeHits(s, dim.Id) > 0 &&
                        TryMoveText(s, tr, dim.Id, out var swung, reduceHits: true))
                        done.Add(new Issue { Kind = "DIM-LINE", Id = dim.Id, Msg = $"\"{dim.Shown}\" ({dim.Handle}) crossed another dimension", Fix = swung });

                foreach (var i in Checks.TextOverlaps(s))         // overflowing single-line text: squeeze it to fit its cell
                    if (Squeeze(s, tr, i.Id, out var how) || TryMoveText(s, tr, i.Id, out how)) { i.Fix = how; done.Add(i); }

                var left = Checks.Clearance(s).Concat(Checks.TextOverlaps(s)).Concat(Checks.DimensionLines(s)).Concat(Checks.Format(s)).Concat(Checks.ClosedLoops(s)).Concat(Checks.LeaderDirections(s)).ToList();
                Report(doc, "ASFIX", s, lfac, left, done);
                tr.Commit();
            }
        }

        /// <summary>ASCLEAR: delete Autsheet's red flag circles.</summary>
        [CommandMethod("ASCLEAR", CommandFlags.Modal)]
        public void ClearCmd()
        {
            var doc = Doc;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                int n = ClearFlags(tr, doc.Database);
                tr.Commit();
                doc.Editor.WriteMessage($"\nAutsheet: {n} flag(s) removed.\n");
            }
        }

        /// <summary>ASMATE: in an assembly, list the profiles touching the picked one (for the Detail A M 1:1 view).</summary>
        [CommandMethod("ASMATE", CommandFlags.Modal)]
        public void Mate()
        {
            var doc = Doc; var ed = doc.Editor; var db = doc.Database;
            var peo = new PromptEntityOptions("\nPick the profile (block reference): ");
            peo.SetRejectMessage("\nPick a block reference.");
            peo.AddAllowedClass(typeof(BlockReference), false);
            var per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;
            var pdo = new PromptDistanceOptions("\nContact tolerance <0.5>: ") { AllowNegative = false, AllowZero = false, DefaultValue = 0.5, UseDefaultValue = true };
            var pdr = ed.GetDistance(pdo);
            double tol = pdr.Status == PromptStatus.OK ? pdr.Value : 0.5;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                var me = (BlockReference)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                var mine = Outline(tr, me);
                var ext = me.GeometricExtents;
                var owner = (BlockTableRecord)tr.GetObject(me.OwnerId, OpenMode.ForRead);
                var found = new SortedDictionary<string, int>();
                foreach (ObjectId id in owner)
                {
                    if (id == me.ObjectId || !(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                    Extents3d e; try { e = br.GeometricExtents; } catch { continue; }
                    if (e.MinPoint.X > ext.MaxPoint.X + tol || e.MaxPoint.X < ext.MinPoint.X - tol || e.MinPoint.Y > ext.MaxPoint.Y + tol || e.MaxPoint.Y < ext.MinPoint.Y - tol) continue;
                    var other = Outline(tr, br);
                    if (!mine.Any(a => other.Any(b => Geo.SegDist(a, b) <= tol))) continue;
                    string name = Name(tr, br);
                    found[name] = found.TryGetValue(name, out var n) ? n + 1 : 1;
                }
                ed.WriteMessage($"\nAutsheet: {Name(tr, me)} touches {found.Count} part type(s):");
                foreach (var kv in found) ed.WriteMessage($"\n  {kv.Key}" + (kv.Value > 1 ? $"  x{kv.Value}" : ""));
                ed.WriteMessage("\n");
                tr.Commit();
            }
        }

        // ---------- helpers ----------

        static string Name(Transaction tr, BlockReference br)
        {
            var id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            return ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
        }

        static List<Seg> Outline(Transaction tr, BlockReference br)
        {
            var s = new Sheet();
            s.Add(br, br.ObjectId, false, 1, tr);
            return s.Segs.Select(g => g.S).ToList();
        }

        static P? AlongLine(Dimension d)
        {
            if (d is RotatedDimension r) return new P(Math.Cos(r.Rotation), Math.Sin(r.Rotation));
            if (d is AlignedDimension a)
            {
                var v = new P(a.XLine2Point.X - a.XLine1Point.X, a.XLine2Point.Y - a.XLine1Point.Y);
                return v.Len < 1e-9 ? (P?)null : v.Unit;
            }
            return null;
        }

        static bool TryMoveText(Sheet s, Transaction tr, ObjectId id, out string how, bool reduceHits = false)
        {
            how = null;
            var mine = s.Texts.FirstOrDefault(t => t.Src == id && !t.InBlk);
            if (mine == null || s.LeaderOfText.ContainsKey(id)) return false;
            var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
            var u = mine.Box.U; var v = u.Perp;
            var offs = new List<P>();
            if (ent is RadialDimension rd)
            {
                // radius text: slide it outward along the leader (away from the centre) first, then sideways
                var c = Sheet.Pt(rd.Center);
                var outward = (mine.Box.C - c).Unit;
                foreach (var k in new[] { 2.0, 4, 6, 8, 10, 12, 15 }) offs.Add(outward * k);
                foreach (var k in new[] { 2.0, -2.0, 4.0, -4.0 }) foreach (var m in new[] { 2.0, 4, 6, 8, 10 }) offs.Add(outward * m + outward.Perp * k);
                // then all the way round the corner: every 15 degrees, at growing distance from the centre,
                // nearest to the present text first
                var ring = new List<P>();
                foreach (var r in new[] { 5.0, 7, 9, 11, 13, 16, 20 })
                    for (int a = 0; a < 360; a += 15)
                    {
                        double t = a * Math.PI / 180;
                        ring.Add(c + new P(Math.Cos(t), Math.Sin(t)) * r - mine.Box.C);
                    }
                offs.AddRange(ring.OrderBy(o => o.Len));
            }
            foreach (var k in Settings.TextMoveSteps) offs.Add(u * k);
            foreach (var k in new[] { 2.0, -2.0, 4.0, -4.0 }) offs.Add(v * k);
            foreach (var k in new[] { 2.0, -2.0 }) foreach (var m in Settings.TextMoveSteps) offs.Add(u * m + v * k);

            int baseCross = Checks.Crossings(s, id);
            int baseHits = Checks.DimStrokeHits(s, id);
            if (reduceHits && baseHits == 0) return false;
            int allowHits = reduceHits ? baseHits - 1 : baseHits;
            bool Clean(Sheet sh, ObjectId x, int bc) => CleanAt(sh, x, bc) && Checks.DimStrokeHits(sh, x) <= allowHits;
            if (ent is Dimension d)
            {
                var orig = d.TextPosition; int origMove = d.Dimtmove;
                // ANSI unidirectional text on a vertical or slanted dimension: slide the text along its own
                // dimension line first (staggered, or past the extension lines with the line extended).
                var along = AlongLine(d);
                if (along.HasValue)
                {
                    foreach (var k in new[] { 3.0, -3, 6, -6, 9, -9, 12, -12, 16, -16, 20, -20, 25, -25, 30, -30, 40, -40, 50, -50 })
                    {
                        var o = along.Value * k;
                        d.Dimtmove = 0;
                        d.TextPosition = orig + new Vector3d(o.X, o.Y, 0);
                        d.RecomputeDimensionBlock(true); s.Refresh(d, tr);
                        if (Clean(s, id, baseCross)) { how = $"text slid {Checks.F(Math.Abs(k))} mm along its dimension line"; return true; }
                    }
                    d.Dimtmove = origMove; d.TextPosition = orig; d.RecomputeDimensionBlock(true); s.Refresh(d, tr);
                }
                foreach (var o in offs)
                {
                    if (!(d is RadialDimension)) d.Dimtmove = 1;
                    d.TextPosition = orig + new Vector3d(o.X, o.Y, 0);
                    d.RecomputeDimensionBlock(true); s.Refresh(d, tr);
                    if (Clean(s, id, baseCross)) { how = $"text moved {Checks.F(o.Len)} mm"; return true; }
                }
                d.Dimtmove = origMove; d.TextPosition = orig; d.RecomputeDimensionBlock(true); s.Refresh(d, tr);
                return false;
            }
            if (ent is MText mt)
            {
                var orig = mt.Location;
                foreach (var o in offs)
                {
                    mt.Location = orig + new Vector3d(o.X, o.Y, 0); s.Refresh(mt, tr);
                    if (Clean(s, id, baseCross)) { how = $"text moved {Checks.F(o.Len)} mm"; return true; }
                }
                mt.Location = orig; s.Refresh(mt, tr);
            }
            if (ent is DBText dt && !(dt is AttributeReference))
            {
                bool left = dt.Justify == AttachmentPoint.BaseLeft;
                var orig = left ? dt.Position : dt.AlignmentPoint;
                foreach (var o in offs)
                {
                    var np = orig + new Vector3d(o.X, o.Y, 0);
                    if (left) dt.Position = np; else dt.AlignmentPoint = np;
                    s.Refresh(dt, tr);
                    if (Clean(s, id, baseCross)) { how = $"text moved {Checks.F(o.Len)} mm"; return true; }
                }
                if (left) dt.Position = orig; else dt.AlignmentPoint = orig;
                s.Refresh(dt, tr);
            }
            return false;
        }

        static bool CleanAt(Sheet s, ObjectId id, int baseCross)
        {
            foreach (var t in s.Texts.Where(t => t.Src == id && !t.InBlk))
            {
                if (Checks.Level(s, t, out _, overlapOnly: !t.Subject) != 0) return false;
                // an Autsheet A3 sheet: moved text stays inside the drawing frame (20 mm left margin, 5 mm elsewhere)
                if (s.GeneratedScale > 0 && t.Box.Corners().Any(c => c.X < 21 || c.X > 414 || c.Y < 6 || c.Y > 291)) return false;
            }
            foreach (var g in s.Segs.Where(g => g.Src == id))       // its new leader/dimension lines keep 1 mm from other text
                foreach (var t in s.Texts)
                    if (t.Src != id && t.Box.Grow(Settings.ClearanceMm).Hits(g.S)) return false;
            return Checks.Crossings(s, id) <= baseCross;                   // and cross the outline no more than before
        }

        /// <summary>Narrow a model-space single-line text (width factor down to 0.6) until it no longer touches anything.</summary>
        static bool Squeeze(Sheet s, Transaction tr, ObjectId id, out string how)
        {
            how = null;
            if (id.IsNull) return false;
            var obj = tr.GetObject(id, OpenMode.ForWrite);
            if (obj is MText mt)
            {
                double h0 = mt.TextHeight;
                for (double f = 0.95; f >= 0.75 - 1e-9; f -= 0.05)
                {
                    mt.TextHeight = h0 * f; s.Refresh(mt, tr);
                    if (s.Texts.Where(x => x.Src == id).All(x => Checks.Level(s, x, out _, overlapOnly: true) < 2)) { how = $"text height {Checks.F(h0)} -> {Checks.F(h0 * f)}"; return true; }
                }
                mt.TextHeight = h0; s.Refresh(mt, tr);
                return false;
            }
            if (!(obj is DBText t) || t is AttributeReference) return false;
            double orig = t.WidthFactor;
            for (double f = orig * 0.95; f >= 0.6 - 1e-9; f -= orig * 0.05)
            {
                t.WidthFactor = f; s.Refresh(t, tr);
                var mine = s.Texts.Where(x => x.Src == id).ToList();
                if (mine.All(x => Checks.Level(s, x, out _, overlapOnly: true) < 2)) { how = $"width factor {Checks.F(orig)} -> {Checks.F(f)}"; return true; }
            }
            t.WidthFactor = orig; s.Refresh(t, tr);
            return false;
        }

        static bool LayerExists(Transaction tr, Database db, string name) =>
            ((LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead)).Has(name);

        static void Flag(Transaction tr, Database db, BlockTableRecord ms, P at)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(Settings.FlagLayer))
            {
                lt.UpgradeOpen();
                var l = new LayerTableRecord { Name = Settings.FlagLayer, Color = Color.FromColorIndex(ColorMethod.ByAci, 1), IsPlottable = false };
                lt.Add(l); tr.AddNewlyCreatedDBObject(l, true);
            }
            var c = new Circle(new Point3d(at.X, at.Y, 0), Vector3d.ZAxis, 3.0) { Layer = Settings.FlagLayer };
            ms.AppendEntity(c); tr.AddNewlyCreatedDBObject(c, true);
        }

        static int ClearFlags(Transaction tr, Database db)
        {
            int n = 0;
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId id in ms)
                if (tr.GetObject(id, OpenMode.ForRead) is Entity e && e.Layer == Settings.FlagLayer) { e.UpgradeOpen(); e.Erase(); n++; }
            return n;
        }

        static void Report(Document doc, string cmd, Sheet s, double lfac, List<Issue> left, List<Issue> done)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Autsheet {cmd}  {DateTime.Now:yyyy-MM-dd HH:mm}  {doc.Name}");
            sb.AppendLine($"Main view: DIMLFAC {Checks.F(lfac)} (scale {Checks.F(1 / lfac)}:1), {s.Dims.Count} dimensions, {s.Texts.Count(t => t.Subject)} annotation texts checked, clearance {Checks.F(Settings.ClearanceMm)} mm");
            if (done != null)
            {
                sb.AppendLine(); sb.AppendLine($"FIXED ({done.Count})");
                foreach (var i in done) sb.AppendLine($"  {i.Kind,-15} {i.Msg}  -> {i.Fix}");
            }
            sb.AppendLine(); sb.AppendLine(done == null ? $"FOUND ({left.Count})" : $"LEFT FOR YOU ({left.Count})");
            foreach (var g in left.GroupBy(i => i.Kind))
                foreach (var i in g) sb.AppendLine($"  {i.Kind,-15} {i.Msg}  at {i.At}");
            sb.AppendLine(); sb.AppendLine("ANSI H35.2-2024 table lookups (information; circumscribing circle under 10 in assumed).");
            sb.AppendLine("House display rounds converted values upward to 0.01 mm. For enclosed cavities, select column 4 using the perpendicular opening per Table 11.2 note 8 and check the corner minimum. Open gaps depend on the witness distance from the leg base.");
            foreach (var l in Checks.Tolerances(s, lfac)) sb.AppendLine(l);

            string path;
            try
            {
                string dir = Path.IsPathRooted(doc.Name) ? Path.GetDirectoryName(doc.Name) : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                path = Path.Combine(dir, Path.GetFileNameWithoutExtension(doc.Name) + "-Autsheet.txt");
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch { path = null; }

            var ed = doc.Editor;
            int ov = left.Count(i => i.Kind == "OVERLAP" || i.Kind == "TEXT-OVERLAP" || i.Kind == "DIM-LINE");
            ed.WriteMessage($"\nAutsheet {cmd}: " + (done != null ? $"{done.Count} fixed, " : "") + $"{left.Count} {(done != null ? "left" : "found")} ({ov} overlaps).");
            foreach (var g in left.GroupBy(i => i.Kind)) ed.WriteMessage($"\n  {g.Key}: {g.Count()}");
            ed.WriteMessage(path != null ? $"\n  Report: {path}\n" : "\n  Report could not be written.\n");
        }
    }
}
