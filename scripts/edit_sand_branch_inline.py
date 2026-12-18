"""UpperSnake.gdb (user, 2026-12-18): Keeler (DIV_13058508) and Progressive Sand Creek (DIV_13058510), snapped by the user onto vertices of lower
Sand Creek (WRA_E_549_J13058508), go inline on the Sand Creek branch in the order they sit along the line; the line starts at the branch head
DIV_SANDCR_UCON (the duplicate JCT_DIV_13058508 at the same point is deleted). Branch (canal) type kept.
    python scripts/edit_sand_branch_inline.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
P = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"], "NodeId IN ('DIV_SANDCR_UCON','JCT_DIV_13058508','DIV_13058510','DIV_13058508')") as c:
    for n, s in c: P[n] = s
with arcpy.da.SearchCursor(E, ef + ["SHAPE@"], "EdgeId = 'WRA_E_549_J13058508'") as c:
    r = next(c); att = dict(zip(ef, r[:-1])); line = r[-1]
if att["FromNodeId"] != "JCT_DIV_13058508": sys.exit("already edited")
stops = sorted((line.queryPointAndDistance(P[n])[1], n) for n in ("DIV_13058508", "DIV_13058510"))
for m, n in stops:
    if line.queryPointAndDistance(P[n])[2] > 1: sys.exit(f"{n} is not on the line")
cuts = [0.0] + [m for m, _ in stops] + [line.length]
names = ["DIV_SANDCR_UCON"] + [n for _, n in stops] + [att["ToNodeId"]]
segs = [(names[i], names[i + 1], line.segmentAlongLine(cuts[i], cuts[i + 1])) for i in range(len(cuts) - 1)]
for a, b, s in segs: print(f"  {a} -> {b}: {s.length:,.1f} m")
with arcpy.da.SearchCursor(E, ["EdgeId"], "FromNodeId = 'JCT_DIV_13058508' OR ToNodeId = 'JCT_DIV_13058508'") as c: others = [x[0] for x in c if x[0] != "WRA_E_549_J13058508"]
if others: sys.exit(f"JCT_DIV_13058508 still used by {others}")
if "--write" not in sys.argv: sys.exit(0)
ids = ["WRA_E_549_J13058508", "WRA_E_549_D13058508", "WRA_E_549_D13058510"]
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "SHAPE@"], "EdgeId = 'WRA_E_549_J13058508'") as c:
        for r in c: c.updateRow([r[0], segs[0][0], segs[0][1], segs[0][2]])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        for (a, b, s), eid in zip(segs[1:], ids[1:]):
            c.insertRow([{**att, "EdgeId": f"WRA_E_549_D{a[4:]}", "FromNodeId": a, "ToNodeId": b}.get(k) for k in ef] + [s])
    with arcpy.da.UpdateCursor(N, ["NodeId"], "NodeId = 'JCT_DIV_13058508'") as c:
        for r in c: c.deleteRow()
print("written")
