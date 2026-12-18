"""UpperSnake.gdb: Keeler (DIV_13058508) as a branch diversion off Sand Creek (user, 2026-12-17). Upper Sand Creek DIV_13058370 -> GAGE_13053510
is retraced on NHD Sand Creek (its end had been pulled onto the pool WRA_15232), with a turnout JCT_DIV_13058508 at the point nearest Keeler:
WRA_E_545 DIV_13058370 -> JCT_DIV_13058508, WRA_E_545_J13058508 JCT -> GAGE_13053510, STUB_DIV_13058508 JCT -> Keeler.
WRA_E_545_D13058508 (Keeler inline, previous edit) is removed.
    python scripts/edit_keeler_branch.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
sr = arcpy.Describe(N).spatialReference
nf = [f.name for f in arcpy.ListFields(N) if f.name not in ("OBJECTID", "Shape")]
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pos, nat, eat = {}, {}, {}
with arcpy.da.SearchCursor(N, nf + ["SHAPE@"]) as c:
    for r in c: pos[r[0]] = r[-1]; nat[r[0]] = dict(zip(nf, r[:-1]))
with arcpy.da.SearchCursor(E, ef) as c:
    for r in c: eat[r[0]] = dict(zip(ef, r))
if "JCT_DIV_13058508" in pos: sys.exit("already edited")
L = {}
with arcpy.da.SearchCursor(NHD, ["OBJECTID", "SHAPE@"], "gnis_name = 'Sand Creek'", spatial_reference=sr) as c:
    for o, g in c: L[o] = g
chain, cur = [4037], 4037          # NHD Sand Creek from its head at Willow Creek, downstream
while len(chain) < 6:
    t = L[cur].lastPoint
    nxt = [o for o in L if o not in chain and abs(L[o].firstPoint.X - t.X) < 1 and abs(L[o].firstPoint.Y - t.Y) < 1]
    if not nxt: break
    chain.append(nxt[0]); cur = nxt[0]
sand = arcpy.Polyline(arcpy.Array([v for o in chain for part in L[o] for v in part]), sr)
M = lambda n: sand.queryPointAndDistance(pos[n])[1:3]
(m_a, d_a), (m_g, d_g), (m_k, d_k) = M("DIV_13058370"), M("GAGE_13053510"), M("DIV_13058508")
m_k = min(max(m_k, m_a + 10), m_g - 10)
jk = sand.positionAlongLine(m_k).firstPoint
def seg(a, b, ma, mb):
    s = sand.segmentAlongLine(ma, mb)
    return arcpy.Polyline(arcpy.Array([a] + [v for part in s for v in part] + [b]), sr)
P = lambda n: pos[n].firstPoint
up, dn = seg(P("DIV_13058370"), jk, m_a, m_k), seg(jk, P("GAGE_13053510"), m_k, m_g)
stub = arcpy.Polyline(arcpy.Array([jk, P("DIV_13058508")]), sr)
print(f"NHD Sand Creek: DIV_13058370 {d_a:.0f} m off, gage {d_g:.0f} m off, Keeler {d_k:.0f} m off")
print(f"WRA_E_545 {up.length:.0f} m; turnout at {jk.X:.0f},{jk.Y:.0f}; WRA_E_545_J13058508 {dn.length:.0f} m; stub {stub.length:.0f} m")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.InsertCursor(N, nf + ["SHAPE@XY"]) as c:
        c.insertRow([{**nat["JCT_DIV_13087505"], "NodeId": "JCT_DIV_13058508", "NodeName": "Keeler Turnout (Sand Creek)"}.get(k) for k in nf] + [(jk.X, jk.Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "SHAPE@"], "EdgeId IN ('WRA_E_545','WRA_E_545_D13058508')") as c:
        for r in c:
            if r[0] == "WRA_E_545": c.updateRow([r[0], "JCT_DIV_13058508", up])
            else: c.deleteRow()
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**eat["WRA_E_545"], "EdgeId": "WRA_E_545_J13058508", "FromNodeId": "JCT_DIV_13058508", "ToNodeId": "GAGE_13053510"}.get(k) for k in ef] + [dn])
        c.insertRow([{**eat["STUB_DIV_13087505"], "EdgeId": "STUB_DIV_13058508", "FromNodeId": "JCT_DIV_13058508", "ToNodeId": "DIV_13058508", "ReachSubtype": 3,
                      "ReachIndex": eat["WRA_E_545"]["ReachIndex"], "ReachName": "Keeler (Sand Creek)"}.get(k) for k in ef] + [stub])
print("written")
