# Task: make ASSHEET dimension new profiles in the J0010 style (user request, 2026-12-11)

The user compared two sheets of similar J profiles:
- the finished **J0010 sheet**: `D:\claude\US Partition Systems\11. OPC.67.J0010 (OP670054)\OPC.67.J0010 (OP670054).dwg`. Never save or modify it; work on a copy.
- the **J0004 sheet that ASSHEET 0.6.0 drew**.

They chose: "J0010 sheet, match its style". ASSHEET must dimension every new profile the way J0010 is dimensioned.

## J0010 style, as seen in the user's screenshot
- **Horizontal sizes:** chained or baseline from datum features, stacked under the profile (18.161, 20.447±0.1, 21.717±0.2, 27.813±0.2, 23.496±0.2), plus small chain sizes 1.778, 3.048, 2.54, 3.874 and 3.175.
- **Tolerances:** functional sizes have red ± text (for example 8.89±0.1 and 15.367±0.2). Reference and small sizes are plain white.
- **GD&T:** datum A (a green triangle on the base), parallelism `// 0.1 A` and profile `⌓ 0.1 A` frames.
- **Gaps and small features** are dimensioned separately: 0.254, 0.381, 0.635, 0.705, 1.143, 1.397, 1.524, 1.651, 2.794.
- **Radii** are written individually, as R0.508, R2.54, R3.429, R4.191 and R7.62, with no "nX" when they're different. The "37X R0.254" dimension is not used.

## Problems in ASSHEET 0.6.0 (J0004 test)
- There are no tolerances on new profiles.
- 80.5116 has 4 decimals.
- "37X R0.254" is drawn as a dimension, and there are no R0.254 corner circles.
- The bottom-right of the main view is crowded.
- The 4:1 Detail A has one dimension and no marker. J profiles need the assembly "Detail A M 1:1" instead.
- The inch/mm scale legend is cramped.

## Code
- Location: `D:\claude\Autsheet` (version 0.6.0, merged).
- Dimensioning code: `src\Autsheet\Cad\ProfileDimensions.cs`, `ArchiveDimensions.cs` (the CP009 archive copy) and `ProfileFeatures.cs`.
- Install: `deploy\install.ps1`, with AutoCAD closed.
