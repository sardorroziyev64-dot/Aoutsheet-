using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autsheet.Core;

namespace Autsheet.Cad
{
    /// <summary>Transient, closed section curves in millimetres, in definition coordinates.
    /// The caller owns this object. Clone a curve before appending it to a drawing.</summary>
    public sealed class ProfileGeometry : IDisposable
    {
        private const double Eps = 1e-7;
        private const double CircleTolerance = 0.001; // maximum reported excess radius in mm
        private readonly List<Polyline> loops = new List<Polyline>();
        public IReadOnlyList<Polyline> Loops => loops;
        public Extents3d Bounds { get; private set; }
        public Point2d Centroid { get; private set; }
        public Point2d CircleCenter { get; private set; }
        public double CircleRadius { get; private set; }
        public double CircleErrorBound { get; private set; }
        public double Area { get; private set; }
        public double Ixx { get; private set; }
        public double Iyy { get; private set; }
        /// <summary>Positive integral of (x - cx)(y - cy) over material.</summary>
        public double Ixy { get; private set; }
        public double PerimeterOut { get; private set; }
        public double WxPlus { get; private set; }
        public double WxMinus { get; private set; }
        public double WyPlus { get; private set; }
        public double WyMinus { get; private set; }
        public double IxRadius { get; private set; }
        public double IyRadius { get; private set; }
        public double KernXPlus { get; private set; }
        public double KernXMinus { get; private set; }
        public double KernYPlus { get; private set; }
        public double KernYMinus { get; private set; }

        private ProfileGeometry() { }
        public void Dispose()
        {
            foreach (var loop in loops) loop.Dispose();
            loops.Clear();
        }

        public static ProfileGeometry Read(Transaction tr, BlockReference br)
        {
            var record = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
            // The insert may be mirrored, rotated or scaled to inches in an assembly.
            // Its referenced definition is the source. OPC unitless definitions are mm.
            double mm = record.Units == UnitsValue.Undefined ? 1 :
                UnitsConverter.GetConversionFactor(record.Units, UnitsValue.Millimeters);
            var transform = Matrix3d.Scaling(mm, Point3d.Origin) *
                            Matrix3d.Displacement(Point3d.Origin - record.Origin);
            var g = new ProfileGeometry();
            try
            {
                var shapes = new List<Ring>();
                var circles = new List<Ring>();
                var open = new List<Edge>();
                double? plane = null;
                Collect(tr, record, transform, new HashSet<ObjectId>(), shapes, circles, open, ref plane);
                JoinCycles(open, shapes);
                // Ignore centermarks drawn as full circles concentric with a corner arc,
                // and drafting circles circumscribing a noncircular profile.
                foreach (var circle in circles)
                {
                    Edge c = circle.Edges[0];
                    if (shapes.Any(r => r.Edges.Any(e => e.IsArc &&
                        P.Dist(c.Center, e.Center) < Eps && Math.Abs(c.Radius - e.Radius) < Eps))) continue;
                    if (shapes.Count > 0 && shapes.All(r => r.Edges.All(e =>
                        e.Farthest(c.Center) <= c.Radius + Eps)) &&
                        shapes.Any(r => r.Edges.Any(e => Math.Abs(e.Farthest(c.Center) - c.Radius) < Eps))) continue;
                    shapes.Add(circle);
                }
                if (shapes.Count == 0) throw Invalid("No closed section boundary was found in the selected block.");
                g.Measure(shapes);
                return g;
            }
            catch { g.Dispose(); throw; }
        }

        private static InvalidOperationException Invalid(string message) => new InvalidOperationException(message);

        private static bool ConstructionLayer(Entity e)
        {
            string layer = e.Layer.ToUpperInvariant();
            return layer == "DEFPOINTS" || layer == "TEXT" || layer == "LINES" && e is Circle ||
                   layer.Contains("CENTRE") || layer.Contains("CENTER") || layer.Contains("CENTERLINE") ||
                   layer.Contains("ОСЕВ") || layer.Contains("ЦЕНТР") || layer.Contains("DIMENSION") ||
                   layer.Contains("CONSTRUCTION") || layer.Contains("AUTSHEET-FLAGS");
        }

