# Autsheet: full source code and build brief (handoff to another AI)

## Your task
You are continuing the AutoCAD .NET plug-in **Autsheet** (C#). The full current source code (version 0.4.0) is below. It builds and works. Keep it compiling for both targets, and return **complete files** (no "…rest unchanged").

1. **Keep the existing commands working:**
   - `ASCHECK` reports problems without changing anything.
   - `ASFIX` and its shortcut `AS` clean the sheet.
   - `ASCLEAR` removes old flags.
   - `ASMATE` finds the mating parts of a block.
2. **Add the new command `ASSHEET`**, following "docs/ASSHEET-plan.md" below. The user picks an OPC.67 profile block (attributes ART_NO, PROFILE_NO, JXX_CM4, JYY_CM4, IXY_CM4, CR_SEC_AREA_MM2, WEIGHT_KG_M, PERIMETER_OUT_MM, CIR_CIRCLE_MM, MATERIAL, DENSITY_KG_M3), and Autsheet builds the whole A3 sheet:
   - the frame and title block from a template DWG;
   - a 2:1 main view and a 1:1 view;
   - the properties text and the circumscribed circle;
   - the title-block values;
   - R0.254 marker circles at the unspecified-radius corners.
3. **Then the user adds the dimensions and runs `AS`.**

## Fixed rules (do not change)
- **Targets:** net48 for AutoCAD 2021–2024 and net8.0-windows for 2025–2026. Keep `UseWPF` in the csproj, or the build fails with a WindowsBase conflict.
- **Packaging:** the bundle is `%APPDATA%\Autodesk\ApplicationPlugins\Autsheet.bundle`. Build with `deploy\build.ps1` and install with `deploy\install.ps1`, with AutoCAD closed.
- **Sheet style (OPC.67 house style, not ASME Y14.2):**
  - aligned text, 2.8 mm high (1.75 mm where crowded);
  - dimension style S-Skal-5 on layer Dimensions;
  - text style "ГОСТ тип А".
- **Dimensioning:**
  - radius leaders point toward the arc centre;
  - repeated features are written "2X R…";
  - no duplicate sizes;
  - at least 1 mm clearance around text.
- **Tolerances** come from ANSI H35.2-2024 (Table 11.2 and Table 11.13), converted from inches and rounded up to 0.01 mm. They are already coded in Core/H352.cs, so don't invent other values.
- **Detail views:**
  - Profiles that clip onto other profiles (J, CP, PP, A, F, V, M) get an assembly "Detail A M 1:1" with the mating parts hatched. Repeated sizes there are reference sizes marked `*`, without tolerance.
  - Base SR profiles get enlarged "Detail A/B M 4:1" views instead.
- **Behaviour:**
  - Never draw red flag circles. Only write a report, `<dwg>-Autsheet.txt`.
  - Never save the user's drawing automatically.
- **Questions:** ask the user when a value is unclear. Two are open:
  - the material shows as "Алюминий" on the block, but the sheets use 6063-T6;
  - Wx, Wy, ix/iy and Kern are not attributes, so they must be computed from the outline.

## Source files

### src/Autsheet/Autsheet.csproj

````xml
<Project Sdk="Microsoft.NET.Sdk">

  <!--
    One source, two builds:
      net8.0-windows  → AutoCAD 2025–2026 (R25.x, .NET 8)          → bin\...\net8.0-windows\
      net48           → AutoCAD 2021–2024 (R24.x, .NET Framework)   → bin\...\net48\
    The bundle (deploy\Autsheet.bundle) holds both; AutoCAD loads the one for its version.
  -->
  <PropertyGroup>
    <TargetFrameworks>net8.0-windows;net48</TargetFrameworks>
    <UseWindowsForms>true</UseWindowsForms>
    <UseWPF>true</UseWPF>
    <PlatformTarget>x64</PlatformTarget>
    <AssemblyName>Autsheet</AssemblyName>
    <RootNamespace>Autsheet</RootNamespace>
    <Nullable>disable</Nullable>
    <LangVersion>latest</LangVersion>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <Version>0.4.0</Version>
    <AcadDir Condition="'$(AcadDir)' == ''">C:\Program Files\Autodesk\AutoCAD 2025</AcadDir>
  </PropertyGroup>

  <!-- AutoCAD 2025–2026: references from the installed AutoCAD 2025. -->
  <PropertyGroup Condition="'$(TargetFramework)' == 'net8.0-windows'">
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <ItemGroup>
  </ItemGroup>

  <ItemGroup Condition="'$(TargetFramework)' == 'net8.0-windows'">
    <Reference Include="accoremgd">
      <HintPath>$(AcadDir)\accoremgd.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="acdbmgd">
      <HintPath>$(AcadDir)\acdbmgd.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="acmgd">
      <HintPath>$(AcadDir)\acmgd.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>

  <!-- AutoCAD 2021–2024: Autodesk's official AutoCAD 2021 (R24.0) reference package. -->
  <ItemGroup Condition="'$(TargetFramework)' == 'net48'">
    <PackageReference Include="AutoCAD.NET" Version="24.0.0" ExcludeAssets="runtime" />
    <PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies.net48" Version="1.0.3" PrivateAssets="all" />
    <Reference Include="System.IO.Compression" />
  </ItemGroup>

</Project>

````

### src/Autsheet/Core/Settings.cs

````csharp
namespace Autsheet.Core
{
    /// <summary>
    /// The user's own sheet settings (agreed 2026-12-10, matching the archive OPC.67 sheets).
    /// They are house rules, not quoted from ASME Y14.5/Y14.2, which the user does not have.
    /// Sheets are drawn in Model space at 1:1 in paper millimetres, so drawing units = paper mm.
    /// </summary>
    public static class Settings
    {
        public const double ClearanceMm = 1.0;          // at least 1 mm between text and lines/other text
        public const double UnspecifiedRadius = 0.254;   // "Unspecified radii: R0.254 mm" note (true size)
        public const double RadialLeaderMaxDeg = 5.0;    // radius leader must point toward the arc's centre
        public const string FlagLayer = "Autsheet-Flags";
        public const string MarkerLayer = "Lines";       // R0.254 marker circles (J0009 style)
        public const string DimLayer = "Dimensions";
        public static readonly string[] SkipLayers = { "Defpoints", FlagLayer };
        public static readonly double[] TextMoveSteps = { 2, -2, 4, -4, 6, -6, 8, -8 };
    }
}

````

### src/Autsheet/Core/Geom.cs

````csharp
using System;

namespace Autsheet.Core
{
    /// <summary>2D point/vector without AutoCAD types, so the checks can be tested alone.</summary>
    public struct P
    {
        public double X, Y;
        public P(double x, double y) { X = x; Y = y; }
        public static P operator +(P a, P b) => new P(a.X + b.X, a.Y + b.Y);
        public static P operator -(P a, P b) => new P(a.X - b.X, a.Y - b.Y);
        public static P operator *(P a, double k) => new P(a.X * k, a.Y * k);
        public double Dot(P b) => X * b.X + Y * b.Y;
        public double Len => Math.Sqrt(X * X + Y * Y);
        public P Unit { get { var l = Len; return l < 1e-12 ? new P(1, 0) : new P(X / l, Y / l); } }
        public P Perp => new P(-Y, X);
        public static double Dist(P a, P b) => (a - b).Len;
        public override string ToString() => X.ToString("0.00") + "," + Y.ToString("0.00");
    }

    public struct Seg
    {
        public P A, B;
        public Seg(P a, P b) { A = a; B = b; }
    }

    /// <summary>Oriented box: centre, unit axis U (text direction), half sizes along U and its perpendicular.</summary>
    public struct Obb
    {
        public P C, U;
        public double Hu, Hv;
        public Obb(P c, P u, double hu, double hv) { C = c; U = u.Unit; Hu = hu; Hv = hv; }
        public P V => U.Perp;

        public Obb Grow(double g) => new Obb(C, U, Hu + g, Hv + g);

        /// <summary>Box from a base point, direction and the text's local extents (x0..x1 along U, y0..y1 along V).</summary>
        public static Obb FromLocal(P origin, P u, double x0, double x1, double y0, double y1)
        {
            u = u.Unit; var v = u.Perp;
            var c = origin + u * ((x0 + x1) / 2) + v * ((y0 + y1) / 2);
            return new Obb(c, u, Math.Abs(x1 - x0) / 2, Math.Abs(y1 - y0) / 2);
        }

        public P[] Corners()
        {
            var v = V;
            return new[] { C + U * Hu + v * Hv, C - U * Hu + v * Hv, C - U * Hu - v * Hv, C + U * Hu - v * Hv };
        }

        public bool Overlaps(Obb o)
        {
            foreach (var ax in new[] { U, V, o.U, o.V })
            {
                double r1 = Hu * Math.Abs(U.Dot(ax)) + Hv * Math.Abs(V.Dot(ax));
                double r2 = o.Hu * Math.Abs(o.U.Dot(ax)) + o.Hv * Math.Abs(o.V.Dot(ax));
                if (Math.Abs((o.C - C).Dot(ax)) > r1 + r2) return false;
            }
            return true;
        }

        /// <summary>Liang-Barsky clip of the segment against the box in its own frame.</summary>
        public bool Hits(Seg s)
        {
            var v = V;
            var a = s.A - C; var b = s.B - C;
            double x0 = a.Dot(U), y0 = a.Dot(v), dx = b.Dot(U) - x0, dy = b.Dot(v) - y0;
            double t0 = 0, t1 = 1;
            if (!Clip(-dx, x0 + Hu, ref t0, ref t1)) return false;
            if (!Clip(dx, Hu - x0, ref t0, ref t1)) return false;
            if (!Clip(-dy, y0 + Hv, ref t0, ref t1)) return false;
            if (!Clip(dy, Hv - y0, ref t0, ref t1)) return false;
            return true;
        }

        static bool Clip(double p, double q, ref double t0, ref double t1)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
    }

    public static class Geo
    {
        public static double SegDist(Seg s, Seg t)
        {
            if (Cross(s, t)) return 0;
            return Math.Min(Math.Min(PtSeg(s.A, t), PtSeg(s.B, t)), Math.Min(PtSeg(t.A, s), PtSeg(t.B, s)));
        }

        public static double PtSeg(P p, Seg s)
        {
            var d = s.B - s.A; double l2 = d.Dot(d);
            if (l2 < 1e-18) return P.Dist(p, s.A);
            double t = (p - s.A).Dot(d) / l2; t = t < 0 ? 0 : t > 1 ? 1 : t;
            return P.Dist(p, s.A + d * t);
        }

        static bool Cross(Seg s, Seg t)
        {
            double o1 = Orient(s.A, s.B, t.A), o2 = Orient(s.A, s.B, t.B), o3 = Orient(t.A, t.B, s.A), o4 = Orient(t.A, t.B, s.B);
            return o1 * o2 < 0 && o3 * o4 < 0;
        }

        static double Orient(P a, P b, P c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        /// <summary>Angle in degrees between two directions, ignoring sense (0..90).</summary>
        public static double LineAngle(P a, P b)
        {
            double c = Math.Abs(a.Unit.Dot(b.Unit));
            return Math.Acos(c > 1 ? 1 : c) * 180 / Math.PI;
        }
    }
}

````

### src/Autsheet/Core/H352.cs

````csharp
using System;

namespace Autsheet.Core
{
    /// <summary>
    /// ANSI H35.2-2024 values, copied from the user's file
    /// (D:\Codes\ANSI H35.2-2024 Dimensional Tolerances for Aluminum Mill Products.pdf).
    /// Table 11.2 (PDF p.26, printed p.24): profiles, circumscribing circle under 10 in, inches plus and minus.
    /// Table 11.13: corner and fillet radii.
    /// Results are converted to mm and rounded up to 0.01 mm.
    /// </summary>
    public static class H352
    {
        // Column 1 upper bounds of each row, inches (up thru 0.124 ... 8.000-9.999).
        static readonly double[] RowMax = { 0.124, 0.249, 0.499, 0.749, 0.999, 1.499, 1.999, 3.999, 5.999, 7.999, 9.999 };

        // Column 2: metal dimensions (75 % or more metal), all except those covered by column 3.
        static readonly double[] Col2Std = { 0.006, 0.007, 0.008, 0.009, 0.010, 0.012, 0.014, 0.024, 0.034, 0.044, 0.054 };
        static readonly double[] Col2Pre = { 0.004, 0.005, 0.005, 0.006, 0.007, 0.008, 0.009, 0.016, 0.022, 0.029, 0.036 };

        // Columns 4-9: space dimensions (more than 25 % space), by distance from base of leg. NaN = not given.
        static readonly double N = double.NaN;
        static readonly double[][] SpaceStd =
        {
            new[] { 0.010, 0.012, 0.014, 0.016, 0.018, 0.021, 0.024, 0.034, 0.044, 0.054, 0.064 }, // col 4: enclosed space, or 0.250-0.624 in
            new[] { 0.012, 0.014, 0.016, 0.018, 0.020, 0.023, 0.026, 0.038, 0.050, 0.062, 0.074 }, // col 5: 0.625-1.249 in
            new[] { N,     0.016, 0.018, 0.020, 0.022, 0.026, 0.031, 0.048, 0.064, 0.082, 0.100 }, // col 6: 1.250-2.499 in
            new[] { N,     N,     0.020, 0.022, 0.025, 0.030, 0.036, 0.057, 0.078, 0.099, 0.120 }, // col 7: 2.500-3.999 in
            new[] { N,     N,     N,     N,     0.030, 0.035, 0.042, 0.068, 0.094, 0.120, 0.145 }, // col 8: 4.000-5.999 in
            new[] { N,     N,     N,     N,     N,     N,     0.050, 0.080, 0.110, 0.140, 0.170 }, // col 9: 6.000-8.000 in
        };
        static readonly double[][] SpacePre =
        {
            new[] { 0.007, 0.008, 0.009, 0.011, 0.012, 0.014, 0.016, 0.022, 0.029, 0.036, 0.042 },
            new[] { 0.008, 0.009, 0.011, 0.012, 0.013, 0.015, 0.017, 0.025, 0.033, 0.041, 0.049 },
            new[] { N,     0.011, 0.012, 0.013, 0.015, 0.017, 0.020, 0.032, 0.042, 0.054, 0.066 },
            new[] { N,     N,     0.013, 0.015, 0.017, 0.020, 0.024, 0.038, 0.051, 0.065, 0.079 },
            new[] { N,     N,     N,     N,     0.020, 0.023, 0.028, 0.045, 0.062, 0.079, 0.096 },
            new[] { N,     N,     N,     N,     N,     N,     0.033, 0.053, 0.073, 0.092, 0.112 },
        };

        public static double Mm(double inch) => Math.Ceiling(inch * 25.4 * 100 - 1e-9) / 100.0;

        static int Row(double mm)
        {
            double inch = mm / 25.4;
            for (int i = 0; i < RowMax.Length; i++) if (inch <= RowMax[i] + 1e-9) return i;
            return -1;
        }

        /// <summary>Metal dimension tolerance (column 2), mm. NaN beyond 9.999 in.</summary>
        public static double Metal(double mm, bool precision = false)
        {
            int r = Row(mm); if (r < 0) return double.NaN;
            return Mm((precision ? Col2Pre : Col2Std)[r]);
        }

        /// <summary>Space dimension tolerance (columns 4-9), mm; col = 4..9.</summary>
        public static double Space(double mm, int col, bool precision = false)
        {
            int r = Row(mm); if (r < 0 || col < 4 || col > 9) return double.NaN;
            double v = (precision ? SpacePre : SpaceStd)[col - 4][r];
            return double.IsNaN(v) ? v : Mm(v);
        }

        /// <summary>Table 11.13: ±1/64 in up thru 0.187 in, ±10 % from 0.188 in. Returns mm.</summary>
        public static double Radius(double mm)
        {
            double inch = mm / 25.4;
            return inch <= 0.187 + 1e-9 ? Mm(1.0 / 64) : Math.Ceiling(mm * 0.10 * 100 - 1e-9) / 100.0;
        }
    }
}

````

### src/Autsheet/Cad/Sheet.cs

````csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    public class TextItem
    {
        public ObjectId Src;      // model-space entity the text belongs to
        public string Text;
        public Obb Box;
        public bool Subject;      // checked for 1 mm clearance (dimension/annotation text)
        public bool InBlk;        // came from a block reference (title block, Detail A, symbols)
    }

    public class SegItem
    {
        public ObjectId Src;
        public bool InBlk;
        public Seg S;
        public double MinX, MinY, MaxX, MaxY;
        public SegItem(ObjectId src, Seg s, bool inBlk = false)
        {
            Src = src; S = s; InBlk = inBlk;
            MinX = Math.Min(s.A.X, s.B.X); MaxX = Math.Max(s.A.X, s.B.X);
            MinY = Math.Min(s.A.Y, s.B.Y); MaxY = Math.Max(s.A.Y, s.B.Y);
        }
    }

    public class DimInfo
    {
        public ObjectId Id;
        public string Handle, Kind, Text, Shown;
        public double Value, Lfac, Tol;   // Value = true size (DIMLFAC applied)
        public bool HasTol, Starred, InBlock;   // InBlock: dimension inside a block definition (e.g. Detail A)
        public P A, B, Dir, TextPos, Center;
        public double Radius;             // drawing units, radial dims only
    }

    public class ArcInfo
    {
        public ObjectId Src;
        public P Center;
        public double R;
        public P Mid;                     // a point on the arc (sweep midpoint)
    }

    /// <summary>Everything the checks need from Model space, read once.</summary>
    public class Sheet
    {
        public readonly List<TextItem> Texts = new List<TextItem>();
        public readonly List<SegItem> Segs = new List<SegItem>();
        public readonly List<DimInfo> Dims = new List<DimInfo>();
        public readonly List<ArcInfo> Arcs = new List<ArcInfo>();          // profile arcs (polylines and ARCs)
        public readonly List<(ObjectId Id, P C, double R, string Layer)> Circles = new List<(ObjectId, P, double, string)>();
        public readonly List<(ObjectId Id, P Tip, P Next, ObjectId Annotation)> Leaders = new List<(ObjectId, P, P, ObjectId)>();
        public readonly Dictionary<ObjectId, ObjectId> LeaderOfText = new Dictionary<ObjectId, ObjectId>();

        static readonly Regex TolRx = new Regex(@"(?:±|%%[pP]|\\U\+00B1)\s*([0-9]*\.?[0-9]+)");

        public static P Pt(Point3d p) => new P(p.X, p.Y);
        public static P Pt(Point2d p) => new P(p.X, p.Y);

        public static Sheet Read(Transaction tr, Database db)
        {
            var s = new Sheet();
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            var ents = new List<Entity>();
            foreach (ObjectId id in ms)
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null || Settings.SkipLayers.Contains(e.Layer)) continue;
                ents.Add(e);
                if (e is Leader l && !l.Annotation.IsNull) s.LeaderOfText[l.Annotation] = id;
            }
            foreach (var e in ents)
            {
                bool subject = e is Dimension || e is FeatureControlFrame || e is MLeader
                               || ((e is MText || e is DBText) && (e.Layer == Settings.DimLayer || s.LeaderOfText.ContainsKey(e.ObjectId)));
                s.Add(e, e.ObjectId, subject, 0, tr);
                if (e is Dimension d) s.AddDim(d, null);
                if (e is BlockReference br0 && !br0.BlockTableRecord.IsNull)
                {
                    var btr = (BlockTableRecord)tr.GetObject(br0.BlockTableRecord, OpenMode.ForRead);
                    if (!btr.IsFromExternalReference && !btr.IsLayout)
                        foreach (ObjectId bid in btr)
                            if (tr.GetObject(bid, OpenMode.ForRead) is Dimension bd) s.AddDim(bd, br0.BlockTransform);
                }
                if (e is Circle c) s.Circles.Add((c.ObjectId, Pt(c.Center), c.Radius, c.Layer));
                if (e is Arc a) s.Arcs.Add(new ArcInfo { Src = a.ObjectId, Center = Pt(a.Center), R = a.Radius, Mid = Pt(a.GetPointAtParameter((a.StartParam + a.EndParam) / 2)) });
                if (e is Polyline pl) s.AddPolyArcs(pl);
                if (e is Leader ld && ld.NumVertices >= 2)
                    s.Leaders.Add((ld.ObjectId, Pt(ld.VertexAt(0)), Pt(ld.VertexAt(1)), ld.Annotation));
            }
            return s;
        }

        // ---------- geometry collection ----------

        public void Add(Entity e, ObjectId src, bool subject, int depth, Transaction tr)
        {
            switch (e)
            {
                case Hatch h:
                    AddHatchOutline(src, h);
                    return;
                case Solid _: case DBPoint _: case Wipeout _: case AttributeDefinition _:
                    return;
                case MText m:
                    Texts.Add(new TextItem { Src = src, Text = m.Text, Box = MTextBox(m), Subject = subject, InBlk = _blk > 0 });
                    return;
                case DBText t:
                    if (string.IsNullOrWhiteSpace(t.TextString)) return;
                    Texts.Add(new TextItem { Src = src, Text = t.TextString, Box = TextBox(t), Subject = subject, InBlk = _blk > 0 });
                    return;
                case Leader l:
                    for (int i = 0; i + 1 < l.NumVertices; i++) AddSeg(src, Pt(l.VertexAt(i)), Pt(l.VertexAt(i + 1)));
                    return;
                case Line ln:
                    AddSeg(src, Pt(ln.StartPoint), Pt(ln.EndPoint));
                    return;
                case Polyline pl:
                    AddPolyline(src, pl);
                    return;
                case BlockReference br:
                    if (depth > 4) return;
                    if (tr != null && depth == 0 && IsCentreMark(br, tr)) return;   // centre marks: radius text may sit on their lines
                    if (tr == null) { _blk++; ExplodeInto(br, src, false, depth + 1, null); _blk--; return; }
                    // read the block definition itself and move what it adds to where the block sits
                    // (exploding a block copies its dimensions without moving their geometry)
                    int t0 = Texts.Count, s0 = Segs.Count;
                    var def = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (def == null) return;
                    _blk++;
                    foreach (ObjectId cid in def)
                        if (tr.GetObject(cid, OpenMode.ForRead) is Entity ce && ce.Visible) Add(ce, src, false, depth + 1, tr);
                    _blk--;
                    var bx = br.BlockTransform;
                    for (int i = t0; i < Texts.Count; i++) Texts[i].Box = Move(Texts[i].Box, bx);
                    for (int i = s0; i < Segs.Count; i++) { var g = Segs[i]; Segs[i] = new SegItem(g.Src, new Seg(Move(g.S.A, bx), Move(g.S.B, bx)), g.InBlk); }
                    foreach (ObjectId aid in br.AttributeCollection)
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar && !ar.Invisible && !string.IsNullOrWhiteSpace(ar.TextString))
                            Texts.Add(new TextItem { Src = src, Text = ar.TextString, Box = TextBox(ar), Subject = false, InBlk = true });
                    return;
                case Dimension _: case FeatureControlFrame _: case MLeader _:
                    ExplodeInto(e, src, subject, depth + 1, tr);
                    return;
                case Curve c:
                    AddCurve(src, c, 24);
                    return;
            }
        }

        /// <summary>AutoCAD centre mark: an anonymous (*U) block made only of lines.</summary>
        public static bool IsCentreMark(BlockReference br, Transaction tr)
        {
            var btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || !btr.IsAnonymous || !btr.Name.StartsWith("*U")) return false;
            int n = 0;
            foreach (ObjectId id in btr) { if (!(tr.GetObject(id, OpenMode.ForRead) is Line)) return false; n++; }
            return n > 0 && n <= 8;
        }

        static P Move(P p, Matrix3d m) => Pt(new Point3d(p.X, p.Y, 0).TransformBy(m));

        static Obb Move(Obb b, Matrix3d m)
        {
            var u = new Vector3d(b.U.X, b.U.Y, 0).TransformBy(m);
            var v = new Vector3d(b.V.X, b.V.Y, 0).TransformBy(m);
            return new Obb(Move(b.C, m), new P(u.X, u.Y), b.Hu * u.Length, b.Hv * v.Length);
        }

        int _blk;   // > 0 while collecting the parts of a block reference

        /// <summary>Two items belong together (a dimension and its own lines) unless both come from inside the same block, where each part is separate.</summary>
        public static bool Same(ObjectId a, bool aBlk, ObjectId b, bool bBlk) => a == b && !(aBlk && bBlk);

        void ExplodeInto(Entity e, ObjectId src, bool subject, int depth, Transaction tr)
        {
            var parts = new DBObjectCollection();
            try { e.Explode(parts); } catch { return; }
            foreach (DBObject o in parts)
            {
                if (o is Entity pe) Add(pe, src, subject, depth, tr);
                o.Dispose();
            }
        }

        void AddSeg(ObjectId src, P a, P b)
        {
            if (P.Dist(a, b) > 1e-9) Segs.Add(new SegItem(src, new Seg(a, b), _blk > 0));
        }

        void AddPolyline(ObjectId src, Polyline pl)
        {
            int n = pl.NumberOfVertices, m = pl.Closed ? n : n - 1;
            for (int i = 0; i < m; i++)
            {
                if (Math.Abs(pl.GetBulgeAt(i)) < 1e-9) { AddSeg(src, Pt(pl.GetPoint2dAt(i)), Pt(pl.GetPoint2dAt((i + 1) % n))); continue; }
                var pts = pl.GetArcSegment2dAt(i).GetSamplePoints(9);
                for (int k = 0; k + 1 < pts.Length; k++) AddSeg(src, Pt(pts[k]), Pt(pts[k + 1]));
            }
        }

        void AddCurve(ObjectId src, Curve c, int n)
        {
            try
            {
                double a = c.StartParam, b = c.EndParam;
                var prev = Pt(c.GetPointAtParameter(a));
                for (int k = 1; k <= n; k++)
                {
                    var p = Pt(c.GetPointAtParameter(a + (b - a) * k / n));
                    AddSeg(src, prev, p); prev = p;
                }
            }
            catch { }
        }

        /// <summary>Hatch boundaries (e.g. the solid-filled 1:1 profile) are outlines text must not sit on.</summary>
        void AddHatchOutline(ObjectId src, Hatch h)
        {
            try
            {
                for (int i = 0; i < h.NumberOfLoops; i++)
                {
                    var loop = h.GetLoopAt(i);
                    if (loop.IsPolyline)
                    {
                        var bv = loop.Polyline; int n = bv.Count;
                        for (int k = 0; k < n; k++)
                        {
                            var a = bv[k].Vertex; var b = bv[(k + 1) % n].Vertex; double bulge = bv[k].Bulge;
                            if (Math.Abs(bulge) < 1e-9) { AddSeg(src, Pt(a), Pt(b)); continue; }
                            var pa = Pt(a); var pb = Pt(b); var mid = (pa + pb) * 0.5;
                            var sag = (pb - pa).Perp.Unit * (-bulge * P.Dist(pa, pb) / 2);
                            var m = mid + sag;
                            var pts = new CircularArc2d(a, new Point2d(m.X, m.Y), b).GetSamplePoints(9);
                            for (int q = 0; q + 1 < pts.Length; q++) AddSeg(src, Pt(pts[q]), Pt(pts[q + 1]));
                        }
                    }
                    else
                        foreach (Curve2d cv in loop.Curves)
                        {
                            var pts = cv.GetSamplePoints(9);
                            for (int q = 0; q + 1 < pts.Length; q++) AddSeg(src, Pt(pts[q]), Pt(pts[q + 1]));
                        }
                }
            }
            catch { }
        }

        void AddPolyArcs(Polyline pl)
        {
            int n = pl.NumberOfVertices, m = pl.Closed ? n : n - 1;
            for (int i = 0; i < m; i++)
            {
                if (Math.Abs(pl.GetBulgeAt(i)) < 1e-9) continue;
                var arc = pl.GetArcSegment2dAt(i);
                var mid = arc.GetSamplePoints(3)[1];
                Arcs.Add(new ArcInfo { Src = pl.ObjectId, Center = Pt(arc.Center), R = arc.Radius, Mid = Pt(mid) });
            }
        }

        // ---------- text boxes ----------

        public static Obb MTextBox(MText m)
        {
            var u = new P(m.Direction.X, m.Direction.Y);
            double w = m.ActualWidth, h = m.ActualHeight;
            int a = (int)m.Attachment; if (a < 1 || a > 9) a = 1;
            int col = (a - 1) % 3, row = (a - 1) / 3;
            double x0 = col == 0 ? 0 : col == 1 ? -w / 2 : -w;
            double y0 = row == 0 ? -h : row == 1 ? -h / 2 : 0;
            return Obb.FromLocal(Pt(m.Location), u, x0, x0 + w, y0, y0 + h);
        }

        public static Obb TextBox(DBText t)
        {
            var pos = t.Position; double r = t.Rotation;
            try
            {
                using (var c = (DBText)t.Clone())
                {
                    c.TransformBy(Matrix3d.Rotation(-r, Vector3d.ZAxis, pos));
                    var e = c.GeometricExtents;
                    return Obb.FromLocal(Pt(pos), new P(Math.Cos(r), Math.Sin(r)),
                        e.MinPoint.X - pos.X, e.MaxPoint.X - pos.X, e.MinPoint.Y - pos.Y, e.MaxPoint.Y - pos.Y);
                }
            }
            catch
            {
                var e = t.GeometricExtents;
                return Obb.FromLocal(new P(e.MinPoint.X, e.MinPoint.Y), new P(1, 0), 0, e.MaxPoint.X - e.MinPoint.X, 0, e.MaxPoint.Y - e.MinPoint.Y);
            }
        }

        // ---------- dimensions ----------

        void AddDim(Dimension d, Matrix3d? xf)
        {
            var di = new DimInfo { Id = d.ObjectId, Handle = d.Handle.ToString(), Lfac = d.Dimlfac == 0 ? 1 : d.Dimlfac, Text = d.DimensionText ?? "" };
            di.InBlock = xf.HasValue;
            di.TextPos = Pt(xf.HasValue ? d.TextPosition.TransformBy(xf.Value) : d.TextPosition);
            switch (d)
            {
                case RotatedDimension r:
                    di.Kind = "LIN"; di.A = Pt(r.XLine1Point); di.B = Pt(r.XLine2Point);
                    di.Dir = new P(Math.Cos(r.Rotation), Math.Sin(r.Rotation));
                    di.Value = Math.Abs((di.B - di.A).Dot(di.Dir)) * di.Lfac;
                    break;
                case AlignedDimension al:
                    di.Kind = "LIN"; di.A = Pt(al.XLine1Point); di.B = Pt(al.XLine2Point);
                    di.Dir = (di.B - di.A).Unit;
                    di.Value = P.Dist(di.A, di.B) * di.Lfac;
                    break;
                case RadialDimension rd:
                    di.Kind = "RAD"; di.Center = Pt(rd.Center); di.A = di.Center; di.B = Pt(rd.ChordPoint);
                    di.Radius = P.Dist(di.A, di.B); di.Value = di.Radius * di.Lfac;
                    break;
                case DiametricDimension dd:
                    di.Kind = "DIA"; di.A = Pt(dd.ChordPoint); di.B = Pt(dd.FarChordPoint);
                    di.Value = P.Dist(di.A, di.B) * di.Lfac;
                    break;
                default:
                    di.Kind = "OTHER"; di.A = di.B = di.TextPos;
                    try { di.Value = d.Measurement; } catch { }
                    break;
            }
            if (d.Dimtol && Math.Abs(d.Dimtp - d.Dimtm) < 1e-9 && d.Dimtp > 0) { di.HasTol = true; di.Tol = d.Dimtp; }
            else
            {
                var m = TolRx.Match(di.Text);
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t))
                { di.HasTol = true; di.Tol = t; }
            }
            di.Starred = di.Text.Contains("*");
            di.Shown = (di.Kind == "RAD" ? "R" : "") + di.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                       + (di.HasTol ? "±" + di.Tol.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "") + (di.Starred ? "*" : "");
            Dims.Add(di);
        }

        /// <summary>Replace all collected geometry of one entity (after a fix moved its text).</summary>
        public void Refresh(Entity e, Transaction tr)
        {
            Texts.RemoveAll(t => t.Src == e.ObjectId);
            Segs.RemoveAll(g => g.Src == e.ObjectId);
            bool subject = e is Dimension || e is FeatureControlFrame || e is MLeader || e.Layer == Settings.DimLayer;
            Add(e, e.ObjectId, subject, 0, tr);
        }
    }
}

