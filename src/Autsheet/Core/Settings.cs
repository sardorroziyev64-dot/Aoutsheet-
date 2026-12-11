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