        private static void Collect(Transaction tr, BlockTableRecord record, Matrix3d map,
            HashSet<ObjectId> ancestors, List<Ring> rings, List<Ring> circles, List<Edge> open, ref double? plane)
        {
            if (!ancestors.Add(record.ObjectId)) throw Invalid("Cyclic nested block definition.");
            foreach (ObjectId id in record)
            {
                var entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || !entity.Visible || ConstructionLayer(entity)) continue;
                if (entity is BlockReference child)
                {
                    var def = (BlockTableRecord)tr.GetObject(child.BlockTableRecord, OpenMode.ForRead);
                    Collect(tr, def, map * child.BlockTransform, ancestors, rings, circles, open, ref plane);
                }
                else if (entity is Polyline pl)
                {
                    int n = pl.NumberOfVertices;
                    if (n < 2) continue;
                    double sign = Direction(pl.Normal, map);
                    var pts = new P[n];
                    for (int i = 0; i < n; i++) pts[i] = Map(pl.GetPoint3dAt(i), map, ref plane);
                    var edges = new List<Edge>();
                    for (int i = 0; i < (pl.Closed ? n : n - 1); i++)
                    {
                        if (Math.Abs(pl.GetStartWidthAt(i)) > Eps || Math.Abs(pl.GetEndWidthAt(i)) > Eps)
                            throw Invalid("A profile polyline has nonzero width; supply its true material boundaries.");
                        P a = pts[i], b = pts[(i + 1) % n];
                        if (P.Dist(a, b) > Eps) edges.Add(new Edge(a, b, pl.GetBulgeAt(i) * sign));
                    }
                    if (pl.Closed && edges.Count >= 2) rings.Add(new Ring(edges));
                    else open.AddRange(edges);
                }
                else if (entity is Circle circle)
                {
                    Direction(circle.Normal, map);
                    var center = Map(circle.Center, map, ref plane);
                    double radius = (circle.GetPointAtParameter(circle.StartParam).TransformBy(map) -
                                     circle.Center.TransformBy(map)).Length;
                    var dx = new P(radius, 0);
                    circles.Add(new Ring(new List<Edge> {
                        new Edge(center + dx, center - dx, 1), new Edge(center - dx, center + dx, 1) }));
                }
                else if (entity is Arc arc)
                {
                    double sign = Direction(arc.Normal, map);
                    P a = Map(arc.StartPoint, map, ref plane), b = Map(arc.EndPoint, map, ref plane);
                    open.Add(new Edge(a, b, Math.Tan(arc.TotalAngle / 4) * sign));
                }
                else if (entity is Line line)
                {
                    Direction(Vector3d.ZAxis, map);
                    P a = Map(line.StartPoint, map, ref plane), b = Map(line.EndPoint, map, ref plane);
                    if (P.Dist(a, b) > Eps) open.Add(new Edge(a, b, 0));
                }
                else if (entity is Curve && !(entity is Ray) && !(entity is Xline) || entity is Region || entity is Solid3d)
                    throw Invalid("Unsupported section curve " + entity.GetType().Name + "; supply planar line/arc contours.");
            }
            ancestors.Remove(record.ObjectId);
        }

        private static P Map(Point3d p, Matrix3d m, ref double? plane)
        {
            var q = p.TransformBy(m);
            if (plane.HasValue && Math.Abs(plane.Value - q.Z) > Eps)
                throw Invalid("The section has entities on different planes.");
            plane = q.Z;
            return new P(q.X, q.Y);
        }

        private static double Direction(Vector3d normal, Matrix3d m)
        {
            var basis = m * Matrix3d.PlaneToWorld(normal);
            Vector3d u = Vector3d.XAxis.TransformBy(basis), v = Vector3d.YAxis.TransformBy(basis);
            double l = u.Length;
            if (l <= Eps || Math.Abs(l - v.Length) > l * 1e-9 || Math.Abs(u.DotProduct(v)) > l * l * 1e-9 ||
                Math.Abs(u.Z) > l * 1e-9 || Math.Abs(v.Z) > l * 1e-9)
                throw Invalid("Nonplanar, sheared or nonuniformly scaled profile geometry.");
            return u.CrossProduct(v).Z > 0 ? 1 : -1;
        }

        private static void JoinCycles(List<Edge> input, List<Ring> rings)
        {
            // Separate drafting lines and closed contours by endpoint connectivity.
            // A component with a branch cannot describe one unambiguous profile loop.
            var edges = new List<Edge>();
            foreach (var e in input)
                if (!edges.Any(x => x.Same(e))) edges.Add(e);
            while (edges.Count > 0)
            {
                var chain = new List<Edge> { edges[edges.Count - 1] };
                edges.RemoveAt(edges.Count - 1);
                while (P.Dist(chain[0].A, chain[chain.Count - 1].B) > Eps)
                {
                    P end = chain[chain.Count - 1].B;
                    int next = edges.FindIndex(e => P.Dist(e.A, end) <= Eps || P.Dist(e.B, end) <= Eps);
                    if (next < 0) break;
                    Edge e = edges[next]; edges.RemoveAt(next);
                    chain.Add(P.Dist(e.A, end) <= Eps ? e : e.Reverse());
                }
                if (chain.Count > 1 && P.Dist(chain[0].A, chain[chain.Count - 1].B) <= Eps)
                    rings.Add(new Ring(chain));
                else if (chain.Count > 1 || chain[0].IsArc)
                    throw Invalid("An open or branched profile chain could not be closed.");
            }
        }

