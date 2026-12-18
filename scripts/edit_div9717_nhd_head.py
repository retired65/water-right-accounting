"""UpperSnake.gdb: move DIV_9717 (Twin Falls Main Canal head) to the NHD Twin Falls Main Canal head point (user request 2026-12-17)
and reshape its river edges: WRA_E_505_S2 (DIV_13086000 -> DIV_9717) along NHD Snake River line 1377, WRA_E_506 (DIV_9717 -> DIV_14336)
straight (NHD has no river line between them). The canal WRA_E_322 is retraced afterwards by trace_canals_nhd.py.
    python scripts/edit_div9717_nhd_head.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"
N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
sr = arcpy.Describe(N).spatialReference
with arcpy.da.SearchCursor(NHD, ["OBJECTID", "SHAPE@"], "OBJECTID IN (1377, 4920)", spatial_reference=sr) as c:
    g = dict(c)
head = g[4920].firstPoint
assert abs(g[1377].lastPoint.X - head.X) < 1 and abs(g[1377].lastPoint.Y - head.Y) < 1
pos = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@XY"], "NodeId IN ('DIV_9717','DIV_13086000','DIV_14336')") as c:
    for n, xy in c: pos[n] = arcpy.Point(*xy)
river_in = arcpy.Array([pos["DIV_13086000"]] + [v for part in g[1377] for v in part])
river_in.replace(river_in.count - 1, head)
e505 = arcpy.Polyline(river_in, sr); e506 = arcpy.Polyline(arcpy.Array([head, pos["DIV_14336"]]), sr)
print(f"DIV_9717 {pos['DIV_9717'].X:.0f},{pos['DIV_9717'].Y:.0f} -> {head.X:.1f},{head.Y:.1f}; WRA_E_505_S2 {e505.length:.0f} m; WRA_E_506 {e506.length:.0f} m")
if "--write" not in sys.argv: sys.exit("dry run")
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "SHAPE@XY"], "NodeId = 'DIV_9717'") as c:
        for r in c: c.updateRow([r[0], (head.X, head.Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "SHAPE@"], "EdgeId IN ('WRA_E_505_S2','WRA_E_506')") as c:
        for r in c: c.updateRow([r[0], e505 if r[0] == "WRA_E_505_S2" else e506])
print("written")
