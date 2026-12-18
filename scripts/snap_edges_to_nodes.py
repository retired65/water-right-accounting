"""Reconnect edges to moved nodes: every AccountingReaches edge's first/last vertex is moved onto its FromNodeId/ToNodeId node's
location (only ends that are off by more than TOL_M). Interior vertices are kept, so a traced edge keeps its shape.
Use after moving nodes in Pro without map topology. Run with Pro closed, or from Pro's Python window with no edit session open.
    python scripts/snap_edges_to_nodes.py <gdb> [basin_id] [--write]      (dry run lists the ends it would move)"""
import sys, arcpy
args = [a for a in sys.argv[1:] if not a.startswith("--")]
gdb = args[0]; basin = args[1] if len(args) > 1 else None
WRITE, TOL_M, MAX_M = "--write" in sys.argv, 0.5, 1000.0   # ends farther than MAX_M are a wrong node ID, not a moved node: listed only
N, E = gdb + "/AccountingNodes", gdb + "/AccountingReaches"
where = f"BasinId = '{basin}'" if basin else None
pos = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@XY"], where) as c:
    for n, xy in c: pos[n] = xy
fixes = []
with arcpy.da.SearchCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "SHAPE@"], where) as c:
    for e, a, b, g in c:
        if g is None: continue
        f, l = g.firstPoint, g.lastPoint
        da = ((f.X - pos[a][0]) ** 2 + (f.Y - pos[a][1]) ** 2) ** .5 if a in pos else 0
        db = ((l.X - pos[b][0]) ** 2 + (l.Y - pos[b][1]) ** 2) ** .5 if b in pos else 0
        if da > MAX_M or db > MAX_M: print(f"CHECK BY HAND {e}: start {da:.0f} m from {a}, end {db:.0f} m from {b} (wrong node ID?)"); continue
        if da > TOL_M or db > TOL_M: fixes.append((e, a, round(da, 1), b, round(db, 1)))
for x in fixes: print(f"{x[0]}: start off {x[2]} m from {x[1]}, end off {x[4]} m from {x[3]}")
print(f"{len(fixes)} edges to reconnect")
if not WRITE or not fixes: sys.exit(0)
ids = {x[0] for x in fixes}
with arcpy.da.Editor(gdb):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "SHAPE@"], where) as c:
        for e, a, b, g in c:
            if e not in ids: continue
            parts = []
            for part in g:
                arr = arcpy.Array([arcpy.Point(p.X, p.Y) for p in part])
                parts.append(arr)
            if a in pos: parts[0].replace(0, arcpy.Point(*pos[a]))
            if b in pos: parts[-1].replace(parts[-1].count - 1, arcpy.Point(*pos[b]))
            c.updateRow([e, a, b, arcpy.Polyline(arcpy.Array(parts), g.spatialReference)])
print("written")
