"""UpperSnake.gdb: the Snake through Milner Lake as one straight line from DIV_13085800 (P A Lateral) to the Milner Lake node
RES_13087900, with the pool's headgates as stubs from junctions on it (user request 2026-12-17): Milner-Gooding DIV_14335, Milner Low
Lift DIV_13086000, Twin Falls DIV_9717, SWID DIV_13085350, North Side DIV_14336. Each junction is the head's perpendicular foot on the line
(kept at least MIN_GAP_M from the line's ends and from each other). The head nodes stay where they are; their canals are not touched.
Replaced river edges: WRA_E_504_S11 (reshaped to the first junction), WRA_E_505, WRA_E_505_S2, WRA_E_506, WRA_E_506_J13085350, WRA_E_507.
    python scripts/edit_milner_pool_straight.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
sr = arcpy.Describe(N).spatialReference
MIN_GAP_M = 15.0
HEADS = ["DIV_14335", "DIV_13086000", "DIV_9717", "DIV_13085350", "DIV_14336"]
OLD_RIVER = ["WRA_E_505", "WRA_E_505_S2", "WRA_E_506", "WRA_E_506_J13085350", "WRA_E_507"]
nf = [f.name for f in arcpy.ListFields(N) if f.name not in ("OBJECTID", "Shape")]
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pos, nattr = {}, {}
with arcpy.da.SearchCursor(N, nf + ["SHAPE@"]) as c:
    for r in c: pos[r[0]] = r[-1].firstPoint; nattr[r[0]] = dict(zip(nf, r[:-1]))
eattr = {}
with arcpy.da.SearchCursor(E, ef) as c:
    for r in c: eattr[r[0]] = dict(zip(ef, r))
A, B = pos["DIV_13085800"], pos["RES_13087900"]
line = arcpy.Polyline(arcpy.Array([A, B]), sr)
L = line.length
feet = []
for h in HEADS:
    _, m, d, _ = line.queryPointAndDistance(arcpy.PointGeometry(pos[h], sr))
    feet.append([m, h, d])
feet.sort()
# keep junctions apart and off the ends, preserving their order along the line (heads past the lake node bunch up just above it)
for i in range(len(feet) - 1, -1, -1):
    hi = L - MIN_GAP_M if i == len(feet) - 1 else feet[i + 1][0] - MIN_GAP_M
    feet[i][0] = min(max(feet[i][0], MIN_GAP_M), hi)
for m, h, d in feet: print(f"JCT_{h:16} {m:7.0f} m along ({L:.0f} m line); stub {d:5.0f} m to the head")
if "--write" not in sys.argv: sys.exit(0)
jct = {h: line.positionAlongLine(m).firstPoint for m, h, _ in feet}
tmpl_j = nattr["JCT_DIV_13087505"]; tmpl_river = eattr["WRA_E_505"]; tmpl_stub = eattr["STUB_DIV_13087505"]
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId"], "EdgeId IN (" + ",".join(f"'{e}'" for e in OLD_RIVER) + ")") as c:
        for r in c: c.deleteRow()
    with arcpy.da.UpdateCursor(N, ["NodeId", "SHAPE@XY"], "NodeId = 'JCT_DIV_13085350'") as c:
        for r in c: c.updateRow([r[0], (jct["DIV_13085350"].X, jct["DIV_13085350"].Y)])
    with arcpy.da.InsertCursor(N, nf + ["SHAPE@XY"]) as c:
        for h in HEADS:
            if h == "DIV_13085350": continue
            c.insertRow([{**tmpl_j, "NodeId": f"JCT_{h}", "NodeName": f"{nattr[h]['NodeName']} Turnout (Milner Lake)"}.get(k) for k in nf] + [(jct[h].X, jct[h].Y)])
    order = [h for _, h, _ in feet]
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "SHAPE@"], "EdgeId IN ('WRA_E_504_S11','STUB_DIV_13085350')") as c:
        for r in c:
            if r[0] == "WRA_E_504_S11": c.updateRow([r[0], f"JCT_{order[0]}", arcpy.Polyline(arcpy.Array([A, jct[order[0]]]), sr)])
            else: c.updateRow([r[0], r[1], arcpy.Polyline(arcpy.Array([jct["DIV_13085350"], pos["DIV_13085350"]]), sr)])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        seq = order + ["RES"]
        for i, h in enumerate(order):
            to = "RES_13087900" if i == len(order) - 1 else f"JCT_{order[i + 1]}"
            to_pt = B if i == len(order) - 1 else jct[order[i + 1]]
            c.insertRow([{**tmpl_river, "EdgeId": f"WRA_MILNER_POOL_{i + 1}", "FromNodeId": f"JCT_{h}", "ToNodeId": to, "ReachName": "Snake River (Milner Lake)"}.get(k) for k in ef]
                        + [arcpy.Polyline(arcpy.Array([jct[h], to_pt]), sr)])
            if h != "DIV_13085350":
                c.insertRow([{**tmpl_stub, "EdgeId": f"STUB_{h}", "FromNodeId": f"JCT_{h}", "ToNodeId": h, "ReachSubtype": 3, "ReachName": f"{nattr[h]['NodeName']} (from Milner Lake)"}.get(k) for k in ef]
                            + [arcpy.Polyline(arcpy.Array([jct[h], pos[h]]), sr)])
print("written")