        private sealed class Edge
        {
            internal readonly P A, B, Center;
            internal readonly double Bulge, Radius, Sweep, Angle;
            internal bool IsArc => Bulge != 0;
            internal Edge(P a, P b, double bulge)
            {
                A = a; B = b; Bulge = bulge;
                if (bulge == 0) return;
                Center = (a + b) * 0.5 + (b - a).Perp * ((1 - bulge * bulge) / (4 * bulge));
                Radius = P.Dist(a, Center); Angle = Math.Atan2(a.Y - Center.Y, a.X - Center.X);
                Sweep = 4 * Math.Atan(bulge);
            }
            internal Edge Reverse() => new Edge(B, A, -Bulge);
            internal bool Same(Edge other) =>
                (P.Dist(A, other.A) < Eps && P.Dist(B, other.B) < Eps && Math.Abs(Bulge - other.Bulge) < 1e-9) ||
                (P.Dist(A, other.B) < Eps && P.Dist(B, other.A) < Eps && Math.Abs(Bulge + other.Bulge) < 1e-9);
            internal P At(double t)
            {
                if (!IsArc) return A + (B - A) * t;
                double f = Angle + Sweep * t;
                return Center + new P(Math.Cos(f), Math.Sin(f)) * Radius;
            }
            private bool Includes(double angle)
            {
                double a = (Sweep > 0 ? angle - Angle : Angle - angle) % (2 * Math.PI);
                if (a < 0) a += 2 * Math.PI;
                return a <= Math.Abs(Sweep) + 1e-12;
            }
            internal double Support(P origin, P direction)
            {
                double end = Math.Max((A - origin).Dot(direction), (B - origin).Dot(direction));
                if (!IsArc || !Includes(Math.Atan2(direction.Y, direction.X))) return end;
                return Math.Max(end, (Center - origin).Dot(direction) + Radius * direction.Len);
            }
            internal double Farthest(P origin)
            {
                double end = Math.Max(P.Dist(A, origin), P.Dist(B, origin));
                P v = Center - origin;
                return IsArc && Includes(Math.Atan2(v.Y, v.X)) ? Math.Max(end, v.Len + Radius) : end;
            }
            internal int Divisions(double sag)
            {
                if (!IsArc) return 1;
                double half = 2 * Math.Asin(Math.Sqrt(Math.Min(1, sag / (2 * Radius))));
                return Math.Max(1, (int)Math.Ceiling(Math.Abs(Sweep) / (2 * half)));
            }
        }

        private sealed class Ring
        {
            internal readonly List<Edge> Edges;
            internal Ring(List<Edge> edges) { Edges = edges; }
            internal bool Contains(P p)
            {
                int crossings = 0;
                foreach (var e in Edges)
                {
                    if (!e.IsArc)
                    {
                        if ((e.A.Y > p.Y) != (e.B.Y > p.Y) &&
                            e.A.X + (p.Y - e.A.Y) * (e.B.X - e.A.X) / (e.B.Y - e.A.Y) > p.X) crossings++;
                        continue;
                    }
                    // Split at each y extremum. A half-open ray crossing then handles
                    // tangent vertices and circular arcs with sweeps exceeding pi.
                    var cuts = new List<double> { 0, 1 };
                    for (int k = -4; k <= 4; k++)
                    {
                        double t = (Math.PI / 2 + k * Math.PI - e.Angle) / e.Sweep;
                        if (t > 0 && t < 1) cuts.Add(t);
                    }
                    cuts.Sort();
                    for (int i = 1; i < cuts.Count; i++)
                    {
                        double t0 = cuts[i - 1], t1 = cuts[i];
                        P a = t0 == 0 ? e.A : e.At(t0), b = t1 == 1 ? e.B : e.At(t1);
                        if ((a.Y > p.Y) == (b.Y > p.Y)) continue;
                        double dy = p.Y - e.Center.Y;
                        double dx = Math.Sqrt(Math.Max(0, (e.Radius - dy) * (e.Radius + dy)));
                        bool right = Math.Cos(e.Angle + e.Sweep * (t0 + t1) / 2) > 0;
                        if (e.Center.X + (right ? dx : -dx) > p.X) crossings++;
                    }
                }
                return (crossings & 1) != 0;
            }
            internal Polyline MakeCurve()
            {
                var p = new Polyline(Edges.Count);
                try
                {
                    for (int i = 0; i < Edges.Count; i++)
                    {
                        var e = Edges[i];
                        p.AddVertexAt(i, new Point2d(e.A.X, e.A.Y), e.Bulge, 0, 0);
                    }
                    p.Closed = true; return p;
                }
                catch { p.Dispose(); throw; }
            }
        }

