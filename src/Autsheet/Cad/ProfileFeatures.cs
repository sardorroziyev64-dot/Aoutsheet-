using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    public enum ProfileFeatureKind { Overall, Wall, EnclosedOpening, OpenGap, Projection, Location, Radius, Diameter, Row }
    public enum ProfileFeatureAxis { Horizontal, Vertical, Aligned, Radial }

    public sealed class ProfileDimensionFeature
    {
        public ProfileFeatureKind Kind { get; internal set; }
        public ProfileFeatureAxis Axis { get; internal set; }
        public Point2d A { get; internal set; }
        public Point2d B { get; internal set; }
        public double Value { get; internal set; }
        public int Priority { get; internal set; }
        public int Count => RepeatedAt.Count;
        public IReadOnlyList<Point2d> RepeatedAt { get; internal set; }
        public IReadOnlyList<(Point2d A, Point2d B)> Witnesses { get; internal set; }
        public string Description { get; internal set; }
        /// <summary>For a tapered face pair the two witnesses identify a local section.</summary>
        public bool IsTapered { get; internal set; }
    }

    /// <summary>Nominal CAD dimensions. Geometry alone establishes neither a fit nor a tolerance.</summary>
    public static class ProfileFeatures
    {
        const double Eps = 1e-7, Repeat = 1e-5, Parallel = 1e-7;
        static readonly P X = new P(1, 0), Y = new P(0, 1);
        static Point2d Pt(P p) => new Point2d(p.X, p.Y);
        static double Cross(P a, P b) => a.X * b.Y - a.Y * b.X;

        sealed class Face
        {
            public P A, B, Centre;
            public double Radius, Start, Sweep;
            public Ring Ring;
            public int Id;
            public bool Arc => Radius > 0;
            public P Direction => (B - A).Unit;
            public P Mid => Arc ? At(Start + Sweep * .5) : (A + B) * .5;
            public P At(double angle) => Centre + new P(Math.Cos(angle), Math.Sin(angle)) * Radius;
            public bool ContainsAngle(double angle)
            {
                double turn = ((Sweep > 0 ? angle - Start : Start - angle) % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI);
                return turn <= Math.Abs(Sweep) + 1e-9 || 2 * Math.PI - turn < 1e-9;
            }
            public IEnumerable<P> ExtremePoints(P direction)
            {
                yield return A; yield return B;
                if (Arc)
                {
                    double angle = Math.Atan2(direction.Y, direction.X);
                    if (ContainsAngle(angle)) yield return At(angle);
                    if (ContainsAngle(angle + Math.PI)) yield return At(angle + Math.PI);
                }
            }
        }

        sealed class Ring
        {
            public readonly List<Face> Faces = new List<Face>();
            public bool Hole, Circle;
            public double Area;
        }

        sealed class Candidate
        {
            public ProfileFeatureKind Kind;
            public ProfileFeatureAxis Axis;
            public P A, B, Station;
            public double Value;
            public int Priority;
            public string Description, Family;
            public bool Tapered;
        }

        struct Hit
        {
            public Face Face;
            public P P;
            public double U;
        }

        sealed class Band
        {
            public Face A, B;
            public double Start, End;
            public bool Metal;
        }

        public static IReadOnlyList<ProfileDimensionFeature> Detect(ProfileGeometry geometry)
        {
            if (geometry == null) throw new ArgumentNullException(nameof(geometry));
            int id = 0;
            var rings = new List<Ring>();
            foreach (var loop in geometry.Loops)
            {
                var ring = new Ring { Area = Math.Abs(loop.Area) };
                for (int i = 0; i < loop.NumberOfVertices; i++)
                {
                    var a = Sheet.Pt(loop.GetPoint2dAt(i));
                    var b = Sheet.Pt(loop.GetPoint2dAt((i + 1) % loop.NumberOfVertices));
                    if (P.Dist(a, b) <= Eps) continue;
                    var f = new Face { A = a, B = b, Id = id++, Ring = ring };
                    double bulge = loop.GetBulgeAt(i);
                    if (Math.Abs(bulge) > 1e-10)
                    {
                        f.Centre = (a + b) * .5 + (b - a).Perp * ((1 - bulge * bulge) / (4 * bulge));
                        f.Radius = P.Dist(f.Centre, a);
                        f.Start = Math.Atan2(a.Y - f.Centre.Y, a.X - f.Centre.X);
                        f.Sweep = 4 * Math.Atan(bulge);
                    }
                    ring.Faces.Add(f);
                }
                if (ring.Faces.Count != 0) rings.Add(ring);
            }
            if (rings.Count == 0) return Array.Empty<ProfileDimensionFeature>();
            // ProfileGeometry validates a single exterior contour with disjoint interior holes.
            var outside = rings.OrderByDescending(r => r.Area).First();
            foreach (var r in rings)
            {
                r.Hole = r != outside;
                var first = r.Faces[0];
                r.Circle = first.Arc && r.Faces.All(f => SameArc(first, f))
                    && Math.Abs(Math.Abs(r.Faces.Sum(f => f.Sweep)) - 2 * Math.PI) < 1e-6;
            }
            var faces = rings.SelectMany(r => r.Faces).ToList();
            var result = new List<Candidate>();
            foreach (var axis in new[] { X, Y }) Envelope(result, outside, axis, true);
            foreach (var r in rings) Radials(result, r);

            // Axial cuts of the true outline distinguish alternating metal and air. Extra
            // directions arise only when at least two actual inclined faces are parallel.
            var directions = new List<P> { X, Y };
            var slopes = faces.Where(f => !f.Arc && Math.Min(Math.Abs(f.Direction.X), Math.Abs(f.Direction.Y)) > .025).ToList();
            foreach (var f in slopes)
            {
                P dir = f.Direction.Perp;
                if (dir.X < 0) dir = dir * -1;
                if (directions.Any(s => Math.Abs(Cross(s, dir)) < Parallel)) continue;
                if (slopes.Any(g => g != f && Math.Abs(Cross(g.Direction, f.Direction)) < Parallel))
                    directions.Add(dir);
            }
            foreach (P dir in directions) Scan(result, faces, outside, dir);
            foreach (var r in rings)
            {
                if (!r.Circle && r.Hole)
                    foreach (var axis in new[] { X, Y })
                        if (!result.Any(c => c.Kind == ProfileFeatureKind.EnclosedOpening && c.Axis == Axis(axis)
                            && c.Family == "void " + r.Faces[0].Id))
                            Envelope(result, r, axis, false);
                Steps(result, r);
            }
            HoleLocations(result, rings, outside);
            Pitch(result);
            return Group(result);
        }

        static bool SameArc(Face a, Face b) => a.Arc && b.Arc && P.Dist(a.Centre, b.Centre) <= Repeat
            && Math.Abs(a.Radius - b.Radius) <= Repeat && Math.Sign(a.Sweep) == Math.Sign(b.Sweep);

        static ProfileFeatureAxis Axis(P direction) =>
            Math.Abs(direction.Y) < Eps ? ProfileFeatureAxis.Horizontal :
            Math.Abs(direction.X) < Eps ? ProfileFeatureAxis.Vertical : ProfileFeatureAxis.Aligned;

        static Candidate Measure(ProfileFeatureKind kind, P dir, P a, P b, int priority, string description, string family)
        {
            if ((b - a).Dot(dir) < 0) { var tmp = a; a = b; b = tmp; }
            return new Candidate { Kind = kind, Axis = Axis(dir), A = a, B = b, Station = (a + b) * .5,
                Value = (b - a).Dot(dir), Priority = priority, Description = description, Family = family };
        }

        static P Support(Ring r, P dir)
        {
            var pts = r.Faces.SelectMany(f => f.ExtremePoints(dir)).ToList();
            double max = pts.Max(p => p.Dot(dir));
            // An extension line attached to a land starts on the actual land, clear of the blend.
            var land = r.Faces.Where(f => !f.Arc && Math.Abs(f.A.Dot(dir) - max) < Eps && Math.Abs(f.B.Dot(dir) - max) < Eps)
                .OrderByDescending(f => P.Dist(f.A, f.B)).FirstOrDefault();
            return land != null ? land.Mid : pts.First(p => max - p.Dot(dir) < Eps);
        }

        static void Envelope(List<Candidate> output, Ring r, P dir, bool outer)
        {
            var a = Support(r, dir * -1); var b = Support(r, dir);
            output.Add(Measure(outer ? ProfileFeatureKind.Overall : ProfileFeatureKind.EnclosedOpening, dir, a, b,
                outer ? 100 : 72, outer ? "Overall section envelope" : "Maximum extent of enclosed opening",
                outer ? "overall" : "void " + r.Faces[0].Id));
        }

        static void Radials(List<Candidate> output, Ring r)
        {
            if (r.Circle)
            {
                var f = r.Faces[0];
                var p = f.Centre + new P(Math.Sqrt(.5),Math.Sqrt(.5)) * f.Radius;
                output.Add(new Candidate { Kind = ProfileFeatureKind.Diameter, Axis = ProfileFeatureAxis.Radial,
                    A = f.Centre, B = p, Station = p, Value = f.Radius * 2, Priority = 94,
                    Family = r.Hole ? "round opening" : "round outside", Description = r.Hole ? "Circular opening diameter" : "Outside diameter" });
                return;
            }
            // A physical blend may be split across adjacent CAD segments, including across vertex zero.
            for (int i = 0; i < r.Faces.Count; i++)
            {
                var f = r.Faces[i];
                if (!f.Arc || SameArc(r.Faces[(i+r.Faces.Count-1)%r.Faces.Count], f)) continue;
                double sweep = f.Sweep;
                for (int k = 1; k < r.Faces.Count && SameArc(f, r.Faces[(i+k)%r.Faces.Count]); k++)
                    sweep += r.Faces[(i+k)%r.Faces.Count].Sweep;
                var p = f.At(f.Start + sweep / 2);
                output.Add(new Candidate { Kind=ProfileFeatureKind.Radius, Axis=ProfileFeatureAxis.Radial,
                    A=f.Centre, B=p, Value=f.Radius, Station=p, Priority=Math.Abs(f.Radius-Settings.UnspecifiedRadius)<Repeat?42:80,
                    Family="radius",Description="Circular profile arc radius" });
            }
        }

        static void Intersect(Face f, P dir, P tangent, double station, List<Hit> hits)
        {
            void Add(P p) => hits.Add(new Hit { Face = f, P = p, U = p.Dot(dir) });
            if (!f.Arc)
            {
                double a = f.A.Dot(tangent), b = f.B.Dot(tangent);
                if ((a > station) != (b > station)) Add(f.A + (f.B-f.A) * ((station-a)/(b-a)));
                return;
            }
            double v = station - f.Centre.Dot(tangent);
            double square = (f.Radius-v)*(f.Radius+v);
            if (square <= 0) return;
            double half = Math.Sqrt(square);
            foreach (double h in new[]{-half,half})
            {
                P p=f.Centre+tangent*v+dir*h;
                if (f.ContainsAngle(Math.Atan2(p.Y-f.Centre.Y,p.X-f.Centre.X))) Add(p);
            }
        }

        static void Scan(List<Candidate> output,List<Face> faces,Ring outside,P dir)
        {
            var tangent = dir.Perp;
            var events = faces.SelectMany(f=>f.ExtremePoints(tangent)).Select(p=>p.Dot(tangent)).OrderBy(v=>v).ToList();
            var breaks=new List<double>();
            foreach(double v in events) if(breaks.Count==0 || v-breaks[breaks.Count-1]>Eps) breaks.Add(v);
            var all=new Dictionary<(int,int),List<Band>>();
            // Cardinal cuts also cover small CAD draft angles; only constant normal widths
            // may be called a uniform wall. Narrow tapered openings are labelled at a real tangency.
            double faceTolerance=Axis(dir)==ProfileFeatureAxis.Aligned?Parallel:.02;
            for(int i=1;i<breaks.Count;i++)
            {
                var hits=new List<Hit>();
                double low=breaks[i-1],high=breaks[i], station=(low+high)*.5;
                foreach(var f in faces) Intersect(f,dir,tangent,station,hits);
                hits.Sort((a,b)=>a.U.CompareTo(b.U));
                if(hits.Count%2!=0) continue;
                for(int j=1;j<hits.Count;j++)
                {
                    var left=hits[j-1];var right=hits[j];var a=left.Face;var b=right.Face;
                    if(a.Arc || b.Arc || left.U+Eps>=right.U || Math.Abs(a.Direction.Dot(dir))>faceTolerance ||
                       Math.Abs(b.Direction.Dot(dir))>faceTolerance) continue;
                    var key=(a.Id,b.Id);
                    if(!all.TryGetValue(key,out var list)) all.Add(key,list=new List<Band>());
                    if(list.Count>0 && Math.Abs(list[list.Count-1].End-low)<Eps) list[list.Count-1].End=high;
                    else list.Add(new Band{A=a,B=b,Start=low,End=high,Metal=(j%2)==1});
                }
            }
            var axis=Axis(dir);
            double overall=axis==ProfileFeatureAxis.Aligned ? 0 :
                (Support(outside,dir)-Support(outside,dir * -1)).Dot(dir);
            foreach(var bands in all.Values)
            {
                var band=bands.OrderByDescending(b=>b.End-b.Start).First();
                var a=band.A; var b=band.B;
                bool tapered=Math.Abs(Cross(a.Direction,b.Direction))>Parallel;
                // The end of their common flat range identifies tapered widths without a guessed inspection station.
                double at=tapered?band.Start:(band.Start+band.End)*.5;
                P On(Face f) => f.A+(f.B-f.A)*((at-f.A.Dot(tangent))/(f.B-f.A).Dot(tangent));
                var p=On(a);var q=On(b);double value=(q-p).Dot(dir);
                if(value<Eps || Math.Abs(value-overall)<Repeat) continue;
                bool enclosed=!band.Metal && a.Ring==b.Ring && a.Ring.Hole;
                bool longFlat = band.End-band.Start >= value*.65;
                var kind=band.Metal ? (a.Ring.Hole || b.Ring.Hole || longFlat ? ProfileFeatureKind.Wall : ProfileFeatureKind.Projection)
                    : enclosed ? ProfileFeatureKind.EnclosedOpening : ProfileFeatureKind.OpenGap;
                bool shortFacing=!enclosed && !band.Metal && band.End-band.Start<Math.Min(.10,value*.04);
                if(shortFacing) continue;
                string family=enclosed?"void "+a.Ring.Faces[0].Id : band.Metal ? "metal span" : "open span";
                string description=kind==ProfileFeatureKind.Wall?"Metal between opposing faces":
                    kind==ProfileFeatureKind.Projection?"Solid feature span":enclosed?"Enclosed opening":"Open gap between faces";
                int priority=kind==ProfileFeatureKind.EnclosedOpening?91:kind==ProfileFeatureKind.Wall?86:
                    kind==ProfileFeatureKind.OpenGap?83:68;
                var candidate=Measure(kind,dir,p,q,priority,description+(tapered?" at end of common straight faces":""),family);
                candidate.Tapered=tapered;
                output.Add(candidate);
            }
        }

        static void Steps(List<Candidate> output,Ring ring)
        {
            // Adjacent levels of the same facing surface form a ledge or a rib depth.
            // Tangent fillets lie between true flats; chord lengths of blends are not feature sizes.
            var flats=ring.Faces.Where(f=>!f.Arc).ToList();
            if(flats.Count<3) return;
            for(int i=0;i<flats.Count;i++)
            {
                var a=flats[i];
                var t=a.Direction;
                P dir;
                if(Math.Abs(t.X)<Parallel) dir=X;
                else if(Math.Abs(t.Y)<Parallel) dir=Y;
                else continue;
                int connectors=0;
                for(int k=1;k<flats.Count && connectors<=2;k++)
                {
                    var b=flats[(i+k)%flats.Count];
                    if(Math.Abs(Cross(t,b.Direction))>Parallel) {connectors++;continue;}
                    if(connectors==0 || t.Dot(b.Direction)<0) break;
                    double rise=Math.Abs((b.A-a.B).Dot(dir));
                    if(rise<=Repeat) break;
                    var step=Measure(ProfileFeatureKind.Projection,dir,a.B,b.A,75,
                        "Offset between neighboring parallel lands","ledge offset");
                    if(!HasSameSpan(output,step)) output.Add(step);
                    break;
                }
            }
        }

        static bool HasSameSpan(IEnumerable<Candidate> existing,Candidate q)
        {
            // A repeated nominal value on a different pair of faces is still a distinct dimension.
            P d=q.Axis==ProfileFeatureAxis.Horizontal?X:Y;
            return existing.Any(c=>c.Axis==q.Axis && c.Kind!=ProfileFeatureKind.Radius && c.Kind!=ProfileFeatureKind.Diameter &&
                Math.Abs(c.Value-q.Value)<Repeat && Math.Abs((c.A-q.A).Dot(d))<Repeat && Math.Abs((c.B-q.B).Dot(d))<Repeat);
        }

        static void HoleLocations(List<Candidate> output,List<Ring> rings,Ring outside)
        {
            foreach(var hole in rings.Where(r=>r.Hole && r.Circle))
            {
                var f=hole.Faces[0];
                if(outside.Circle && P.Dist(f.Centre,outside.Faces[0].Centre)<Repeat)
                {
                    P radial=new P(Math.Sqrt(.5),Math.Sqrt(.5));
                    output.Add(Measure(ProfileFeatureKind.Wall,radial,f.Centre+radial*f.Radius,
                        f.Centre+radial*outside.Faces[0].Radius,93,"Radial wall of concentric circular contours","radial metal"));
                    continue;
                }
                foreach(var dir in new[]{X,Y})
                {
                    var first=Support(outside,dir * -1);var last=Support(outside,dir);
                    var side=(f.Centre-first).Dot(dir)<(last-f.Centre).Dot(dir)?first:last;
                    var q=Measure(ProfileFeatureKind.Location,dir,side,f.Centre,73,"Circular opening centre from exterior face","hole centre");
                    if(q.Value>Repeat && !HasSameSpan(output,q)) output.Add(q);
                }
            }
            // Give each enclosed opening or slot a location only if its near side isn't
            // already located by an explicit wall, gap or step on those same support planes.
            foreach(var opening in output.Where(c=>c.Kind==ProfileFeatureKind.OpenGap || c.Kind==ProfileFeatureKind.EnclosedOpening).ToList())
            {
                if(opening.Axis==ProfileFeatureAxis.Aligned) continue;
                P d=opening.Axis==ProfileFeatureAxis.Horizontal?X:Y;
                var first=Support(outside,d * -1);var last=Support(outside,d);
                var near=(opening.A-first).Dot(d)<(last-opening.B).Dot(d);
                var q=Measure(ProfileFeatureKind.Location,d,near?first:opening.B,near?opening.A:last,59,
                    "Opening face located from nearest outside extent","opening location");
                if(q.Value>Repeat && !HasSameSpan(output,q)) output.Add(q);
            }
        }

        static void Pitch(List<Candidate> output)
        {
            var spans=output.Where(c=>!c.Tapered && (c.Kind==ProfileFeatureKind.Wall || c.Kind==ProfileFeatureKind.OpenGap ||
                c.Kind==ProfileFeatureKind.EnclosedOpening) && c.Axis!=ProfileFeatureAxis.Aligned).ToList();
            foreach(var a in spans)
            {
                P d=a.Axis==ProfileFeatureAxis.Horizontal?X:Y;
                var b=spans.Where(c=>c.Kind==a.Kind && c.Axis==a.Axis && Math.Abs(c.Value-a.Value)<Repeat &&
                        (c.A-a.A).Dot(d)>a.Value+Repeat && Math.Abs((c.A-a.A).Dot(d.Perp))<Math.Max(.2,a.Value*.25))
                    .OrderBy(c=>(c.A-a.A).Dot(d)).FirstOrDefault();
                if(b==null) continue;
                var q=Measure(ProfileFeatureKind.Location,d,a.A,b.A,66,
                    "Pitch between corresponding faces of equal spans","face pitch");
                if(!HasSameSpan(output,q)) output.Add(q);
            }
        }

        static IReadOnlyList<ProfileDimensionFeature> Group(List<Candidate> all)
        {
            var groups=new List<List<Candidate>>();
            foreach(var item in all.Where(c=>c.Value>Eps).OrderByDescending(c=>c.Priority))
            {
                // Same-size cavities can share a width callout even if owned by separate holes.
                string family=item.Family.StartsWith("void ",StringComparison.Ordinal)?"void":item.Family;
                bool Same(Candidate other)
                {
                    string otherFamily=other.Family.StartsWith("void ",StringComparison.Ordinal)?"void":other.Family;
                    if(other.Kind!=item.Kind || other.Axis!=item.Axis || otherFamily!=family ||
                        Math.Abs(other.Value-item.Value)>Repeat || other.Tapered!=item.Tapered) return false;
                    // Mirror images (left and right legs of a symmetric profile) are the same feature:
                    // one "nX" callout, not "2X" on each side.
                    if(item.Axis==ProfileFeatureAxis.Aligned)
                    {
                        P u=(item.B-item.A).Unit, v=(other.B-other.A).Unit;
                        bool parallel=Math.Abs(Cross(u,v))<=Parallel;
                        bool mirrored=Math.Abs(Math.Abs(u.X)-Math.Abs(v.X))<=1e-6 && Math.Abs(Math.Abs(u.Y)-Math.Abs(v.Y))<=1e-6;
                        if(!parallel && !mirrored) return false;
                    }
                    return item.Kind!=ProfileFeatureKind.Location || item.Family=="face pitch";
                }
                var group=groups.FirstOrDefault(g=>Same(g[0]));
                if(group==null) {groups.Add(new List<Candidate>{item});continue;}
                bool Duplicate(Candidate other)
                {
                    if(item.Axis==ProfileFeatureAxis.Radial)
                        return P.Dist(item.Station,other.Station)<Repeat && P.Dist(item.A,other.A)<Repeat;
                    // Multiple samples of one coplanar wall aren't independent instances.
                    P d=item.Axis==ProfileFeatureAxis.Horizontal?X:item.Axis==ProfileFeatureAxis.Vertical?Y:(item.B-item.A).Unit;
                    if(item.Kind==ProfileFeatureKind.EnclosedOpening && item.Family!=other.Family) return false;
                    return Math.Abs((item.A-other.A).Dot(d))<Repeat && Math.Abs((item.B-other.B).Dot(d))<Repeat;
                }
                if(!group.Any(Duplicate)) group.Add(item);
            }
            return groups.Select(g=>
            {
                var c=g[0];
                return new ProfileDimensionFeature{Kind=c.Kind,Axis=c.Axis,A=Pt(c.A),B=Pt(c.B),Value=c.Value,
                    Priority=c.Priority,Description=c.Description,IsTapered=c.Tapered,
                    RepeatedAt=g.Select(x=>Pt(x.Station)).ToArray(),
                    Witnesses=g.Select(x=>(Pt(x.A),Pt(x.B))).ToArray()};
            }).ToList();
        }
    }
}
