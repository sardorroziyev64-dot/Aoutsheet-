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
