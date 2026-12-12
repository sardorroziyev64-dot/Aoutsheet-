using System;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Autsheet.Cad
{
    /// <summary>ASME Y14.5 / Y14.2 drafting rules applied to every generated sheet:
    /// 3 mm lettering (tolerances the same height), 3 mm arrowheads, 1.5 mm extension gap,
    /// 3 mm extension past the dimension line, unidirectional (horizontal) text,
    /// reference dimensions in parentheses, "SCALE n:1" labels and the third-angle symbol.</summary>
    public static class Ansi
    {
        public const double Text = 3, Arrow = 3, ExtensionGap = 1.5, ExtensionPast = 3, TextGap = 1;

        public static void Style(Database db)
        {
            db.Dimscale = 1; db.Dimtxt = Text; db.Dimasz = Arrow; db.Dimexo = ExtensionGap; db.Dimexe = ExtensionPast;
            db.Dimgap = TextGap; db.Dimtfac = 1; db.DimfxlenOn = false; db.Dimdsep = '.'; db.Dimtih = true; db.Dimtoh = true; db.Dimtad = 0; db.Dimjust = 0;
        }

        public static void Style(Dimension d)
        {
            d.Dimscale = 1; d.Dimtxt = Text; d.Dimasz = Arrow; d.Dimexo = ExtensionGap; d.Dimexe = ExtensionPast;
            d.Dimgap = TextGap; d.Dimtfac = 1;
            d.DimfxlenOn = false; d.Dimdsep = '.';
            if (d.Dimdec > 3) d.Dimdec = 3;
            // Unidirectional: all dimension text reads from the bottom of the sheet, centred in the dimension line.
            d.Dimtih = true; d.Dimtoh = true; d.Dimtad = 0; d.Dimjust = 0;
            d.Dimsah = false; d.Dimblk = ObjectId.Null; d.Dimblk1 = ObjectId.Null; d.Dimblk2 = ObjectId.Null;
            d.DimensionText = Reference(d.DimensionText);
        }

        /// <summary>A reference dimension is enclosed in parentheses: "&lt;&gt;*" becomes "(&lt;&gt;)".</summary>
        public static string Reference(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains("*")) return text;
            var t = text.Replace("*", "").TrimEnd();
            if (t.Length == 0) return "(<>)";
            return t.Contains("<>") ? t.Replace("<>", "(<>)") : "(" + t + ")";
        }

        public static bool IsReference(string text) =>
            !string.IsNullOrEmpty(text) && (text.Contains("*") || text.Contains("(<>)") || Regex.IsMatch(text, @"^\s*(\d+\s*[XxХх]\s*)?\(.*\)\s*$"));

        static readonly Regex ScaleLabel = new Regex(@"\b[MМ]\s*(\d+(?:\.\d+)?)\s*:\s*(\d+(?:\.\d+)?)");   // Latin or Cyrillic M
        static readonly Regex WholeLabel = new Regex(@"^\s*[MМ]\s*\d+(?:\.\d+)?\s*:\s*\d+(?:\.\d+)?\s*$");
        static readonly Regex BareScale = new Regex(@"^\s*(\d+(?:\.\d+)?)\s*:\s*(\d+(?:\.\d+)?)\s*$");

        public static string ScaleText(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = ScaleLabel.Replace(s, "SCALE $1:$2");
            s = Regex.Replace(s, @"\bDetail\s+([A-Z])\b", "DETAIL $1");
            return BareScale.IsMatch(s) ? BareScale.Replace(s, "SCALE $1:$2") : s;
        }

        static readonly Regex LegendRx = new Regex(@"Dimensions\s+for\s+reference\s*([-–—])\s*\*", RegexOptions.IgnoreCase);

        /// <summary>The template's reference legend still shows the old "*" mark; ASME Y14.5 uses parentheses.</summary>
        public static string Legend(string s) =>
            string.IsNullOrEmpty(s) ? s : LegendRx.Replace(s, m => "Reference dimensions " + m.Groups[1].Value + " ( )");

        /// <summary>Final pass over the model space of a finished sheet.</summary>
        public static void Sheet(Transaction tr, BlockTableRecord ms)
        {
            // The template's scale ruler block (named "линейуа" in OPC67-A3.dwt) carries its own "М 1 : 1"
            // label: relabel any block text that is exactly such a scale label.
            var blocks = (BlockTable)tr.GetObject(ms.Database.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId bid in blocks)
            {
                var block = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (block.IsLayout || block.IsFromExternalReference) continue;
                foreach (ObjectId id in block)
                {
                    var o = tr.GetObject(id, OpenMode.ForRead);
                    if (o is DBText rt && (WholeLabel.IsMatch(rt.TextString) || Legend(rt.TextString) != rt.TextString))
                    {
                        rt.UpgradeOpen(); rt.TextString = Legend(WholeLabel.IsMatch(rt.TextString) ? ScaleText(rt.TextString) : rt.TextString);
                        if (!rt.IsDefaultAlignment) rt.AdjustAlignment(ms.Database);
                    }
                    else if (o is MText bm && Legend(bm.Contents) != bm.Contents) { bm.UpgradeOpen(); bm.Contents = Legend(bm.Contents); }
                }
            }

            foreach (ObjectId id in ms)
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                switch (e)
                {
                    case Dimension d:
                        d.UpgradeOpen(); Style(d); d.RecomputeDimensionBlock(true); break;
                    case FeatureControlFrame f:
                        f.UpgradeOpen(); f.Dimscale = 1; f.Dimtxt = Text; f.Dimgap = TextGap; break;
                    case Leader l:
                        l.UpgradeOpen(); l.Dimscale = 1; l.Dimasz = Arrow; break;
                    case DBText t:
                        var s = Legend(ScaleText(t.TextString));
                        if (s != t.TextString) { t.UpgradeOpen(); t.TextString = s; if (t.Height < Text) t.Height = Text; if (!t.IsDefaultAlignment) t.AdjustAlignment(ms.Database); }
                        break;
                    case MText m:
                        var c = m.Contents;
                        var n = Legend(ScaleText(c));
                        if (n != c) { m.UpgradeOpen(); m.Contents = n; }
                        break;
                }
            }
        }

        /// <summary>Vertical dimensions left of the view, re-spaced from the view outward so that
        /// their horizontal text clears the neighbouring dimension lines.</summary>
        public static void SpaceLeftStack(Transaction tr, BlockTableRecord ms, double viewLeft,
            double reach = double.PositiveInfinity, double first = 10.5, double step = 14.5)
        {
            var stack = ms.Cast<ObjectId>()
                .Select(id => tr.GetObject(id, OpenMode.ForRead) as RotatedDimension)
                .Where(d => d != null && Math.Abs(Math.Cos(d.Rotation)) < 1e-6 && d.DimLinePoint.X < viewLeft - .5
                            && d.DimLinePoint.X > viewLeft - reach)
                .OrderByDescending(d => d.DimLinePoint.X).ToList();
            for (int i = 0; i < stack.Count; i++)
            {
                var d = stack[i]; d.UpgradeOpen();
                double x = viewLeft - first - step * i;
                double y = (d.XLine1Point.Y + d.XLine2Point.Y) / 2;
                d.DimLinePoint = new Point3d(x, d.DimLinePoint.Y, 0);
                d.Dimtmove = 0; d.TextPosition = new Point3d(x, y, 0);
                d.RecomputeDimensionBlock(true);
            }
        }

        /// <summary>ASME Y14.3 third-angle projection symbol: end view circles on the left,
        /// truncated cone on the right with its small end toward the circles.</summary>
        public static void ThirdAngleSymbol(Transaction tr, BlockTableRecord ms, double right, double centreY, string layer, double d = 4)
        {
            // d = large diameter; the symbol is 11 mm wide at d = 4 and keeps its proportions
            double cx = right - 11 + d / 2;
            void Add(Entity e) { ms.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); e.Layer = layer; }
            Add(new Circle(new Point3d(cx, centreY, 0), Vector3d.ZAxis, d / 2));
            Add(new Circle(new Point3d(cx, centreY, 0), Vector3d.ZAxis, d / 4));
            double x0 = right - 5, x1 = right;
            var cone = new Polyline(4);
            cone.AddVertexAt(0, new Point2d(x0, centreY - d / 4), 0, 0, 0);
            cone.AddVertexAt(1, new Point2d(x1, centreY - d / 2), 0, 0, 0);
            cone.AddVertexAt(2, new Point2d(x1, centreY + d / 2), 0, 0, 0);
            cone.AddVertexAt(3, new Point2d(x0, centreY + d / 4), 0, 0, 0);
            cone.Closed = true;
            Add(cone);
        }
    }
}
