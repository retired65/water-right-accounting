"""UpperSnake.gdb, Willow Creek / Sand Creek near Ucon (user, 2026-12-17; no Sand Creek - Willow Creek connector, since how much Sand Creek
water reaches the regulating pool is unknown):
  - WRA_E_545 ToNodeId -> GAGE_13053510 and WRA_E_582 ToNodeId -> WRA_15232 (where their lines already end; the named nodes were deleted)
  - Bean DIV_13058512 and W&O Cooper DIV_13058514: stubs from WRA_15232 (end of Willow Creek; their POD source is Willow Creek)
  - Roy Cooper Willow DIV_13058380 inline on WRA_E_582 and Keeler DIV_13058508 inline on WRA_E_545 (the user's lines pass through them):
    each edge is split at the node
    python scripts/edit_willow_sand_ditches.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
sr = arcpy.Describe(N).spatialReference
nf = [f.name for f in arcpy.ListFields(N) if f.name not in ("OBJECTID", "Shape")]
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pos, nat = {}, {}
with arcpy.da.SearchCursor(N, nf + ["SHAPE@"]) as c:
    for r in c: pos[r[0]] = r[-1]; nat[r[0]] = dict(zip(nf, r[:-1]))
eat, geo = {}, {}
with arcpy.da.SearchCursor(E, ef + ["SHAPE@"]) as c:
    for r in c: eat[r[0]] = dict(zip(ef, r[:-1])); geo[r[0]] = r[-1]
if "STUB_DIV_13058512" in eat: sys.exit("already edited")
def split(eid, node):
    g = geo[eid]; _, m, d, _ = g.queryPointAndDistance(pos[node])
    if d > 5: sys.exit(f"{node} is {d:.0f} m off {eid}: not inline")
    up, dn = g.segmentAlongLine(0, m), g.segmentAlongLine(m, g.length)
    return pos[node].firstPoint, up, dn, m, d
j380, up582, dn582, m1, d1 = split("WRA_E_582", "DIV_13058380")
j508, up545, dn545, m2, d2 = split("WRA_E_545", "DIV_13058508")
P = lambda n: pos[n].firstPoint
L = lambda a, b: arcpy.Polyline(arcpy.Array([a, b]), sr)
print(f"DIV_13058380 inline on WRA_E_582 at {m1:.0f} of {geo['WRA_E_582'].length:.0f} m ({d1:.1f} m off the line)")
print(f"DIV_13058508 inline on WRA_E_545 at {m2:.0f} of {geo['WRA_E_545'].length:.0f} m ({d2:.1f} m off the line)")
for n in ("DIV_13058512", "DIV_13058514"): print(f"STUB_{n} from WRA_15232: {pos['WRA_15232'].distanceTo(pos[n]):.0f} m")
if "--write" not in sys.argv: sys.exit(0)
ts = eat["STUB_DIV_13087505"]
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "SHAPE@"], "EdgeId IN ('WRA_E_582','WRA_E_545')") as c:
        for r in c:
            if r[0] == "WRA_E_582": c.updateRow([r[0], "DIV_13058380", up582])
            else: c.updateRow([r[0], "DIV_13058508", up545])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**eat["WRA_E_582"], "EdgeId": "WRA_E_582_D13058380", "FromNodeId": "DIV_13058380", "ToNodeId": "WRA_15232"}.get(k) for k in ef] + [dn582])
        c.insertRow([{**eat["WRA_E_545"], "EdgeId": "WRA_E_545_D13058508", "FromNodeId": "DIV_13058508", "ToNodeId": "GAGE_13053510"}.get(k) for k in ef] + [dn545])
        for to, nm in (("DIV_13058512", "Bean (Willow Creek)"), ("DIV_13058514", "W & O Cooper (Willow Creek)")):
            c.insertRow([{**ts, "EdgeId": f"STUB_{to}", "FromNodeId": "WRA_15232", "ToNodeId": to, "ReachSubtype": 3, "ReachIndex": eat["WRA_E_582"]["ReachIndex"], "ReachName": nm}.get(k) for k in ef]
                        + [L(P("WRA_15232"), P(to))])
print("written")
