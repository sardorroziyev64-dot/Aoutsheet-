using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;

namespace Autsheet.Cad
{
    internal sealed class ProfileData
    {
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Art { get; private set; }
        public string ProfileNumber => Text("PROFILE_NO");
        public string Material { get; private set; }
        public bool IsBase => Art.StartsWith("OPC.67.SR", StringComparison.OrdinalIgnoreCase);

        public static ProfileData Read(BlockReference block, Transaction tr)
        {
            var data = new ProfileData();
            var def = (BlockTableRecord)tr.GetObject(block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord, OpenMode.ForRead);
            foreach (ObjectId id in def)
                if (tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && ad.Constant)
                    data.values[ad.Tag] = ad.TextString.Trim();
            foreach (ObjectId id in block.AttributeCollection)
                if (tr.GetObject(id, OpenMode.ForRead) is AttributeReference ar)
                    data.values[ar.Tag] = ar.TextString.Trim();
            data.Art = data.Text("ART_NO", def.Name).ToUpperInvariant();
            if (!Regex.IsMatch(data.Art, @"^OPC\.67\.[A-Z]+\d+$"))
                throw new InvalidOperationException("Select an OPC.67 profile reference with a profile block name or ART_NO attribute.");
            var material = data.Text("MATERIAL");
            data.Material = material.Length == 0 || Regex.IsMatch(material, @"^(алюминий|aluminum|aluminium)( alloy)?$", RegexOptions.IgnoreCase)
                ? "6063-T6" : material;
            return data;
        }

        string Text(string key, string fallback = "") =>
            values.TryGetValue(key, out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : fallback;

        public void SetProfileNumber(string number) { values["PROFILE_NO"] = number.Trim(); }

        public static string Number(double value, int decimals = 3) =>
            value.ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);

        double Numeric(string key, double fallback, bool signed = false)
        {
            var raw = Text(key).Replace(',', '.');
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                && !double.IsNaN(x) && !double.IsInfinity(x) && (signed || x > 0) ? x : fallback;
        }

        public Dictionary<string, string> Fields(ProfileGeometry g, double scale, bool detail, string designer)
        {
            var area = Numeric("CR_SEC_AREA_MM2", g.Area);
            var mass = Numeric("WEIGHT_KG_M", area * Numeric("DENSITY_KG_M3", 2700) / 1000000);
            var scaleText = Number(scale) + ":1; (1:1)";
            if (detail) scaleText += IsBase ? "; 4:1" : "; 1:1";
            return new Dictionary<string, string>
            {
                ["ART_NO"] = Art,
                ["PROFILE_NO"] = ProfileNumber,
                ["MATERIAL"] = Material,
                ["SCALE"] = scaleText,
                ["FILE"] = Art + ".dwg",
                ["DESIGNER"] = designer,
                ["DATE"] = DateTime.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                ["JXX_CM4"] = Number(Numeric("JXX_CM4", g.Ixx / 10000), 5),
                ["JYY_CM4"] = Number(Numeric("JYY_CM4", g.Iyy / 10000), 5),
                ["IXY_CM4"] = Number(Numeric("IXY_CM4", g.Ixy / 10000, true), 5),
                ["CR_SEC_AREA_MM2"] = Number(area, 2),
                ["WEIGHT_KG_M"] = Number(mass, 3),
                ["PERIMETER_OUT_MM"] = Number(Numeric("PERIMETER_OUT_MM", g.PerimeterOut), 2),
                ["CIR_CIRCLE_MM"] = Number(Numeric("CIR_CIRCLE_MM", 2 * g.CircleRadius), 2)
            };
        }

        public string Properties(Dictionary<string, string> f, ProfileGeometry g)
        {
            string Pair(double a, double b, double divisor) => Number(a / divisor, 4) + " / " + Number(b / divisor, 4);
            string Moduli(string axis, double plus, double minus) =>
                Text("W" + axis + "_SIGMA_PLUS_CM3", Number(plus / 1000, 4)) + " / " +
                Text("W" + axis + "_SIGMA_MINUS_CM3", Number(minus / 1000, 4));
            string[] lines = {
                "Art № " + f["ART_NO"], "Profile № " + f["PROFILE_NO"],
                "Ixx = " + Text("JXX_CM4", f["JXX_CM4"]) + " cm⁴", "Iyy = " + Text("JYY_CM4", f["JYY_CM4"]) + " cm⁴",
                "Wx σ+ / σ− = " + Moduli("X", g.WxPlus, g.WxMinus) + " cm³",
                "Wy σ+ / σ− = " + Moduli("Y", g.WyPlus, g.WyMinus) + " cm³",
                "Ixy = " + Text("IXY_CM4", f["IXY_CM4"]) + " cm⁴", "ix / iy = " + Pair(g.IxRadius,g.IyRadius,1) + " mm",
                "Kern X+ / X− = " + Pair(g.KernXPlus,g.KernXMinus,1) + " mm",
                "Kern Y+ / Y− = " + Pair(g.KernYPlus,g.KernYMinus,1) + " mm",
                "Cr.sec area = " + Text("CR_SEC_AREA_MM2", f["CR_SEC_AREA_MM2"]) + " mm²", "Weight = " + Text("WEIGHT_KG_M", f["WEIGHT_KG_M"]) + " kg/m",
                "Perimeter Out = " + Text("PERIMETER_OUT_MM", f["PERIMETER_OUT_MM"]) + " mm", "Cir.Circle Ø = " + Text("CIR_CIRCLE_MM", f["CIR_CIRCLE_MM"]) + " mm"
            };
            return string.Join(@"\P", lines.Select(s => s.Replace(@"\", @"\\").Replace("{", @"\{").Replace("}", @"\}")));
        }
    }
}
