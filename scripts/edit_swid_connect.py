"""UpperSnake.gdb: connect SWID pumps (DIV_13085350, south shore of Milner Lake, placed by the user) to the river (user request 2026-12-17).
JCT_DIV_13085350 moves from below the Milner Lake node to WRA_E_506 just below the Twin Falls head DIV_9717 (the river point nearest
SWID); WRA_E_506 is split there; STUB_DIV_13085350 (canal) runs to SWID. Below the lake, WRA_E_508 + WRA_E_508_J13085350 rejoin as WRA_E_508.
    python scripts/edit_swid_connect.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
sr = arcpy.Describe(N).spatialReference
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
def edge(eid):
    with arcpy.da.SearchCursor(E, ef + ["SHAPE@"], f"EdgeId = '{eid}'") as c:
        r = next(c, None)
    return (dict(zip(ef, r[:-1])), r[-1]) if r else (None, None)
with arcpy.da.SearchCursor(N, ["SHAPE@"], "NodeId = 'DIV_13085350'") as c: sw = next(c)[0]
a506, g506 = edge("WRA_E_506"); a508, g508 = edge("WRA_E_508"); a508j, g508j = edge("WRA_E_508_J13085350"); ast, gst = edge("STUB_DIV_13087505")
if edge("STUB_DIV_13085350")[0]: sys.exit("STUB_DIV_13085350 exists")
_, m, d, _ = g506.queryPointAndDistance(sw)
m = max(m, 10.0)                      # at least 10 m below DIV_9717 so the turnout is its own point
jp = g506.positionAlongLine(m).firstPoint
up, dn = g506.segmentAlongLine(0, m), g506.segmentAlongLine(m, g506.length)
merged = arcpy.Polyline(arcpy.Array([v for g in (g508, g508j) for part in g for v in part]), sr)
stub = arcpy.Polyline(arcpy.Array([jp, sw.firstPoint]), sr)
print(f"turnout {jp.X:.0f},{jp.Y:.0f} ({m:.0f} m below DIV_9717); stub {stub.length:.0f} m; WRA_E_508 rejoined {merged.length:.0f} m")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "SHAPE@XY"], "NodeId = 'JCT_DIV_13085350'") as c:
        for r in c: c.updateRow([r[0], (jp.X, jp.Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "SHAPE@"], "EdgeId IN ('WRA_E_506','WRA_E_508','WRA_E_508_J13085350')") as c:
        for r in c:
            if r[0] == "WRA_E_506": c.updateRow([r[0], "JCT_DIV_13085350", up])
            elif r[0] == "WRA_E_508": c.updateRow([r[0], "GAGE_13087995", merged])
            else: c.deleteRow()
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**a506, "EdgeId": "WRA_E_506_J13085350", "FromNodeId": "JCT_DIV_13085350", "ToNodeId": "DIV_14336"}.get(k) for k in ef] + [dn])
        c.insertRow([{**ast, "EdgeId": "STUB_DIV_13085350", "FromNodeId": "JCT_DIV_13085350", "ToNodeId": "DIV_13085350", "ReachSubtype": 3, "ReachName": "Swid Pumps (from Milner Lake)"}.get(k) for k in ef] + [stub])
print("written")