````

### src/Autsheet/Cad/Checks.cs

````csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    public class Issue
    {
        public string Kind;       // OVERLAP, CLOSE, DUPLICATE, DETAIL-STAR, MARKER-MISSING, MARKER-EXTRA, LEADER-DIR
        public ObjectId Id;
        public P At;
        public string Msg;
        public string Fix;        // what ASFIX did, or null if left
        public double R;          // marker radius (MARKER-MISSING)
    }

    public static class Checks
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static string F(double v) => v.ToString("0.###", Inv);
        static string Who(ObjectId id) => id.IsNull ? "?" : id.ObjectClass.DxfName + " " + id.Handle;

        // ---------- scale and regions ----------

        /// <summary>DIMLFAC used by most linear dimensions = the main view (0.5 for 2:1, 0.25 for 4:1).</summary>
        public static double MainLfac(Sheet s)
        {
            var g = s.Dims.Where(d => d.Kind == "LIN" && !d.InBlock).GroupBy(d => Math.Round(d.Lfac, 4)).OrderByDescending(x => x.Count()).FirstOrDefault();
            return g == null ? 1 : g.Key;
        }

        public static (P Min, P Max) MainRegion(Sheet s, double lfac)
        {
            var pts = s.Dims.Where(d => !d.InBlock && Math.Abs(d.Lfac - lfac) < 1e-4).SelectMany(d => new[] { d.A, d.B, d.TextPos }).ToList();
            if (pts.Count == 0) return (new P(0, 0), new P(0, 0));
            return (new P(pts.Min(p => p.X) - 5, pts.Min(p => p.Y) - 5), new P(pts.Max(p => p.X) + 5, pts.Max(p => p.Y) + 5));
        }

        static bool Inside(P p, (P Min, P Max) r) => p.X >= r.Min.X && p.X <= r.Max.X && p.Y >= r.Min.Y && p.Y <= r.Max.Y;

        // ---------- 1. text clearance ----------

        /// <summary>0 = clear, 1 = closer than the clearance, 2 = touching/overlapping. hit = what it runs into.</summary>
        public static int Level(Sheet s, TextItem t, out ObjectId hit, bool overlapOnly = false)
        {
            hit = ObjectId.Null;
            s.LeaderOfText.TryGetValue(t.Src, out var ownLeader);
            var grown = t.Box.Grow(Settings.ClearanceMm);
            var c = grown.Corners();
            double x0 = c.Min(p => p.X), x1 = c.Max(p => p.X), y0 = c.Min(p => p.Y), y1 = c.Max(p => p.Y);
            int worst = 0;
            foreach (var g in s.Segs)
            {
                if (g.MaxX < x0 || g.MinX > x1 || g.MaxY < y0 || g.MinY > y1) continue;
                if (Sheet.Same(g.Src, g.InBlk, t.Src, t.InBlk) || g.Src == ownLeader)
                {
                    // a dimension's own lines may run beside its text, never through it
                    if (t.Subject && t.Box.Hu > 0.3 && t.Box.Hv > 0.3 && new Obb(t.Box.C, t.Box.U, t.Box.Hu - 0.2, t.Box.Hv - 0.2).Hits(g.S)) { hit = g.Src; return 2; }
                    continue;
                }
                if (g.MaxX < x0 || g.MinX > x1 || g.MaxY < y0 || g.MinY > y1) continue;
                if (t.Box.Hits(g.S)) { hit = g.Src; return 2; }
                if (!overlapOnly && worst == 0 && grown.Hits(g.S)) { worst = 1; hit = g.Src; }
            }
            foreach (var o in s.Texts)
            {
                if (ReferenceEquals(o, t) || Sheet.Same(o.Src, o.InBlk, t.Src, t.InBlk) || o.Src == ownLeader) continue;
                if (t.Box.Overlaps(o.Box)) { hit = o.Src; return 2; }
                if (!overlapOnly && worst == 0 && grown.Overlaps(o.Box)) { worst = 1; hit = o.Src; }
            }
            return worst;
        }

        public static List<Issue> Clearance(Sheet s)
        {
            var res = new List<Issue>();
            foreach (var grp in s.Texts.Where(t => t.Subject).GroupBy(t => t.Src))
            {
                int worst = 0; ObjectId hit = ObjectId.Null; TextItem at = null;
                foreach (var t in grp)
                {
                    int l = Level(s, t, out var h);
                    if (l > worst) { worst = l; hit = h; at = t; }
                }
                if (worst == 0) continue;
                res.Add(new Issue
                {
                    Kind = worst == 2 ? "OVERLAP" : "CLOSE", Id = grp.Key, At = at.Box.C,
                    Msg = $"\"{Clean(at.Text)}\" ({Who(grp.Key)}) {(worst == 2 ? "touches" : "is closer than " + F(Settings.ClearanceMm) + " mm to")} {Who(hit)}"
                });
            }
            return res;
        }

        /// <summary>Every other text (title block, notes, texts inside blocks): must not touch lines or other text.</summary>
        public static List<Issue> TextOverlaps(Sheet s)
        {
            var res = new List<Issue>();
            var seen = new HashSet<string>();
            foreach (var t in s.Texts.Where(t => !t.Subject))
            {
                if (Level(s, t, out var hit, overlapOnly: true) < 2) continue;
                string key = t.Src.Handle + "|" + t.Box.C;
                if (!seen.Add(key)) continue;
                res.Add(new Issue
                {
                    Kind = "TEXT-OVERLAP", Id = t.InBlk ? ObjectId.Null : t.Src, At = t.Box.C,
                    Msg = $"\"{Clean(t.Text)}\" ({Who(t.Src)}{(t.InBlk ? ", inside a block" : "")}) runs into {Who(hit)}"
                });
            }
            return res;
        }

        static string Clean(string t) => (t ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        // ---------- 2. duplicate sizes ----------

        /// <summary>Linear dimensions in the same view measuring the same two levels along the same direction.</summary>
        public static List<Issue> Duplicates(Sheet s)
        {
            var res = new List<Issue>();
            var lin = s.Dims.Where(d => d.Kind == "LIN" && !d.InBlock).ToList();
            var dropped = new HashSet<ObjectId>();
            for (int i = 0; i < lin.Count; i++)
                for (int j = i + 1; j < lin.Count; j++)
                {
                    var a = lin[i]; var b = lin[j];
                    if (dropped.Contains(a.Id) || dropped.Contains(b.Id)) continue;
                    if (Math.Abs(a.Lfac - b.Lfac) > 1e-4 || Geo.LineAngle(a.Dir, b.Dir) > 0.5) continue;
                    var ax = a.Dir.Unit;
                    double a0 = Math.Min(a.A.Dot(ax), a.B.Dot(ax)), a1 = Math.Max(a.A.Dot(ax), a.B.Dot(ax));
                    double b0 = Math.Min(b.A.Dot(ax), b.B.Dot(ax)), b1 = Math.Max(b.A.Dot(ax), b.B.Dot(ax));
                    if (Math.Abs(a0 - b0) > 0.01 || Math.Abs(a1 - b1) > 0.01) continue;
                    // keep the toleranced one; otherwise the older (first) one
                    var keep = b.HasTol && !a.HasTol ? b : a;
                    var drop = ReferenceEquals(keep, a) ? b : a;
                    dropped.Add(drop.Id);
                    res.Add(new Issue
                    {
                        Kind = "DUPLICATE", Id = drop.Id, At = drop.TextPos,
                        Msg = $"{drop.Shown} (DIMENSION {drop.Handle}) measures the same two levels as {keep.Shown} (DIMENSION {keep.Handle}); keep {keep.Handle}"
                    });
                }
            return res;
        }

        /// <summary>How many times this entity's own lines cross other lines (outline, other dimensions).</summary>
        public static int Crossings(Sheet s, ObjectId id)
        {
            int n = 0;
            foreach (var a in s.Segs.Where(g => g.Src == id))
                foreach (var b in s.Segs)
                {
                    if (b.Src == id || b.MaxX < a.MinX || b.MinX > a.MaxX || b.MaxY < a.MinY || b.MinY > a.MaxY) continue;
                    if (Geo.SegDist(a.S, b.S) < 1e-9 && Geo.PtSeg(a.S.A, b.S) > 1e-6 && Geo.PtSeg(a.S.B, b.S) > 1e-6) n++;
                }
            return n;
        }

        // ---------- 2b. repeated radii -> "2X R..." ----------

        static readonly System.Text.RegularExpressions.Regex CountRx = new System.Text.RegularExpressions.Regex(@"^\s*(\d+)\s*[XxХх]\s*");

        public static int CountOf(DimInfo d)
        {
            var m = CountRx.Match(d.Text ?? "");
            return m.Success ? int.Parse(m.Groups[1].Value) : 1;
        }

        /// <summary>Radius dimensions of the same size in the same view: one "nX R" is enough. Id = the one to keep; R = total count.</summary>
        public static List<(Issue Issue, List<DimInfo> Drop)> RepeatedRadii(Sheet s)
        {
            var res = new List<(Issue, List<DimInfo>)>();
            var groups = s.Dims.Where(d => d.Kind == "RAD" && !d.InBlock)
                .GroupBy(d => (Math.Round(d.Lfac, 4), Math.Round(d.Value, 3)));
            foreach (var g in groups)
            {
                // keep the copy whose leader stays outside the profile (fewest crossings), then the oldest
                var list = g.OrderByDescending(CountOf).ThenBy(d => Crossings(s, d.Id)).ThenBy(d => d.Handle.Length).ThenBy(d => d.Handle).ToList();
                if (list.Count < 2) continue;
                var keep = list[0]; var drop = list.Skip(1).ToList();
                int total = list.Sum(CountOf);
                res.Add((new Issue
                {
                    Kind = "REPEAT", Id = keep.Id, At = keep.TextPos, R = total,
                    Msg = $"R{F(keep.Value)} is dimensioned {list.Count} times ({string.Join(", ", list.Select(d => d.Handle))}); show once as {total}X R{F(keep.Value)} ({keep.Handle})"
                }, drop));
            }
            return res;
        }

        // ---------- 3. assembly detail: repeated sizes must be reference (*) ----------

        public static List<Issue> DetailStars(Sheet s, double mainLfac)
        {
            var res = new List<Issue>();
            if (Math.Abs(mainLfac - 1) < 1e-4) return res;
            var main = s.Dims.Where(d => !d.InBlock && Math.Abs(d.Lfac - mainLfac) < 1e-4 && d.Kind == "LIN").ToList();
            foreach (var d in s.Dims.Where(d => d.Kind == "LIN" && (d.InBlock || Math.Abs(d.Lfac - 1) < 1e-4) && !d.Starred && !ReferenceEquals(d, null)))
            {
                var m = main.FirstOrDefault(x => Math.Abs(x.Value - d.Value) < 0.0015 && (x.HasTol || x.Value >= 1.0));   // small assembly gaps (e.g. 0.254) stay as they are
                if (m == null) continue;
                res.Add(new Issue
                {
                    Kind = "DETAIL-STAR", Id = d.Id, At = d.TextPos,
                    Msg = $"{d.Shown} (DIMENSION {d.Handle}{(d.InBlock ? ", inside a block" : "")}) in the 1:1 assembly detail repeats {m.Shown} (DIMENSION {m.Handle}) of the main view; show it as reference {F(d.Value)}*"
                });
            }
            return res;
        }

        // ---------- 4. R0.254 marker circles (J0009 style) ----------

        public static List<Issue> Markers(Sheet s, double mainLfac)
        {
            var res = new List<Issue>();
            double r = Settings.UnspecifiedRadius / mainLfac;          // drawing radius of R0.254 in the main view
            var region = MainRegion(s, mainLfac);
            var need = new List<P>();
            foreach (var a in s.Arcs)
                if (Math.Abs(a.R - r) < 0.003 && Inside(a.Center, region) && !need.Any(p => P.Dist(p, a.Center) < 0.01))
                    need.Add(a.Center);
            var have = s.Circles.Where(c => Inside(c.C, region)).ToList();
            foreach (var p in need)
                if (!have.Any(c => P.Dist(c.C, p) < 0.01 && Math.Abs(c.R - r) < 0.003))
                    res.Add(new Issue { Kind = "MARKER-MISSING", At = p, R = r, Msg = $"R{F(Settings.UnspecifiedRadius)} corner at {p} has no marker circle" });
            foreach (var c in have)
                if (c.Layer == Settings.MarkerLayer && c.R <= 1.0 && !need.Any(p => P.Dist(c.C, p) < 0.01))
                    res.Add(new Issue { Kind = "MARKER-EXTRA", Id = c.Id, At = c.C, Msg = $"small circle r={F(c.R)} (CIRCLE {c.Id.Handle}) is not on an R{F(Settings.UnspecifiedRadius)} corner" });
            return res;
        }

        // ---------- 5. radius leaders point toward the arc centre ----------

        public static List<Issue> LeaderDirections(Sheet s)
        {
            var res = new List<Issue>();
            foreach (var l in s.Leaders)
            {
                ArcInfo best = null; double bestErr = 0.05;
                foreach (var a in s.Arcs)
                {
                    double err = Math.Abs(P.Dist(l.Tip, a.Center) - a.R);
                    if (err < bestErr) { bestErr = err; best = a; }
                }
                if (best == null) continue;
                double ang = Geo.LineAngle(l.Next - l.Tip, best.Center - l.Tip);
                if (ang > Settings.RadialLeaderMaxDeg)
                    res.Add(new Issue { Kind = "LEADER-DIR", Id = l.Id, At = l.Tip, Msg = $"leader {l.Id.Handle} meets the arc at {F(ang)}° off the radius; it should point toward the centre {best.Center}" });
            }
            return res;
        }

        // ---------- 6. tolerances vs H35.2 (information) ----------

        public static List<string> Tolerances(Sheet s, double mainLfac)
        {
            var lines = new List<string>();
            foreach (var d in s.Dims.Where(d => !d.InBlock && (d.HasTol || d.Kind == "RAD")).OrderBy(d => d.Value))
            {
                if (d.Kind == "RAD")
                    lines.Add($"  R{F(d.Value),-8} drawing ±{(d.HasTol ? F(d.Tol) : "-"),-6} H35.2 T11.13 ±{F(H352.Radius(d.Value))}   ({d.Handle})");
                else if (d.Kind == "LIN")
                {
                    double m = H352.Metal(d.Value), sp = H352.Space(d.Value, 4);
                    lines.Add($"  {F(d.Value),-9} drawing ±{F(d.Tol),-6} H35.2 T11.2 metal ±{(double.IsNaN(m) ? "n/a" : F(m))}, space(col.4) ±{(double.IsNaN(sp) ? "n/a" : F(sp))}   ({d.Handle})");
                }
            }
            return lines;
        }

        public static List<Issue> All(Sheet s, double lfac) =>
            Clearance(s).Concat(TextOverlaps(s)).Concat(Duplicates(s)).Concat(RepeatedRadii(s).Select(x => x.Issue)).Concat(DetailStars(s, lfac)).Concat(Markers(s, lfac)).Concat(LeaderDirections(s)).ToList();
    }
}

