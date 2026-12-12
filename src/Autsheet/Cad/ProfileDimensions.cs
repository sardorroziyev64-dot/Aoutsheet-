using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>Places editable nominal dimensions on the paper-mm contour. Witnesses and
    /// values come from the extrusion definition, independent of the placement of its insert.</summary>
    public static class ProfileDimensions
    {
        public sealed class Result
        {
            public int Placed { get; internal set; }
            public int Existing { get; internal set; }
            public int ByLegend { get; internal set; }
            public List<string> Unplaced { get; } = new List<string>();
            public string Summary => $"Dimensions: {Placed} placed, {Existing} already present, " +
                $"{ByLegend} covered by radius markers, {Unplaced.Count} to review.";
        }

        struct View
        {
            public P Centre, Source, Half;
            public double Scale;
            public Obb Limit;
            public List<RadiusArc> Arcs;
            public P Map(Point2d p) => Centre + (new P(p.X, p.Y) - Source) * Scale;
        }

        struct RadiusArc
        {
            public P Centre;
            public double Radius, Start, Sweep;
            public Point2d At(double fraction)
            {
                double a=Start+fraction*Sweep;
                return new Point2d(Centre.X+Radius*Math.Cos(a),Centre.Y+Radius*Math.Sin(a));
            }
        }

        struct Position
        {
            public P Line, Text;
            public bool Custom;
            public Position(P line) { Line = line; Text = line; Custom = false; }
            public Position(P line, P text) { Line = line; Text = text; Custom = true; }
        }

        static readonly P X = new P(1, 0);
        static readonly P Y = new P(0, 1);
        static Point3d Pt(P v) => new Point3d(v.X, v.Y, 0);
        static bool Radial(ProfileDimensionFeature f) =>
            f.Kind == ProfileFeatureKind.Radius || f.Kind == ProfileFeatureKind.Diameter;

        public static Result Render(Database db, Transaction tr, BlockTableRecord ms,
            ProfileGeometry geometry, Point2d mainCentre, double scale)
        {
            if (!(scale > 0)) throw new ArgumentOutOfRangeException(nameof(scale));
            var report = new Result();
            var scene = Sheet.Read(tr, db);
            var g = geometry.Bounds;
            var half = new P((g.MaxPoint.X-g.MinPoint.X)/2, (g.MaxPoint.Y-g.MinPoint.Y)/2);
            var main = new View {
                Centre = Sheet.Pt(mainCentre),
                Source = new P(g.MinPoint.X+half.X, g.MinPoint.Y+half.Y),
                Half = half*scale, Scale = scale,
                Limit = new Obb(new P(153, 190), X, 129, 96),
                Arcs = TrueArcs(geometry)
            };
            var waiting = new List<ProfileDimensionFeature>();
            foreach (var f in ProfileFeatures.Detect(geometry).OrderByDescending(t => t.Priority))
            {
                if (AlreadyShown(scene, f, main)) { report.Existing++; continue; }
                // R0.254 corners are covered by the "Unspecified radii" note and the marker
                // circles drawn on the main view; J0010 never dimensions them.
                if (f.Kind == ProfileFeatureKind.Radius && Math.Abs(f.Value-Settings.UnspecifiedRadius)<.0005)
                { report.ByLegend++; continue; }
                if (Place(db, tr, ms, scene, f, main)) { report.Placed++; continue; }
                waiting.Add(f);
            }
            // J0010-style rows: heights from datum A, widths between mirrored faces (or positions from the
            // left edge) and face angles, so that every feature is located (ASME Y14.5). They are placed
            // after the feature sizes and take the outer tracks.
            // Shortest first, so each longer size sits outside the shorter ones and no extension line
            // crosses a dimension line of the same stack.
            foreach (var f in ProfileRows.Locations(geometry).OrderBy(x => x.Axis).ThenBy(x => x.Value))
            {
                if (AlreadyShown(scene, f, main)) { report.Existing++; continue; }
                if (Place(db, tr, ms, scene, f, main)) { report.Placed++; continue; }
                waiting.Add(f);
            }
            foreach (var angle in ProfileRows.Angles(geometry))
            {
                if (PlaceAngle(db, tr, ms, scene, angle, main)) { report.Placed++; continue; }
                report.Unplaced.Add(string.Format(CultureInfo.InvariantCulture, "Angle {0:0.##}° of {1} slanted face(s)",
                    angle.Degrees, angle.Count));
            }
            // Sizes that do not fit on the main view are listed for review; ASSHEET no longer
            // draws an automatic enlarged "Detail A M 4:1" window for them (user request, 0.6.2).
            foreach (var f in waiting)
                report.Unplaced.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0} {1:0.###} mm, witnesses ({2:0.###}, {3:0.###}) and ({4:0.###}, {5:0.###})",
                    f.Description, f.Value, f.A.X, f.A.Y, f.B.X, f.B.Y));
            return report;
        }

        static List<RadiusArc> TrueArcs(ProfileGeometry geometry)
        {
            var list=new List<RadiusArc>();
            foreach(var loop in geometry.Loops)
                for(int i=0;i<loop.NumberOfVertices;i++)
                {
                    double bulge=loop.GetBulgeAt(i);
                    if(Math.Abs(bulge)<1e-8) continue;
                    using(var arc=loop.GetArcSegment2dAt(i))
                    {
                        var start=loop.GetPoint2dAt(i);var c=arc.Center;
                        list.Add(new RadiusArc { Centre=Sheet.Pt(c), Radius=arc.Radius,
                            Start=Math.Atan2(start.Y-c.Y,start.X-c.X),Sweep=4*Math.Atan(bulge) });
                    }
                }
            return list;
        }

        static P Direction(ProfileDimensionFeature f, P a, P b)
        {
            if (f.Axis == ProfileFeatureAxis.Horizontal) return X;
            if (f.Axis == ProfileFeatureAxis.Vertical) return Y;
            var d = (b-a).Unit;
            return d.X < -.00001 || (Math.Abs(d.X)<.00001 && d.Y<0) ? d * -1 : d;
        }

        static bool AlreadyShown(Sheet scene, ProfileDimensionFeature f, View view)
        {
            P a=view.Map(f.A), b=view.Map(f.B), u=Direction(f,a,b);
            return scene.Dims.Any(d => !d.InBlock &&
                (Radial(f)
                    // "2X R15" style labels cover every arc of that radius in the view.
                    ? (f.Kind==ProfileFeatureKind.Radius ? d.Kind=="RAD" && (P.Dist(d.Center,a)<.005 || Labelled(d) && Contains(view.Limit,d.Center)) :
                        d.Kind=="DIA" && P.Dist((d.A+d.B)*.5,a)<.005) && Math.Abs(d.Value-f.Value)<.001
                    : d.Kind=="LIN" && Geo.LineAngle(d.Dir,u)<.01 &&
                        Math.Abs(Math.Min(d.A.Dot(u),d.B.Dot(u))-Math.Min(a.Dot(u),b.Dot(u)))<.005 &&
                        Math.Abs(Math.Max(d.A.Dot(u),d.B.Dot(u))-Math.Max(a.Dot(u),b.Dot(u)))<.005));
        }

        static bool Labelled(DimInfo d) =>
            System.Text.RegularExpressions.Regex.IsMatch(d.Text ?? "", @"^\s*\d+\s*[XxХх]");

        static Dimension Native(Database db, ProfileDimensionFeature f, View view)
        {
            P a=view.Map(f.A), b=view.Map(f.B), d=Direction(f,a,b);
            string label=f.Count>1 ? f.Count.ToString(CultureInfo.InvariantCulture)+"X <>" : "<>";
            Dimension dim;
            if (f.Kind==ProfileFeatureKind.Diameter)
                dim=new DiametricDimension(Pt(b),Pt(a*2-b),5,label,db.Dimstyle);
            else if (f.Kind==ProfileFeatureKind.Radius)
                dim=new RadialDimension(Pt(a),Pt(b),5,label,db.Dimstyle);
            else if (f.Axis==ProfileFeatureAxis.Aligned)
                dim=new AlignedDimension(Pt(a),Pt(b),Pt((a+b)*.5+d.Perp*5),label,db.Dimstyle);
            else
                dim=new RotatedDimension(Math.Atan2(d.Y,d.X),Pt(a),Pt(b),Pt((a+b)*.5+d.Perp*5),label,db.Dimstyle);
            dim.SetDatabaseDefaults(db);
            dim.DimensionStyle=db.Dimstyle;
            dim.Layer="Dimensions"; dim.ColorIndex=256; dim.DimensionText=label;
            // Archive S-Skal-5 keeps these as model properties. Its 0.7 scale
            // yields 2.8 mm plotted text and 1.05 mm closed-filled arrows.
            dim.Dimlfac=1/view.Scale; dim.Dimscale=.7; dim.Dimtxt=4; dim.Dimasz=1.5;
            dim.Dimsah=false; dim.Dimblk=ObjectId.Null; dim.Dimblk1=ObjectId.Null; dim.Dimblk2=ObjectId.Null;
            dim.Dimclrt=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,7);
            // J0010 house style: three decimals everywhere (80.5116 -> 80.512).
            dim.Dimdec=3;
            dim.Dimzin=8; dim.Dimtol=false; dim.Dimlim=false;
            // J0010 tolerances: sizes from 8 mm get ±0.2, from 48 mm ±0.3, in red with
            // 0.65 tolerance text; smaller sizes and radii stay nominal.
            double tol=Radial(f) ? 0 : f.Value>=48 ? .3 : f.Value>=8 ? .2 : 0;
            if(tol>0)
            {
                dim.Dimtol=true; dim.Dimtp=tol; dim.Dimtm=tol; dim.Dimtfac=.65;
                dim.Dimtdec=1; dim.Dimtzin=8;
                dim.Dimclrt=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,1);
            }
            dim.Dimalt=false; dim.Dimpost=""; dim.Dimexo=.625; dim.Dimexe=1;
            dim.DimfxlenOn=false;   // ASME: extension lines run from 1.5 mm off the feature to past the dimension line
            dim.Dimtad=1; dim.Dimgap=1; dim.Dimcen=0;
            Ansi.Style(dim);   // ASME Y14.5/Y14.2 sizes and unidirectional text
            return dim;
        }

        static IEnumerable<Position> Positions(ProfileDimensionFeature f, View view)
        {
            P a=view.Map(f.A), b=view.Map(f.B), m=(a+b)*.5;
            if (Radial(f))
            {
                var ray=(b-a).Unit;
                foreach(double reach in new[]{7.0,13,21,30,42,56})
                    foreach(double side in new[]{0.0,5,-5,11,-11,20,-20})
                        yield return new Position(b,b+ray*reach+ray.Perp*side);
                yield break;
            }
            P u=Direction(f,a,b), n=u.Perp;
            double extent=Math.Abs(n.X)*view.Half.X+Math.Abs(n.Y)*view.Half.Y;
            double centre=view.Centre.Dot(n), feature=m.Dot(n);
            int near=feature>=centre?1:-1;
            var tracks=new List<double>();
            if(f.Kind!=ProfileFeatureKind.Overall && f.Kind!=ProfileFeatureKind.Row)
            {
                tracks.Add(feature); tracks.Add(feature+near*4); tracks.Add(feature-near*4);
            }
            // ASME Y14.2: the first dimension line 10 mm from the view, then 6 mm apart (rows and overall sizes).
            var offsets=f.Kind==ProfileFeatureKind.Overall ? new[]{16.0,22,10,28,34,40,46} :
                f.Kind==ProfileFeatureKind.Row ? new[]{10.0,16,22,28,34,40,46,52,58} : new[]{5.0,11,17,23,29,36,44,53};
            foreach(var gap in offsets)
                foreach(var sign in new[]{near,-near}) tracks.Add(centre+sign*(extent+gap));
            foreach(double track in tracks)
            {
                var at=m+n*(track-feature);
                yield return new Position(at);
                double halfSpan=Math.Abs((b-a).Dot(u))*.5;
                foreach(double push in new[]{5.0,12,22})
                    foreach(double end in new[]{1.0,-1})
                        yield return new Position(at,at+u*(end*(halfSpan+push)));
            }
        }

        static bool Contains(Obb box, P p)
        {
            var d=p-box.C;
            return Math.Abs(d.Dot(box.U))<=box.Hu && Math.Abs(d.Dot(box.V))<=box.Hv;
        }

        static void PositionDimension(Dimension d, Position pos, P chord)
        {
            if(d is RadialDimension rd)
            {
                rd.Dimtmove=1; rd.TextPosition=Pt(pos.Text); rd.ChordPoint=Pt(chord);
            }
            else if(d is DiametricDimension dd)
            {
                dd.Dimtmove=1; dd.TextPosition=Pt(pos.Text); dd.ChordPoint=Pt(chord);
            }
            else
            {
                d.UsingDefaultTextPosition=true;
                if(d is RotatedDimension r) r.DimLinePoint=Pt(pos.Line);
                else ((AlignedDimension)d).DimLinePoint=Pt(pos.Line);
                if(pos.Custom) { d.Dimtmove=0; d.TextPosition=Pt(pos.Text); }
            }
            d.RecomputeDimensionBlock(true);
        }

        static bool Place(Database db, Transaction tr, BlockTableRecord ms, Sheet scene,
            ProfileDimensionFeature f, View view)
        {
            var choices=(f.Witnesses ?? new[]{(A:f.A,B:f.B)}).ToList();
            if(f.Kind==ProfileFeatureKind.Radius)
                foreach(var pair in choices.ToArray())
                    foreach(var arc in view.Arcs.Where(r=>P.Dist(r.Centre,Sheet.Pt(pair.A))<.0002 &&
                        Math.Abs(r.Radius-f.Value)<.0002))
                        foreach(double portion in new[]{.24,.76,.1,.9})
                            choices.Add((pair.A,arc.At(portion)));
            foreach(var pair in choices)
            {
                var local=new ProfileDimensionFeature { Kind=f.Kind, Axis=f.Axis, A=pair.A, B=pair.B,
                    Value=f.Value, Priority=f.Priority, RepeatedAt=f.RepeatedAt, Witnesses=f.Witnesses,
                    IsTapered=f.IsTapered, Description=f.Description };
                if(PlaceWitnesses(db,tr,ms,scene,local,view)) return true;
            }
            return false;
        }

        static bool PlaceWitnesses(Database db, Transaction tr, BlockTableRecord ms, Sheet scene,
            ProfileDimensionFeature f, View view)
        {
            if(!Contains(view.Limit,view.Map(f.A)) || !Contains(view.Limit,view.Map(f.B))) return false;
            var d=Native(db,f,view);
            ms.AppendEntity(d); tr.AddNewlyCreatedDBObject(d,true);
            var trial=new Sheet();
            var b=view.Map(f.B);
            Position? best=null;
            int bestCross=int.MaxValue;
            var dimensionIds=new HashSet<ObjectId>(scene.Dims.Where(k=>!k.InBlock).Select(k=>k.Id));
            foreach(var pos in Positions(f,view))
            {
                if(!Contains(view.Limit,pos.Custom?pos.Text:pos.Line)) continue;
                PositionDimension(d,pos,b);
                trial.Refresh(d,tr);
                if(d is RadialDimension r && P.Dist(Sheet.Pt(r.ChordPoint),b)>.01) continue;
                // Location rows may cross the outline with their extension lines, and (ASME Y14.2) other
                // extension lines; a baseline stack shares its datum extension line. Never a dimension line.
                P? own=f.Kind==ProfileFeatureKind.Row ? Direction(f,view.Map(f.A),b) : (P?)null;
                int cross=Score(scene,trial,view,dimensionIds,bestCross,own);
                if(cross<bestCross)
                {
                    best=pos; bestCross=cross;
                    if(cross==0) break;
                }
            }
            if(!best.HasValue) { d.Erase(); return false; }
            PositionDimension(d,best.Value,b);
            scene.Refresh(d,tr);
            P a=view.Map(f.A);
            scene.Dims.Add(new DimInfo { Id=d.ObjectId, Lfac=1/view.Scale, Kind=Radial(f)?
                (f.Kind==ProfileFeatureKind.Diameter?"DIA":"RAD"):"LIN", A=f.Kind==ProfileFeatureKind.Diameter?a*2-b:a,
                B=b, Dir=Direction(f,a,b), Center=a, Value=f.Value });
            return true;
        }

        /// <summary>Number of outline crossings of a trial dimension, or int.MaxValue when it is not
        /// allowed: outside the view area, text not clear, or crossing another dimension.</summary>
        static int Score(Sheet scene, Sheet trial, View view, HashSet<ObjectId> dimensionIds, int bestCross, P? own=null)
        {
            Dictionary<ObjectId,P> linear=null;
            if(own.HasValue)
                linear=scene.Dims.Where(k=>!k.InBlock && k.Kind=="LIN").GroupBy(k=>k.Id).ToDictionary(g=>g.Key,g=>g.First().Dir);
            bool Extension(Seg g, P along) => Math.Abs((g.B-g.A).Unit.Dot(along.Unit))<.01 && (g.B-g.A).Len>.3;
            if(trial.Texts.Count==0 || trial.Texts.Any(t=>t.Box.Corners().Any(c=>!Contains(view.Limit,c)))) return int.MaxValue;
            if(trial.Texts.Any(t=>Checks.Level(scene,t,out _)!=0 || Checks.Level(trial,t,out _)!=0)) return int.MaxValue;
            if(trial.Segs.Any(s=>!Contains(view.Limit,s.S.A)||!Contains(view.Limit,s.S.B))) return int.MaxValue;
            if(trial.Segs.Any(s=>scene.Texts.Any(t=>t.Box.Grow(Settings.ClearanceMm).Hits(s.S)))) return int.MaxValue;
            int cross=0;
            foreach(var s in trial.Segs)
            {
                foreach(var t in scene.Segs)
                {
                    if(t.MinX>s.MaxX+.001 || t.MaxX<s.MinX-.001 || t.MinY>s.MaxY+.001 || t.MaxY<s.MinY-.001) continue;
                    if(dimensionIds.Contains(t.Src) && Checks.StrokeIntersection(s.S,t.S).HasValue)
                    {
                        if(own.HasValue && linear.TryGetValue(t.Src,out var dir) && Extension(s.S,own.Value) && Extension(t.S,dir)) continue;
                        return int.MaxValue;
                    }
                    if(ProperCross(s.S,t.S)) cross++;
                }
                if(cross>=bestCross) return cross;
            }
            return cross;
        }

        /// <summary>Angle of slanted faces to the horizontal, measured on the void side of a face from one
        /// of its ends: "nX" when several faces share it.</summary>
        static bool PlaceAngle(Database db, Transaction tr, BlockTableRecord ms, Sheet scene, ProfileAngle angle, View view)
        {
            // already shown (e.g. the CP009 archive hook angle)
            if(scene.Dims.Any(x=>!x.InBlock && x.Kind=="OTHER" && Math.Abs(x.Value*180/Math.PI-angle.Degrees)<.05)) return true;
            string label=(angle.Count>1 ? angle.Count.ToString(CultureInfo.InvariantCulture)+"X " : "")+"<>";
            var dimensionIds=new HashSet<ObjectId>(scene.Dims.Where(k=>!k.InBlock).Select(k=>k.Id));
            var trial=new Sheet();
            LineAngularDimension2 d=null;
            (P V,P E,P H,double R)? best=null; int bestCross=int.MaxValue;
            foreach(var face in angle.Faces.OrderByDescending(x=>x.A.GetDistanceTo(x.B)))
            {
                P a=view.Map(face.A), b=view.Map(face.B);
                if(!Contains(view.Limit,a) || !Contains(view.Limit,b)) continue;
                foreach(var (v,e) in new[]{(a,(b-a).Unit),(b,(a-b).Unit)})
                    foreach(var h in new[]{X,X*-1})
                    {
                        if(e.Dot(h)<=0) continue;                          // the acute angle
                        var bisector=(e+h).Unit;
                        if(bisector.Dot(face.Void)<=0) continue;           // on the open side of the face
                        foreach(double r in new[]{8.0,12,16,21,27})
                        {
                            if(d==null)
                            {
                                d=new LineAngularDimension2(Pt(v),Pt(v+e*10),Pt(v),Pt(v+h*10),Pt(v+bisector*r),label,db.Dimstyle);
                                Style(db,d); ms.AppendEntity(d); tr.AddNewlyCreatedDBObject(d,true);
                            }
                            Set(d,v,e,h,bisector*r);
                            trial.Refresh(d,tr);
                            int cross=Score(scene,trial,view,dimensionIds,bestCross);
                            if(cross<bestCross) { best=(v,e,h,r); bestCross=cross; if(cross==0) goto done; }
                        }
                    }
            }
            done:
            if(!best.HasValue) { d?.Erase(); return false; }
            var (bv,be,bh,br)=best.Value;
            Set(d,bv,be,bh,(be+bh).Unit*br);
            scene.Refresh(d,tr);
            scene.Dims.Add(new DimInfo { Id=d.ObjectId, Lfac=1, Kind="OTHER", A=bv, B=bv, TextPos=Sheet.Pt(d.TextPosition),
                Value=angle.Degrees*Math.PI/180 });
            return true;
        }

        static void Set(LineAngularDimension2 d, P v, P e, P h, P arc)
        {
            // the defining lines run as far as the arc so its ends sit on extension lines
            double reach=Math.Max(10,arc.Len+2);
            d.XLine1Start=Pt(v); d.XLine1End=Pt(v+e*reach);
            d.XLine2Start=Pt(v); d.XLine2End=Pt(v+h*reach);
            d.ArcPoint=Pt(v+arc);
            d.UsingDefaultTextPosition=true;
            d.RecomputeDimensionBlock(true);
        }

        static void Style(Database db, Dimension dim)
        {
            dim.SetDatabaseDefaults(db);
            dim.DimensionStyle=db.Dimstyle;
            dim.Layer="Dimensions"; dim.ColorIndex=256;
            dim.Dimsah=false; dim.Dimblk=ObjectId.Null; dim.Dimblk1=ObjectId.Null; dim.Dimblk2=ObjectId.Null;
            dim.Dimclrt=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,7);
            dim.Dimtol=false; dim.Dimlim=false; dim.Dimalt=false; dim.Dimpost="";
            dim.Dimadec=2; dim.Dimazin=2;   // 45° and 37.5°, no trailing zeros (ASME)
            dim.DimfxlenOn=false; dim.Dimtad=1; dim.Dimgap=1; dim.Dimcen=0;
            Ansi.Style(dim);
        }

        static bool ProperCross(Seg a, Seg b)
        {
            var u=a.B-a.A;var v=b.B-b.A;
            double det=u.X*v.Y-u.Y*v.X;
            if(Math.Abs(det)<1e-7) return false;
            var z=b.A-a.A;
            double t=(z.X*v.Y-z.Y*v.X)/det, q=(z.X*u.Y-z.Y*u.X)/det;
            return t>.001 && t<.999 && q>.001 && q<.999;
        }
    }
}
