"""UpperSnake.gdb (user, 2026-12-17): the Sand Creek branch to the Ucon gage gets a branch-head diversion node. JCT_DIV_13058508 becomes
DIV_SANDCR_UCON (Diversion, WraNodeSubtype 12 BranchDiversion, no station), same location; WRA_E_545 ends on it, WRA_E_545_POOL (remainder
to the pool) starts from it, and a new branch BRANCH_SANDCR_UCON (canal type) runs from it to GAGE_13053510 (the user removed the earlier
branch edge and Keeler's stub in Pro; Keeler stays unconnected for now).
    python scripts/edit_sand_ucon_branch_head.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
OLD, NEW = "JCT_DIV_13058508", "DIV_SANDCR_UCON"
with arcpy.da.SearchCursor(E, ["EdgeId", "FromNodeId", "ToNodeId"], f"FromNodeId = '{OLD}' OR ToNodeId = '{OLD}'") as c: edges = list(c)
print("edges at", OLD, edges)
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
with arcpy.da.SearchCursor(E, ef, "EdgeId = 'WRA_E_545'") as c: tmpl = dict(zip(ef, next(c)))
pos = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"], f"NodeId IN ('{OLD}', 'GAGE_13053510')") as c:
    for n, g in c: pos[n] = g.firstPoint
with arcpy.da.SearchCursor(E, ["EdgeId"], "ToNodeId = 'GAGE_13053510'") as c:
    if next(c, None): sys.exit("GAGE_13053510 already has an incoming edge")
branch = arcpy.Polyline(arcpy.Array([pos[OLD], pos["GAGE_13053510"]]), arcpy.Describe(N).spatialReference)
print(f"BRANCH_SANDCR_UCON {NEW} -> GAGE_13053510 {branch.length:.0f} m")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "NodeName", "NodeSubtype", "WraNodeSubtype", "StationOrGageId"], f"NodeId = '{OLD}'") as c:
        for r in c: c.updateRow([NEW, "Sand Creek branch to Ucon gage", 3, 12, None])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "FromNodeId", "ToNodeId"], f"FromNodeId = '{OLD}' OR ToNodeId = '{OLD}'") as c:
        for r in c:
            c.updateRow([r[0], NEW if r[1] == OLD else r[1], NEW if r[2] == OLD else r[2]])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**tmpl, "EdgeId": "BRANCH_SANDCR_UCON", "FromNodeId": NEW, "ToNodeId": "GAGE_13053510", "ReachSubtype": 3,
                      "ReachName": "Sand Creek branch to the Ucon gage"}.get(k) for k in ef] + [branch])
print("written")