````

### src/Autsheet/Commands.cs

````csharp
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

                foreach (var i in Checks.Duplicates(s))
                {
                    var e = (Entity)tr.GetObject(i.Id, OpenMode.ForWrite);
                    s.Texts.RemoveAll(t => t.Src == i.Id); s.Segs.RemoveAll(g => g.Src == i.Id); s.Dims.RemoveAll(d => d.Id == i.Id);
                    e.Erase(); i.Fix = "erased"; done.Add(i);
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
                    d.DimensionText = t.Length == 0 ? "<>*" : t.Contains("<>") ? t.Replace("<>", "<>*") : t + "*";
                    d.Dimtol = false; d.RecomputeDimensionBlock(true);
                    if (d.OwnerId == ms.ObjectId) s.Refresh(d, tr);
                    i.Fix = "shown as reference *, tolerance removed"; done.Add(i);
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

                foreach (var i in Checks.TextOverlaps(s))         // overflowing single-line text: squeeze it to fit its cell
                    if (Squeeze(s, tr, i.Id, out var how) || TryMoveText(s, tr, i.Id, out how)) { i.Fix = how; done.Add(i); }

                var left = Checks.Clearance(s).Concat(Checks.TextOverlaps(s)).Concat(Checks.LeaderDirections(s)).ToList();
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

        static bool TryMoveText(Sheet s, Transaction tr, ObjectId id, out string how)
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
            }
            foreach (var k in Settings.TextMoveSteps) offs.Add(u * k);
            foreach (var k in new[] { 2.0, -2.0, 4.0, -4.0 }) offs.Add(v * k);
            foreach (var k in new[] { 2.0, -2.0 }) foreach (var m in Settings.TextMoveSteps) offs.Add(u * m + v * k);

            int baseCross = Checks.Crossings(s, id);
            if (ent is Dimension d)
            {
                var orig = d.TextPosition; int origMove = d.Dimtmove;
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

        static bool Clean(Sheet s, ObjectId id, int baseCross)
        {
            foreach (var t in s.Texts.Where(t => t.Src == id && !t.InBlk))
                if (Checks.Level(s, t, out _, overlapOnly: !t.Subject) != 0) return false;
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
            sb.AppendLine(); sb.AppendLine("TOLERANCES vs ANSI H35.2-2024 (information; circumscribing circle under 10 in assumed)");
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
            int ov = left.Count(i => i.Kind == "OVERLAP");
            ed.WriteMessage($"\nAutsheet {cmd}: " + (done != null ? $"{done.Count} fixed, " : "") + $"{left.Count} {(done != null ? "left" : "found")} ({ov} overlaps).");
            foreach (var g in left.GroupBy(i => i.Kind)) ed.WriteMessage($"\n  {g.Key}: {g.Count()}");
            ed.WriteMessage(path != null ? $"\n  Report: {path}\n" : "\n  Report could not be written.\n");
        }
    }
}

