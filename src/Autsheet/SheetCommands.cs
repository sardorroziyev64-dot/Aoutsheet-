using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autsheet.Cad;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(Autsheet.SheetCommands))]

namespace Autsheet
{
    public sealed class SheetCommands
    {
        [CommandMethod("ASSHEET", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void CreateSheet()
        {
            var docs = AcApp.DocumentManager;
            var source = docs.MdiActiveDocument;
            var ed = source.Editor;
            using (var host = System.Diagnostics.Process.GetCurrentProcess())
            {
                if (host.ProcessName.Equals("accoreconsole", StringComparison.OrdinalIgnoreCase))
                {
                    ed.WriteMessage("\nASSHEET opens a second drawing. Run it in desktop AutoCAD.");
                    return;
                }
            }
            ProfileGeometry pending = null;
            try
            {
                var template = Path.Combine(Path.GetDirectoryName(typeof(SheetCommands).Assembly.Location), "OPC67-A3.dwt");
                if (!File.Exists(template)) throw new FileNotFoundException("The Autsheet A3 template is missing beside the loaded DLL.", template);
                var picked = PickProfile(ed);
                if (picked.IsNull) return;

                ProfileData data;
                using (var tr = source.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var br = (BlockReference)tr.GetObject(picked, OpenMode.ForRead);
                    data = ProfileData.Read(br, tr);
                    pending = ProfileGeometry.Read(tr, br);
                }
                if (data.ProfileNumber.Length == 0)
                {
                    var id = ed.GetString(new PromptStringOptions("\nProfile number (blank to leave unassigned): "));
                    if (id.Status != PromptStatus.OK && id.Status != PromptStatus.None) return;
                    data.SetProfileNumber(id.StringResult ?? "");
                }
                double preferred = ProfileSheet.DefaultScale(data, pending);
                if (preferred <= 0) throw new InvalidOperationException("The profile exceeds the available A3 view.");
                double scale;
                do
                {
                    var ans = ed.GetDouble(new PromptDoubleOptions("\nMain view scale, drawing mm per profile mm")
                    {
                        AllowZero = false,
                        AllowNegative = false,
                        AllowNone = true,
                        DefaultValue = preferred,
                        UseDefaultValue = true
                    });
                    if (ans.Status != PromptStatus.OK && ans.Status != PromptStatus.None) return;
                    scale = ans.Status == PromptStatus.None ? preferred : ans.Value;
                    if (!ProfileSheet.Fits(pending, scale)) ed.WriteMessage("\nThat view would extend outside the A3 drawing area. Choose a smaller scale.");
                } while (!ProfileSheet.Fits(pending, scale));

                string assemblyFile = null; bool useCurrent = false, archiveDetail = false; Extents3d? crop = null;
                if (data.IsBase)
                {
                    var choice = ChooseDetail(ed, "\n4:1 feature detail", "Skip", "Window", "Skip");
                    if (choice.Status != PromptStatus.None && choice.Status != PromptStatus.OK) return;
                    if (choice.StringResult == "Window")
                    {
                        var a = ed.GetPoint("\nFirst feature window corner: "); if (a.Status != PromptStatus.OK) return;
                        var b = ed.GetCorner(new PromptCornerOptions("\nOpposite feature window corner: ", a.Value));
                        if (b.Status != PromptStatus.OK) return;
                        var rect = new Extents3d(a.Value, a.Value); rect.AddPoint(b.Value);
                        rect.TransformBy(ed.CurrentUserCoordinateSystem); crop = rect;
                    }
                }
                else
                {
                    var choice = data.Art == ProfileSheet.Cp009
                        ? ChooseDetail(ed, "\nInstalled detail source", "Archive", "Archive", "Current", "File", "Skip")
                        : ChooseDetail(ed, "\nInstalled detail source", "Current", "Current", "File", "Skip");
                    if (choice.Status != PromptStatus.OK && choice.Status != PromptStatus.None) return;
                    var mode = string.IsNullOrEmpty(choice.StringResult) ? (data.Art == ProfileSheet.Cp009 ? "Archive" : "Current") : choice.StringResult;
                    useCurrent = mode == "Current";
                    archiveDetail = mode == "Archive";
                    if (choice.StringResult == "File")
                    {
                        var file = ed.GetFileNameForOpen(new PromptOpenFileOptions("\nSelect the assembly DWG") { Filter = "AutoCAD drawing (*.dwg)|*.dwg" });
                        if (file.Status != PromptStatus.OK) return;
                        assemblyFile = file.StringResult;
                    }
                }
                var name = ed.GetString(new PromptStringOptions("\nDesigner name (blank to leave unsigned): ") { AllowSpaces = true });
                if (name.Status != PromptStatus.OK && name.Status != PromptStatus.None) return;

                var geometry = pending;
                var designer = name.StringResult ?? "";
                docs.ExecuteInApplicationContext(_ => OpenSheet(source, template, picked, data, geometry,
                    scale, designer, useCurrent, assemblyFile, crop, archiveDetail), null);
                pending = null; // OpenSheet owns the transient geometry from this point.
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nAutsheet: " + ex.Message);
            }
            finally { pending?.Dispose(); }
        }

        static void OpenSheet(Document source, string template, ObjectId picked, ProfileData data,
            ProfileGeometry geometry, double scale, string designer, bool useCurrent, string assemblyFile, Extents3d? crop, bool archiveDetail)
        {
            var docs = AcApp.DocumentManager;
            Document output = null;
            try
            {
                using (var external = assemblyFile == null ? null : new Database(false, true))
                {
                    if (external != null)
                    {
                        external.ReadDwgFile(assemblyFile, FileOpenMode.OpenForReadAndAllShare, true, null);
                        external.CloseInput(true);
                    }
                    // Open a copy of the template as a drawing instead of "new from template":
                    // docs.Add(template) makes AutoCAD use OPC67-A3.dwt for the user's next new tab.
                    string sheetPath = SheetCopy(template, data.Art);
                    output = docs.Open(sheetPath, false);
                    docs.MdiActiveDocument = output;
                    string detail;
                    using (output.LockDocument())
                    {
                        var previous = HostApplicationServices.WorkingDatabase;
                        try
                        {
                            HostApplicationServices.WorkingDatabase = output.Database;
                            detail = ProfileSheet.BuildWithOptions(output.Database, source.Database, picked, data, geometry, scale,
                                designer, useCurrent ? source.Database : external, crop, archiveDetail);
                            try { detail += " " + SheetLayout.Setup(output.Database); }
                            catch (System.Exception ex) { detail += " Layout setup skipped: " + ex.Message; }
                        }
                        finally { HostApplicationServices.WorkingDatabase = previous; }
                    }
                    // Keep the build message (datums, sizes left for review) next to the sheet, like the ASFIX report.
                    try
                    {
                        File.WriteAllText(Path.Combine(Path.GetDirectoryName(sheetPath), Path.GetFileNameWithoutExtension(sheetPath) + "-ASSHEET.txt"),
                            "Autsheet ASSHEET " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + data.Art + " at " + ProfileData.Number(scale) + ":1\r\n" +
                            "Version " + typeof(SheetCommands).Assembly.GetName().Version + "\r\n\r\n" + detail.Replace("\n", "\r\n") + "\r\n",
                            new System.Text.UTF8Encoding(true));
                    }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                    var completed = output; output = null;
                    using (completed.LockDocument())
                    using (var view = completed.Editor.GetCurrentView())
                    {
                        if (completed.Database.TileMode)
                        {
                            view.CenterPoint = new Point2d(210, 148.5); view.Width = 450; view.Height = 318;
                            completed.Editor.SetCurrentView(view);
                        }
                    }
                    // A new layout has no paper-space view until it is first shown: open the A3 tab once,
                    // fit the page, and return to Model so the A3 tab later opens on the whole sheet.
                    completed.SendStringToExecute("._ASFIX\n._-LAYOUT _S " + SheetLayout.Name + "\n._ZOOM _E\n._MODEL\n._REGENALL\n", true, false, false);
                    completed.Editor.WriteMessage("\n" + data.Art + " A3 sheet created at " + ProfileData.Number(scale) + ":1. " + detail +
                        "\nASFIX runs next and tidies the annotations; its report lists anything left. Use SAVEAS to keep this sheet in your project folder.");
                }
            }
            catch (System.Exception ex)
            {
                if (output != null)
                {
                    docs.MdiActiveDocument = source;
                    output.CloseAndDiscard();
                }
                source.Editor.WriteMessage("\nAutsheet: " + ex.Message);
            }
            finally { geometry.Dispose(); }
        }

        static string SheetCopy(string template, string art)
        {
            var folder = Path.Combine(Path.GetTempPath(), "Autsheet");
            Directory.CreateDirectory(folder);
            string safe = string.Concat((string.IsNullOrWhiteSpace(art) ? "Sheet" : art).Split(Path.GetInvalidFileNameChars()));
            string path = Path.Combine(folder, safe + " sheet.dwg");
            for (int i = 2; File.Exists(path); i++)
            {
                try { File.Delete(path); break; } catch (IOException) { } catch (UnauthorizedAccessException) { } // still open in AutoCAD
                path = Path.Combine(folder, safe + " sheet " + i + ".dwg");
            }
            File.Copy(template, path);
            File.SetAttributes(path, FileAttributes.Normal);
            return path;
        }

        static ObjectId PickProfile(Editor editor)
        {
            var selection = editor.SelectImplied();
            if (selection.Status == PromptStatus.OK && selection.Value.Count == 1)
            {
                var id = selection.Value.GetObjectIds()[0];
                if (id.ObjectClass.IsDerivedFrom(RXClass.GetClass(typeof(BlockReference))))
                    return id;
            }
            var options = new PromptEntityOptions("\nSelect an OPC.67 profile block: ");
            options.SetRejectMessage("\nSelect a profile block reference.");
            options.AddAllowedClass(typeof(BlockReference), false);
            var picked = editor.GetEntity(options);
            return picked.Status == PromptStatus.OK ? picked.ObjectId : ObjectId.Null;
        }

        static PromptResult ChooseDetail(Editor editor, string message, string defaultChoice, params string[] choices)
        {
            var options = new PromptKeywordOptions(message) { AllowNone = true };
            foreach (string choice in choices) options.Keywords.Add(choice);
            options.Keywords.Default = defaultChoice;
            return editor.GetKeywords(options);
        }
    }
}