        private void Measure(List<Ring> candidates)
        {
            var rings = new List<Ring>();
            foreach (var r in candidates)
            {
                var curve = r.MakeCurve();
                try
                {
                    if (loops.Any(other => Math.Abs(other.Length - curve.Length) < Eps &&
                        Math.Abs(other.Area - curve.Area) < Eps * Math.Max(1, curve.Length) &&
                        r.Edges.All(e => On(other, e.A) && On(other, e.At(0.5))))) continue;
                    foreach (var other in loops)
                    {
                        var hits = new Point3dCollection();
                        curve.IntersectWith(other, Intersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero);
                        if (hits.Count > 0) throw Invalid("Section outlines intersect or touch; check the selected block.");
                    }
                    rings.Add(r); loops.Add(curve); curve = null;
                }
                finally { curve?.Dispose(); }
            }
            // Compute relative to the section, so geometry far from its block origin
            // does not lose second-moment precision through a large cancellation.
            var origin = rings[0].Edges[0].A;
            var sum = new double[6];
            var exterior = new List<Edge>();
            int shells = 0;
            for (int i = 0; i < rings.Count; i++)
            {
                var r = rings[i];
                int depth = rings.Count(other => other != r && other.Contains(r.Edges[0].At(0.5)));
                if (depth == 0)
                {
                    shells++;
                    exterior.AddRange(r.Edges);
                    PerimeterOut += loops[i].Length;
                }
                if (depth > 1) throw Invalid("A disconnected material island was found inside a section void.");
                var values = new double[6];
                foreach (var e in r.Edges) Integrate(e, origin, values);
                if (Math.Abs(values[0]) < Eps * Eps) throw Invalid("A section boundary has zero enclosed area.");
                double sign = Math.Sign(values[0]) * (depth == 0 ? 1 : -1);
                for (int k = 0; k < sum.Length; k++) sum[k] += sign * values[k];
            }
            if (shells != 1) throw Invalid("The selected block contains multiple disconnected outside profiles.");
            Area = sum[0];
            if (!(Area > 0)) throw Invalid("The net material area is zero.");
            var delta = new P(sum[1] / Area, sum[2] / Area);
            var center = origin + delta;
            Centroid = new Point2d(center.X, center.Y);
            Ixx = sum[3] - Area * delta.Y * delta.Y;
            Iyy = sum[4] - Area * delta.X * delta.X;
            Ixy = sum[5] - Area * delta.X * delta.Y;
            double determinant = Ixx * Iyy - Ixy * Ixy;
            if (!(determinant > 0) || !(Ixx > 0) || !(Iyy > 0)) throw Invalid("Degenerate centroidal section inertia.");
            double Support(double x, double y) => exterior.Max(e => e.Support(center, new P(x, y)));
            double right = Support(1, 0), left = Support(-1, 0), top = Support(0, 1), bottom = Support(0, -1);
            Bounds = new Extents3d(new Point3d(center.X - left, center.Y - bottom, 0),
                new Point3d(center.X + right, center.Y + top, 0));
            // The catalog calls these W(sigma+) and W(sigma-). Positive Mx
            // puts the -Y face in tension; positive My puts the +X face in tension.
            WxPlus = Ixx / bottom; WxMinus = Ixx / top; WyPlus = Iyy / right; WyMinus = Iyy / left;
            IxRadius = Math.Sqrt(Ixx / Area); IyRadius = Math.Sqrt(Iyy / Area);
            // Intercepts for a compressive load with eccentricity along one axis.
            // The full inertia matrix rotates the stress gradient on asymmetric sections.
            KernXPlus = determinant / (Area * Support(-Ixx, Ixy));
            KernXMinus = determinant / (Area * Support(Ixx, -Ixy));
            KernYPlus = determinant / (Area * Support(Ixy, -Iyy));
            KernYMinus = determinant / (Area * Support(-Ixy, Iyy));
            Enclose(exterior, center);
        }

        private static bool On(Polyline curve, P p)
        {
            var pt = new Point3d(p.X, p.Y, 0);
            return curve.GetClosestPointTo(pt, false).DistanceTo(pt) < Eps;
        }