````

### deploy/Autsheet.bundle/PackageContents.xml

````xml
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0"
                    AutodeskProduct="AutoCAD"
                    ProductType="Application"
                    Name="Autsheet"
                    AppVersion="0.4.0"
                    Description="Autsheet: checks and cleans OPC.67 profile drawing sheets (overlaps, duplicate sizes, radius leaders, R0.254 markers, H35.2 tolerances)."
                    Author="Autsheet"
                    ProductCode="{63F273E5-C616-43EB-B490-29E1BD1644C3}"
                    UpgradeCode="{5B443F58-D514-4C90-AE3C-DA21B0CBE2C4}">
  <CompanyDetails Name="Autsheet" />

  <!-- AutoCAD 2021, 2022, 2023, 2024 (R24.0–R24.3, .NET Framework 4.8) -->
  <Components Description="Autsheet for AutoCAD 2021-2024">
    <RuntimeRequirements OS="Win64" Platform="AutoCAD*" SeriesMin="R24.0" SeriesMax="R24.3" />
    <ComponentEntry AppName="Autsheet"
                    ModuleName="./Contents/2021-2024/Autsheet.dll"
                    AppDescription="Autsheet drawing sheet checker"
                    LoadOnAutoCADStartup="True" />
  </Components>

  <!-- AutoCAD 2025, 2026 (R25.0–R25.1, .NET 8) -->
  <Components Description="Autsheet for AutoCAD 2025-2026">
    <RuntimeRequirements OS="Win64" Platform="AutoCAD*" SeriesMin="R25.0" SeriesMax="R25.1" />
    <ComponentEntry AppName="Autsheet"
                    ModuleName="./Contents/2025-2026/Autsheet.dll"
                    AppDescription="Autsheet drawing sheet checker"
                    LoadOnAutoCADStartup="True" />
  </Components>
