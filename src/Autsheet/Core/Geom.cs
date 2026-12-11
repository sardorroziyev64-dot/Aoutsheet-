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
