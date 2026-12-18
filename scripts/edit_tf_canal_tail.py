"""UpperSnake.gdb: reconnect the Twin Falls canal below its gage, DIV_13087500 -> sink WRA_14805, traced along the NHD "Twin Falls Main
Canal" flowlines (user request 2026-12-17; the old straight river-typed WRA_E_323 was deleted in Pro). Canal type (ReachSubtype 3).
    python scripts/edit_tf_canal_tail.py          dry run
    python scripts/edit_tf_canal_tail.py --write  writes (Pro closed, after a backup)"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"
N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
WRITE = "--write" in sys.argv
sr = arcpy.Describe(N).spatialReference
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pts = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"], "NodeId IN ('DIV_13087500','WRA_14805')") as c:
    for n, g in c: pts[n] = g
with arcpy.da.SearchCursor(E, ["EdgeId"], "FromNodeId = 'DIV_13087500' OR ToNodeId = 'WRA_14805'") as c:
    if next(c, None): sys.exit("an edge from DIV_13087500 or into WRA_14805 already exists")
# the NHD Twin Falls Main Canal lines, chained from DIV_13087500 downstream to the sink
lines = {}
with arcpy.da.SearchCursor(NHD, ["OBJECTID", "SHAPE@"], "gnis_name = 'Twin Falls Main Canal'", spatial_reference=sr) as c:
    for oid, g in c: lines[oid] = g
start = min(lines, key=lambda k: lines[k].distanceTo(pts["DIV_13087500"]))
end = min(lines, key=lambda k: lines[k].distanceTo(pts["WRA_14805"]))
chain, cur = [start], start
while cur != end:
    tail = lines[cur].lastPoint
    nxt = [k for k in lines if k not in chain and abs(lines[k].firstPoint.X - tail.X) < 1 and abs(lines[k].firstPoint.Y - tail.Y) < 1]
    if not nxt: sys.exit(f"NHD chain broken after {cur}")
    chain.append(nxt[0]); cur = nxt[0]
parts = []
for k in chain:
    g = lines[k]
    a = g.queryPointAndDistance(pts["DIV_13087500"])[1] if k == start else 0.0
    b = g.queryPointAndDistance(pts["WRA_14805"])[1] if k == end else g.length
    parts.append(g.segmentAlongLine(a, b))
arr = arcpy.Array()
for p in parts:
    for part in p:
        for v in part:
            if arr.count == 0 or abs(arr[arr.count - 1].X - v.X) > 0.01 or abs(arr[arr.count - 1].Y - v.Y) > 0.01: arr.add(v)
# snap the ends exactly onto the nodes
arr.replace(0, pts["DIV_13087500"].firstPoint); arr.replace(arr.count - 1, pts["WRA_14805"].firstPoint)
geom = arcpy.Polyline(arr, sr)
print(f"NHD lines {chain}; traced {geom.length:.0f} m, {arr.count} vertices (straight line was {pts['DIV_13087500'].distanceTo(pts['WRA_14805']):.0f} m)")
if not WRITE: sys.exit("dry run: nothing written")
with arcpy.da.SearchCursor(E, ef, "EdgeId = 'WRA_E_322_J13087505'") as c: tmpl = dict(zip(ef, next(c)))
with arcpy.da.Editor(GDB):
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**tmpl, "EdgeId": "WRA_E_323", "FromNodeId": "DIV_13087500", "ToNodeId": "WRA_14805", "ReachSubtype": 3,
                      "ReachName": "Twin Falls Main Canal"}.get(k) for k in ef] + [geom])
print("written WRA_E_323")