</ApplicationPackage>

````

### deploy/build.ps1

````powershell
# Builds Autsheet for every supported AutoCAD and copies the DLLs to dist\:
#   dist\2021-2024\Autsheet.dll   (AutoCAD 2021-2024, .NET Framework 4.8)
#   dist\2025-2026\Autsheet.dll   (AutoCAD 2025-2026, .NET 8)
#   powershell -ExecutionPolicy Bypass -File deploy\build.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'

& $dotnet build (Join-Path $root 'src\Autsheet') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$targets = @{ '2021-2024' = 'net48'; '2025-2026' = 'net8.0-windows' }
foreach ($name in $targets.Keys) {
    $out = Join-Path $root "dist\$name"
    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item (Join-Path $root "src\Autsheet\bin\Release\$($targets[$name])\Autsheet.dll") $out -Force
}
Write-Host "Built: dist\2021-2024 and dist\2025-2026."

````

### deploy/install.ps1

````powershell
# Installs (or updates) Autsheet as an AutoCAD auto-load bundle for the current Windows user.
# One bundle serves AutoCAD 2021-2026: AutoCAD loads the DLL that matches its version.
# Close AutoCAD first when updating, because a loaded DLL is locked.
#   powershell -ExecutionPolicy Bypass -File deploy\install.ps1
# To uninstall, delete %APPDATA%\Autodesk\ApplicationPlugins\Autsheet.bundle.

