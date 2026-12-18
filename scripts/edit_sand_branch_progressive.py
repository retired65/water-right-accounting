"""UpperSnake.gdb (user, 2026-12-17): the Sand Creek branch (DIV_SANDCR_UCON -> lower Sand Creek -> Reservation canal) without the Ucon gage.
  - GAGE_13053510 deleted (no records; the branch head's computed flow is the same number)
  - Progressive Sand Creek DIV_13058510 moved to its IDWR GPS POD at the pool, first diversion on the branch:
      BRANCH_SANDCR_UCON  DIV_SANDCR_UCON -> DIV_13058510
      WRA_E_549           DIV_13058510 -> DIV_13058515 Idaho Canal (NHD Sand Creek)
      WRA_E_550           DIV_13058515 -> DIV_14903 Reservation (NHD Sand Creek, both pieces)
    all canal type (3): lower Sand Creek is the branch. WRA_E_550B (35 km straight line) deleted.
    python scripts/edit_sand_branch_progressive.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
sr = arcpy.Describe(N).spatialReference
PROG_POD = arcpy.Point(2670024.8, 1376960.0)
pos = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"]) as c:
    for n, g in c: pos[n] = g.firstPoint
if "GAGE_13053510" not in pos: sys.exit("already edited")
L = {}
with arcpy.da.SearchCursor(NHD, ["OBJECTID", "SHAPE@"], "gnis_name = 'Sand Creek'", spatial_reference=sr) as c:
    for o, g in c: L[o] = g
chain, cur = [4037], 4037
while True:
    t = L[cur].lastPoint
    nxt = [o for o in L if o not in chain and abs(L[o].firstPoint.X - t.X) < 40 and abs(L[o].firstPoint.Y - t.Y) < 40]
    if not nxt: break
    chain.append(nxt[0]); cur = nxt[0]
sand = arcpy.Polyline(arcpy.Array([v for o in chain for part in L[o] for v in part]), sr)
M = lambda p: sand.queryPointAndDistance(arcpy.PointGeometry(p, sr))[1]
def seg(a, b):
    s = sand.segmentAlongLine(M(a), M(b))
    return arcpy.Polyline(arcpy.Array([a] + [v for part in s for v in part] + [b]), sr)
g_branch = arcpy.Polyline(arcpy.Array([pos["DIV_SANDCR_UCON"], PROG_POD]), sr)
g549, g550 = seg(PROG_POD, pos["DIV_13058515"]), seg(pos["DIV_13058515"], pos["DIV_14903"])
print(f"BRANCH_SANDCR_UCON {g_branch.length:.0f} m; WRA_E_549 {g549.length:,.0f} m; WRA_E_550 {g550.length:,.0f} m; DIV_13058510 moves "
      f"{arcpy.PointGeometry(pos['DIV_13058510'], sr).distanceTo(arcpy.PointGeometry(PROG_POD, sr)):,.0f} m")
if "--write" not in sys.argv: sys.exit(0)
new = {"BRANCH_SANDCR_UCON": ("DIV_SANDCR_UCON", "DIV_13058510", g_branch), "WRA_E_549": ("DIV_13058510", "DIV_13058515", g549),
       "WRA_E_550": ("DIV_13058515", "DIV_14903", g550)}
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "SHAPE@XY"], "NodeId IN ('GAGE_13053510','DIV_13058510')") as c:
        for r in c:
            if r[0] == "GAGE_13053510": c.deleteRow()
            else: c.updateRow([r[0], (PROG_POD.X, PROG_POD.Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "ReachName", "SHAPE@"],
                               "EdgeId IN ('BRANCH_SANDCR_UCON','WRA_E_549','WRA_E_550','WRA_E_550B')") as c:
        for r in c:
            if r[0] == "WRA_E_550B": c.deleteRow()
            else: a, b, g = new[r[0]]; c.updateRow([r[0], a, b, 3, "Sand Creek branch (to the Reservation canal)", g])
print("written")