        private static readonly double[] Nodes = { .1834346424956498, .5255324099163290, .7966664774136267, .9602898564975363 };
        private static readonly double[] Weights = { .3626837833783620, .3137066458778873, .2223810344533745, .1012285362903763 };

        private static void Integrate(Edge edge, P origin, double[] m)
        {
            // Green integrals. Gauss-Legendre order 8 is exact on the straight
            // segments. Integrate each arc in pieces of at most pi/4 radians.
            int n = edge.IsArc ? (int)Math.Ceiling(Math.Abs(edge.Sweep) / (Math.PI / 4)) : 1;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < Nodes.Length; j++)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        double t = (i + (1 + side * Nodes[j]) / 2) / n, weight = Weights[j] / (2 * n);
                        P p, velocity;
                        if (edge.IsArc)
                        {
                            double angle = edge.Angle + t * edge.Sweep;
                            var u = new P(Math.Cos(angle), Math.Sin(angle));
                            p = edge.Center - origin + u * edge.Radius;
                            velocity = u.Perp * (edge.Radius * edge.Sweep);
                        }
                        else { velocity = edge.B - edge.A; p = (edge.A - origin) + velocity * t; }
                        double x = p.X, y = p.Y, dx = velocity.X * weight, dy = velocity.Y * weight;
                        m[0] += (x * dy - y * dx) / 2;
                        m[1] += x * x * dy / 2; m[2] -= y * y * dx / 2;
                        m[3] -= y * y * y * dx / 3; m[4] += x * x * x * dy / 3; m[5] += x * x * y * dy / 2;
                    }
        }

        private sealed class Disk
        {
            internal readonly P C;
            internal readonly double R, Lower;
            internal Disk(P a, P b)
            {
                C = (a + b) * 0.5; R = Lower = P.Dist(a, b) / 2;
            }
            private Disk(P center, double radius, double lower) { C = center; R = radius; Lower = lower; }
            internal bool Misses(P p) => P.Dist(C, p) > R + 1e-10 * Math.Max(1, R);
            internal static Disk Through(P a, P b, P c)
            {
                P u = b - a, v = c - a;
                double u2 = u.Dot(u), v2 = v.Dot(v), w2 = (b - c).Dot(b - c);
                double det = 2 * (u.X * v.Y - u.Y * v.X);
                if (Math.Abs(det) < 1e-14 * Math.Max(u2, Math.Max(v2, w2)))
                    return u2 >= v2 && u2 >= w2 ? new Disk(a, b) : v2 >= w2 ? new Disk(a, c) : new Disk(b, c);
                var center = a + new P((u2 * v.Y - v2 * u.Y) / det, (u.X * v2 - v.X * u2) / det);
                double r = P.Dist(center, a);
                // Minimum radius of this support triangle is a valid lower bound,
                // including an obtuse triangle whose circumcenter lies outside it.
                double longest = Math.Max(u2, Math.Max(v2, w2));
                double lower = 2 * longest >= u2 + v2 + w2 ? Math.Sqrt(longest) / 2 : r;
                return new Disk(center, r, lower);
            }
        }

        private void Enclose(List<Edge> exterior, P origin)
        {
            var pts = new List<P>();
            foreach (var e in exterior)
            {
                int n = e.Divisions(CircleTolerance / 4);
                for (int i = 0; i < n; i++) pts.Add((i == 0 ? e.A : e.At((double)i / n)) - origin);
            }
            var random = new Random(1209);
            for (int i = pts.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1); P temp = pts[i]; pts[i] = pts[j]; pts[j] = temp;
            }
            var disk = new Disk(pts[0], pts[0]);
            for (int i = 1; i < pts.Count; i++)
            {
                if (!disk.Misses(pts[i])) continue;
                disk = new Disk(pts[i], pts[i]);
                for (int j = 0; j < i; j++)
                {
                    if (!disk.Misses(pts[j])) continue;
                    disk = new Disk(pts[i], pts[j]);
                    for (int k = 0; k < j; k++)
                        if (disk.Misses(pts[k])) disk = Disk.Through(pts[i], pts[j], pts[k]);
                }
            }
            var center = origin + disk.C;
            CircleCenter = new Point2d(center.X, center.Y);
            // Maximum radial distance over each complete analytical arc or line.
            // Upper bound from the actual outline, lower bound from real outline points.
            CircleRadius = exterior.Max(e => e.Farthest(center));
            CircleErrorBound = Math.Max(0, CircleRadius - disk.Lower);
            if (CircleErrorBound > CircleTolerance)
                throw Invalid("The enclosing circle could not be verified within 0.001 mm.");
        }
    }
}