$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $PSScriptRoot
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\Autsheet.bundle'
$builds = '2021-2024', '2025-2026'

foreach ($b in $builds) {
    $dll = Join-Path $root "dist\$b\Autsheet.dll"
    if (-not (Test-Path $dll)) { throw "Build first (deploy\build.ps1): $dll not found." }
}

# Remove the old single-version layout (Contents\Autsheet.dll) if present.
$old = Join-Path $bundle 'Contents\Autsheet.dll'
if (Test-Path $old) { Remove-Item $old -Force }

Copy-Item (Join-Path $PSScriptRoot 'Autsheet.bundle\PackageContents.xml') (New-Item -ItemType Directory -Force $bundle) -Force
foreach ($b in $builds) {
    $dest = New-Item -ItemType Directory -Force (Join-Path $bundle "Contents\$b")
    Copy-Item (Join-Path $root "dist\$b\Autsheet.dll") $dest -Force
}
Write-Host "Autsheet installed to $bundle (AutoCAD 2021-2026). It loads the next time AutoCAD starts."

````

### README.md

````markdown
# Autsheet 0.4.0

AutoCAD plug-in that checks and cleans OPC.67 profile drawing sheets in the archive house style
(aligned text, S-Skal-5 on layer Dimensions, sheet drawn 1:1 in paper mm in Model space).
Separate from Jarvis. Builds for AutoCAD 2021-2024 (net48) and 2025-2026 (net8.0-windows).

