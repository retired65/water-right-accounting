"""UpperSnake.gdb (user, 2026-12-18): at the Drop the Reservation Canal and its spill lines were drawn through DIV_14903 on top of Sand Creek.
Shapes only (connections unchanged):
  WRA_E_538 Reservation Canal DIV_15221 -> WRA_14904: along NHD Reservation Canal when it passes both nodes (within 40 m), else straight
  WRA_E_541 canal spill DIV_15221 -> WRA_15222 and WRA_E_561 Sand Creek spill DIV_14903 -> WRA_14904: straight lines
  WRA_E_551 Sand Creek DIV_14903 -> WRA_15222: unchanged
    python scripts/edit_drop_lines.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
sr = arcpy.Describe(N).spatialReference
P = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"], "NodeId IN ('DIV_15221','DIV_14903','WRA_14904','WRA_15222')") as c:
    for n, s in c: P[n] = s
line = lambda a, b: arcpy.Polyline(arcpy.Array([P[a].firstPoint, P[b].firstPoint]), sr)
canal = line("DIV_15221", "WRA_14904"); how = "straight"
best = None
with arcpy.da.SearchCursor(GDB + "/NHDFlowline_UpperSnake", ["OBJECTID", "SHAPE@"], "gnis_name = 'Reservation Canal'", spatial_reference=sr) as c:
    for o, s in c:
        da, db = s.distanceTo(P["DIV_15221"]), s.distanceTo(P["WRA_14904"])
        if da < 40 and db < 40 and (best is None or da + db < best[0]): best = (da + db, o, s)
if best:
    s = best[2]; ma, mb = s.queryPointAndDistance(P["DIV_15221"])[1], s.queryPointAndDistance(P["WRA_14904"])[1]
    if mb > ma:
        seg = s.segmentAlongLine(ma, mb)
        canal = arcpy.Polyline(arcpy.Array([P["DIV_15221"].firstPoint] + [v for part in seg for v in part] + [P["WRA_14904"].firstPoint]), sr); how = f"NHD line {best[1]}"
NEW = {"WRA_E_538": canal, "WRA_E_541": line("DIV_15221", "WRA_15222"), "WRA_E_561": line("DIV_14903", "WRA_14904")}
for e, g in NEW.items():
    print(f"  {e}: {g.length:.0f} m, passes DIV_14903 at {g.distanceTo(P['DIV_14903']):.0f} m" + (f" ({how})" if e == "WRA_E_538" else ""))
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "SHAPE@"], f"EdgeId IN {tuple(NEW)}") as c:
        for r in c: c.updateRow([r[0], NEW[r[0]]])
print("written")
