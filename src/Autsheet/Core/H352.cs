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
            if (!(mm > 0)) return -1;
            double inch = Math.Round(mm / 25.4, 3, MidpointRounding.ToEven);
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

        /// <summary>Specified radii: ±1/64 in from .016 to .187 in, ±10% thereafter; smaller radii have no tabulated numerical band.</summary>
        public static double Radius(double mm)
        {
            if (double.IsNaN(mm) || double.IsInfinity(mm) || mm / 25.4 < .0155) return double.NaN;
            double inch = Math.Round(mm / 25.4, 3, MidpointRounding.ToEven);
            return inch <= 0.187 + 1e-9 ? Mm(1.0 / 64) : Math.Ceiling(mm * 0.10 * 100 - 1e-9) / 100.0;
        }
    }
}