## Commands
| Command | What it does |
|---|---|
| `ASCHECK` | Reports problems. Changes nothing. |
| `ASFIX` | Fixes what it can and lists the rest in the report (no marks are drawn). One `UNDO` reverts it. |
| `AS` | Shortcut for `ASFIX`. |
| `ASCLEAR` | Deletes red flag circles left by versions before 0.4.0. |
| `ASMATE` | In an assembly drawing: pick a profile block, lists the profiles touching it (for the Detail A M 1:1 view). |

Report: `<drawing name>-Autsheet.txt` next to the drawing.

## Checks (user's settings, agreed 2026-12-10)
- Text clearance: dimension/annotation text must not touch, and stay at least 1 mm from, lines and other text (dimension lines, outlines, GD&T frames, datum symbols, blocks; AutoCAD centre marks are ignored because radius text sits on their lines in the archive sheets). ASFIX tries moving dimension text 2-8 mm (radius text up to 15 mm outward along its leader), in up to 3 passes; a move is kept only if the text is clear and its lines cross the outline no more than before.
- All other text (title block, notes, fields, text inside blocks): must not run into lines or other text. ASFIX narrows an overflowing single-line text (width factor down to 0.6) or lowers a multi-line text (to 75 % height), otherwise moves it; text inside blocks is reported only. Hatch outlines (e.g. the filled 1:1 profile) count as lines. A dimension's own lines must not run through its text.
- Repeated radii: the same radius dimensioned more than once in a view becomes one "nX R...". ASFIX keeps the copy whose leader stays outside the profile (if its longer "nX" text cannot be cleared, the next copy is tried) and erases the rest.
- Duplicate sizes: two linear dimensions in the same view measuring the same two levels. ASFIX keeps the toleranced one.
- Assembly detail (1:1, also dimensions inside a Detail A block): sizes repeating a toleranced or 1 mm-and-over main-view size must be reference `*` without tolerance. ASFIX changes them.
- R0.254 markers: every unspecified-radius corner in the main view has a circle of the same radius on layer Lines; no stray small circles. ASFIX adds/erases.
- Radius leaders must point toward the arc centre (reported only).
- Tolerances listed against ANSI H35.2-2024 Table 11.2 (columns 2 and 4, circumscribing circle under 10 in) and Table 11.13 (radii), mm rounded up to 0.01. Information only.

