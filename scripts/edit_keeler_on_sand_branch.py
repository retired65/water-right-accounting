"""UpperSnake.gdb (user, 2026-12-17): Keeler (DIV_13058508) on the lower Sand Creek branch: turnout JCT_DIV_13058508 on WRA_E_549 (Progressive
Sand Creek -> Idaho Canal) at the point nearest Keeler, WRA_E_549 split there (lower part WRA_E_549_J13058508), stub STUB_DIV_13058508 (canal).
    python scripts/edit_keeler_on_sand_branch.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
sr = arcpy.Describe(N).spatialReference
nf = [f.name for f in arcpy.ListFields(N) if f.name not in ("OBJECTID", "Shape")]
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pos, nat, eat, geo = {}, {}, {}, {}
with arcpy.da.SearchCursor(N, nf + ["SHAPE@"]) as c:
    for r in c: pos[r[0]] = r[-1]; nat[r[0]] = dict(zip(nf, r[:-1]))
with arcpy.da.SearchCursor(E, ef + ["SHAPE@"]) as c:
    for r in c: eat[r[0]] = dict(zip(ef, r[:-1])); geo[r[0]] = r[-1]
if "JCT_DIV_13058508" in pos: sys.exit("already edited")
g = geo["WRA_E_549"]; _, m, d, _ = g.queryPointAndDistance(pos["DIV_13058508"]); m = max(m, 5.0)
jp = g.positionAlongLine(m).firstPoint
up, dn = g.segmentAlongLine(0, m), g.segmentAlongLine(m, g.length)
stub = arcpy.Polyline(arcpy.Array([jp, pos["DIV_13058508"].firstPoint]), sr)
print(f"turnout on WRA_E_549 at {m:.0f} m (of {g.length:,.0f}); stub {stub.length:.0f} m")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.InsertCursor(N, nf + ["SHAPE@XY"]) as c:
        c.insertRow([{**nat["JCT_DIV_13087505"], "NodeId": "JCT_DIV_13058508", "NodeName": "Keeler Turnout (Sand Creek branch)"}.get(k) for k in nf] + [(jp.X, jp.Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "SHAPE@"], "EdgeId = 'WRA_E_549'") as c:
        for r in c: c.updateRow([r[0], "JCT_DIV_13058508", up])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**eat["WRA_E_549"], "EdgeId": "WRA_E_549_J13058508", "FromNodeId": "JCT_DIV_13058508", "ToNodeId": "DIV_13058515"}.get(k) for k in ef] + [dn])
        c.insertRow([{**eat["WRA_E_549"], "EdgeId": "STUB_DIV_13058508", "FromNodeId": "JCT_DIV_13058508", "ToNodeId": "DIV_13058508", "ReachName": "Keeler (Sand Creek branch)"}.get(k) for k in ef] + [stub])
print("written")
