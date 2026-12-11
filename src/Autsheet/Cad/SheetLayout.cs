using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Autsheet.Cad
{
    /// <summary>Gives a generated sheet the J0010 paper layout: one "A3" layout, A3 landscape,
    /// monochrome.ctb, plotted 1:1 through a locked viewport that shows the 420 × 297 frame.</summary>
    public static class SheetLayout
    {
        public const string Name = "A3";
        // J0010's A3 layout: AutoCAD PDF (General Documentation) with its printable margins.
        static readonly string[] Devices = { "AutoCAD PDF (General Documentation).pc3", "DWG To PDF.pc3" };
        const string Media = "ISO_full_bleed_A3_(420.00_x_297.00_MM)";
        const string StyleSheet = "monochrome.ctb";
        static readonly Point2d FrameCentre = new Point2d(210, 148.5);
        // J0010's viewport, in paper mm; it shows model (210, 148.5) at 1:1.
        static readonly Point2d PaperCentre = new Point2d(209.742, 150.519);
        const double ViewportWidth = 440.023, ViewportHeight = 316.014;

        /// <summary>Run with <paramref name="db"/> as the working database and its document locked.</summary>
        public static string Setup(Database db)
        {
            var manager = LayoutManager.Current;
            var names = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in dict)
                {
                    var l = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                    if (!l.ModelType) names.Add(l.LayoutName);
                }
                tr.Commit();
            }
            if (names.Count == 0) manager.CreateLayout(Name);
            else
            {
                string keep = names.Contains(Name) ? Name : names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).First();
                foreach (var other in names.Where(n => n != keep)) manager.DeleteLayout(other);
                if (keep != Name) manager.RenameLayout(keep, Name);
            }

            string note = "";
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var layout = (Layout)tr.GetObject(manager.GetLayoutId(Name), OpenMode.ForWrite);
                try
                {
                    using (var ps = new PlotSettings(false))
                    {
                        ps.CopyFrom(layout);
                        var v = PlotSettingsValidator.Current;
                        string used = null;
                        foreach (var device in Devices)
                            try { v.SetPlotConfigurationName(ps, device, Media); used = device; break; }
                            catch (Autodesk.AutoCAD.Runtime.Exception) { }
                        if (used == null) throw new InvalidOperationException("no PDF plotter with " + Media);
                        v.RefreshLists(ps);
                        v.SetPlotPaperUnits(ps, PlotPaperUnit.Millimeters);
                        v.SetPlotRotation(ps, PlotRotation.Degrees000);
                        v.SetPlotType(ps, Autodesk.AutoCAD.DatabaseServices.PlotType.Layout);
                        v.SetUseStandardScale(ps, true);
                        v.SetStdScaleType(ps, StdScaleType.StdScale1To1);
                        v.SetPlotOrigin(ps, new Point2d(0, 0));
                        try { v.SetCurrentStyleSheet(ps, StyleSheet); } catch { note = " Plot style " + StyleSheet + " not found."; }
                        // As in J0010: preview and plot through monochrome.ctb with lineweights,
                        // so the A3 tab shows black lines exactly as printed.
                        ps.ShowPlotStyles = true;
                        ps.PlotPlotStyles = true;
                        ps.PrintLineweights = true;
                        layout.CopyFrom(ps);
                    }
                }
                catch (System.Exception ex)
                {
                    note = " A3 page setup skipped (" + ex.Message + ").";
                }

                // Replace any template viewports with one that frames the sheet at 1:1.
                var paper = (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
                var overall = layout.GetViewports();
                ObjectId keepId = overall.Count > 0 ? overall[0] : ObjectId.Null;
                foreach (ObjectId id in paper)
                    if (id != keepId && tr.GetObject(id, OpenMode.ForRead) is Viewport old)
                    { old.UpgradeOpen(); old.Erase(); }

                // Open the A3 tab showing the whole page, like J0010 (the template's view is zoomed in).
                if (!keepId.IsNull && tr.GetObject(keepId, OpenMode.ForWrite) is Viewport sheetView)
                {
                    sheetView.ViewCenter = new Point2d(PaperCentre.X, PaperCentre.Y);
                    sheetView.ViewHeight = ViewportHeight * 1.05;
                }

                var vp = new Viewport
                {
                    CenterPoint = new Point3d(PaperCentre.X, PaperCentre.Y, 0),
                    Width = ViewportWidth,
                    Height = ViewportHeight
                };
                paper.AppendEntity(vp);
                tr.AddNewlyCreatedDBObject(vp, true);
                var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (layers.Has("Defpoints")) vp.Layer = "Defpoints";
                vp.ViewDirection = Vector3d.ZAxis;
                vp.ViewTarget = Point3d.Origin;
                vp.ViewCenter = FrameCentre;
                vp.ViewHeight = ViewportHeight;
                vp.CustomScale = 1;
                vp.On = true;
                vp.GridOn = false;   // J0010's A3 layout shows no grid
                vp.Locked = true;
                tr.Commit();
            }
            return "Layout " + Name + ": A3 landscape, 1:1, " + StyleSheet + "." + note;
        }
    }
}