## Build and install
```
powershell -ExecutionPolicy Bypass -File deploy\build.ps1
powershell -ExecutionPolicy Bypass -File deploy\install.ps1
```
Then restart AutoCAD. The headless accoreconsole cannot load .NET plug-ins on this PC (SECURELOAD), so testing is done in the full AutoCAD.

````

### docs/ASSHEET-plan.md

````markdown
# Plan: ASSHEET, building an A3 profile sheet from a profile block

The user asked for this on 2026-12-10 ("Build the sheet"). Nothing has been built yet.

## Goal
When the user runs `ASSHEET` in a drawing that contains an OPC.67 profile block (for example the OPC.67.CP009 or OPC.67.J0010 block, layer AL-Profile), Autsheet builds the A3 sheet the same way J0010 was built. The user then adds the dimensions and runs `AS` to clean the sheet up.

## Input: the profile block's attributes
These are the attributes on the J0010 block, as the user showed them:
- ART_NO (OPC.67.J0010) and PROFILE_NO (OP670054)
- JXX_CM4, JYY_CM4 and IXY_CM4
- CR_SEC_AREA_MM2, WEIGHT_KG_M, PERIMETER_OUT_MM and CIR_CIRCLE_MM
- MATERIAL (Алюминий), DENSITY_KG_M3 (2700.00), OBJECT_LEVEL and LEVEL_ID

The geometry inside the block is in mm. Check the units against the master drawing, which is in inches.

## Steps
1. **Template.** Make `D:\claude\Autsheet\template\OPC67-A3.dwg` from a copy of the finished J0010, `D:\claude\US Partition Systems\11. OPC.67.J0010 (OP670054)\OPC.67.J0010 (OP670054).dwg`. Never save J0010 itself.
   - Keep the frame, title block, notes, legend, scale bar, layers, text and dimension styles.
   - Delete the profile, the dimensions, the GD&T, Detail C and the J0010 values.
   - Find the title-block value texts (Jxx, Jyy, area, weight, perimeter, circle Ø, Art No, Profile No, scale) by their positions in a J0010 dump.
2. **ASSHEET command.**
   - Pick the profile block, then bring the template's entities into the drawing (ReadDwgFile plus WblockCloneObjects).
   - **Main view at 2:1:** the profile goes where m(x,y) = (70 + 2x, 150 + 2y), the same as in J0010.
   - **1:1 view:** a copy at the top right, labelled `1 : 1`.
   - **Properties text outside the frame:** MTEXT on layer Text, ГОСТ тип А, height 3.5, width 157.5. Lines in this order: Art №, Profile №, Ixx, Iyy, Wx σ+/σ−, Wy σ+/σ−, Ixy, ix/iy, Kern X, Kern Y, Cr.sec area, Weight, Perimeter Out, Cir.Circle Ø. Also draw the circumscribed circle on layer Lines.
   - The W, i and Kern values are not attributes. Either compute them from the outline (Jarvis already has section-property code in D:\claude\Jarvis\src\Jarvis\Core) or ask the user.
   - **Title block:** fill Jxx, Jyy, area, weight, perimeter, circle Ø, Art No, Profile No, material 6063-T6 (ask the user: the attribute says "Алюминий"), designer and date.
   - **R0.254 marker circles:** add them in the main view, using the existing Markers logic.
3. **Detail views, following the archive rule:**
   - Profiles that clip onto other profiles (J, CP, PP, A, F, V, M) get an assembly "Detail A M 1:1" with the mating parts. ASMATE can find the mating parts in the assembly `D:\Solid 3d\Partition system\OPC\Перегородки+Двери США 26_10_26 г (3).dwg`.
   - Base profiles (SR) get enlarged 4:1 details instead.
   - Version 1 of ASSHEET can leave the detail views for the user to add.
4. **Test** on a copy of J0010 and compare the result with the finished J0010 sheet.

## Status at hand-off
- Autsheet 0.4.0 is built and installed. It has not been zoom-checked section by section on J0001 yet; the user asked for that check after the 0.4.0 changes.
- 0.4.0 changes: no red circles; hatch outlines count as lines; a dimension's text is checked against its own lines; text that doesn't fit is narrowed or moved.

````
