# Autsheet 0.8.2

AutoCAD plug-in that checks and cleans OPC.67 profile drawing sheets in the archive house style
(aligned text, S-Skal-5 on layer Dimensions, sheet drawn 1:1 in paper mm in Model space).
Separate from Jarvis. Builds for AutoCAD 2021-2024 (net48) and 2025-2026 (net8.0-windows).

## Commands
| Command | What it does |
|---|---|
| `ASSHEET` | Select an OPC.67 profile to build and dimension an editable A3 sheet. ASFIX runs on it automatically. |
| `ASCHECK` | Reports problems. Changes nothing. |
| `ASFIX` | Fixes what it can and lists the rest in the report (no marks are drawn). One `UNDO` reverts it. |
| `AS` | Shortcut for `ASFIX`. |
| `ASCLEAR` | Deletes red flag circles left by versions before 0.4.0. |
| `ASMATE` | In an assembly drawing: pick a profile block, lists the profiles touching it (for the Detail A M 1:1 view). |

Reports: `<drawing name>-Autsheet.txt` (ASCHECK/ASFIX) and, for a new sheet, `<drawing name>-ASSHEET.txt` (datums placed, sizes left for review) next to the drawing. New sheets are in `%TEMP%\Autsheet` until you SAVEAS.

## Build a profile sheet

1. Open the profile catalogue or assembly and run `ASSHEET`. Select a profile block insert.
2. Press Enter for the suggested main scale, or enter another scale that fits. CP009 defaults to its archived 4:1 main view and A0001 to 6:1. Other profiles start at 2:1 when space permits. The solid silhouette is 1:1.
3. For CP009, select **Archive** to include its original 1:1 installed section and six dimensions. **Current** or **File** uses the parts in a selected assembly. **Skip** leaves this space free. An SR base supports an optional 4:1 feature window.
4. Enter a designer name if desired. Autsheet adds native dimensions to the main view. For the matching CP009 contour at 4:1 the archive supplies eleven linear dimensions, one hook angle, seven radius callouts, the datums and the three geometric controls. At other scales and on other profiles, Autsheet measures the section geometry for nominal sizes. It groups repeated radii, measures gaps and material thickness separately, and lists feature witnesses that still need manual placement when a view is crowded.
5. Then the J0010-style rows make the section complete (ASME Y14.5: every feature located): heights of every flat and corner level from datum A (the base), widths between mirrored faces of a symmetric section (positions from the left edge when it is not symmetric), and the angle of each slanted face ("nX" when several share it). Rounded corners are located at their virtual sharp. These sizes take the outer tracks; any that do not fit are listed in `-ASSHEET.txt`. Where a height or width also equals a chain of other sizes, ASFIX shows one of them as reference.
6. On a new profile (not CP009), Autsheet adds datum A on the longest flat base face and a parallelism control `// 0.1 A` on the longest flat top face, each only where it finds a clear place. Check the 0.1 value. J0010's profile control is not added, because with ± sizes it would control the same surfaces twice (ASME Y14.5).
7. ASFIX then runs by itself. Run `ASCHECK` to review the sheet or `AS` to apply the cleanup rules again, then use `SAVEAS` or `PLOT`.

Select the off-sheet profile and open AutoCAD **Properties** to see the catalogue attributes. Autsheet copies the native block, hatch, outline, and attribute references. The insert and its separate property summary use the source insert layer (AL-Profile for CP009). Attribute references keep their source layer and visibility. The summary sits 8 mm to the left of the reference circle, measured from the laid-out text. Stored catalogue values take precedence in the summary. Additional section properties come from the measured outline and openings.

The sheet title uses the project's 6063-T6 grade when the catalogue material is generic aluminum. The copied block retains the catalogue's original material value. CP009 tolerances and datum controls come from its matched archive sheet. Geometric detection alone produces nominal dimensions. The existing ANSI comparison report uses the house rounding to 0.01 mm.

## Checks (user's settings, agreed 2026-12-10)
- Crossing dimension strokes and collinear overlaps between different dimensions are reported by `ASCHECK`. The check allows endpoint contacts.
- Text clearance: dimension/annotation text must not touch, and stay at least 1 mm from, lines and other text (dimension lines, outlines, GD&T frames, datum symbols, blocks; AutoCAD centre marks are ignored because radius text sits on their lines in the archive sheets). ASFIX tries moving dimension text 2-8 mm (radius text up to 15 mm outward along its leader), in up to 3 passes; a move is kept only if the text is clear and its lines cross the outline no more than before.
- All other text (title block, notes, fields, text inside blocks): must not run into lines or other text. ASFIX narrows an overflowing single-line text (width factor down to 0.6) or lowers a multi-line text (to 75 % height), otherwise moves it; text inside blocks is reported only. Hatch outlines (e.g. the filled 1:1 profile) count as lines. A dimension's own lines must not run through its text.
- Repeated radii: the same radius dimensioned more than once in a view becomes one "nX R...". ASFIX keeps the copy whose leader stays outside the profile (if its longer "nX" text cannot be cleared, the next copy is tried) and erases the rest.
- Duplicate sizes: two linear dimensions in the same view measuring the same two levels. ASFIX keeps the toleranced one.
- Dimension format (ASME Y14.5): extension lines must run from the feature to past the dimension line (no fixed-length stubs), at most 3 decimals, a point as decimal separator. ASFIX corrects them. Typed values with a space or comma inside a number (e.g. "(0 253)") are reported for retyping.
- Mirrored slanted features (left and right legs of a symmetric profile) get one "nX" callout instead of "2X" on each side.
- Closed dimension loops (ASME Y14.5 over-dimensioning): a size that equals a chain of other sizes in the same direction. ASFIX shows one of them as reference in parentheses without tolerance: an untoleranced chain size if the overall size is toleranced, otherwise the overall size.
- The template's legend "Dimensions for reference - *" is rewritten as "Reference dimensions - ( )" to match the parentheses ASME uses.
- Assembly detail (1:1, also dimensions inside a Detail A block): sizes repeating a toleranced or 1 mm-and-over main-view size must be reference `*` without tolerance. ASFIX changes them.
- R0.254 markers: every unspecified-radius corner in the main view has a circle of the same radius on layer Lines; no stray small circles. ASFIX adds/erases.
- Radius leaders must point toward the arc centre (reported only).
- Tolerances listed against ANSI H35.2-2024 Table 11.2 (columns 2 and 4, circumscribing circle under 10 in) and Table 11.13 (radii), mm rounded up to 0.01. Information only.

## Build and install

For the compiled release, extract the **Autsheet.bundle** folder from a release zip (the newest in `release/` is `Autsheet-0.6.0.zip`; build 0.8.2 from source) into `%APPDATA%\Autodesk\ApplicationPlugins`. Start or restart AutoCAD and run `ASSHEET`.

To update from this repository without building, close AutoCAD and double-click `update-autsheet.bat` (it pulls the latest version and installs the DLLs in `dist\`).

For a source build, run the following commands from the source folder.
```
powershell -ExecutionPolicy Bypass -File deploy\build.ps1
powershell -ExecutionPolicy Bypass -File deploy\install.ps1
```
Restart AutoCAD to load the installed version.
