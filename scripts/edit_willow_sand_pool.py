"""UpperSnake.gdb: Willow Creek / Sand Creek regulating pool (user, 2026-12-17). Sand Creek splits from Willow Creek at DIV_14319; the two
channels rejoin in a regulating pool just above the Sand Creek near Ucon gage (GAGE_13053510) and the Willow Creek Floodway, and several
ditches divert from the pool. The pool is WRA_15232 (moved onto NHD Sand Creek just above the gage, renamed).
  - Sand Creek above the pool: WRA_E_545 DIV_13058370 -> WRA_15232 (NHD). Willow channel WRA_E_583 and FLOODWAY_E_1 follow the pool.
  - Pool ditches as stubs: Keeler 13058508, Bean 13058512, W&O Cooper 13058514, Progressive Sand Creek 13058510 (moved to its GPS POD).
  - Sand Creek below the pool on NHD: WRA_E_547 pool -> GAGE_13053510, WRA_E_549 -> DIV_13058515 Idaho Canal, WRA_E_550 -> DIV_14903 Reservation.
  - Removed: WRA_E_546, WRA_E_555, WRA_E_556, WRA_E_557 (the "bypass" chain), WRA_E_550B (35 km straight line). DIV_15231 set inactive.
    python scripts/edit_willow_sand_pool.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
sr = arcpy.Describe(N).spatialReference
PROG_SAND_POD = (2670024.8, 1376960.0)       # IDWR GPS POD "Progressive Sand Creek" (25-13383 etc.)
POOL_ABOVE_GAGE_M = 15.0
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pos = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@XY"], "BasinId = 'snake_wd01'") as c:
    for n, xy in c: pos[n] = arcpy.Point(*xy)
eattr = {}
with arcpy.da.SearchCursor(E, ef) as c:
    for r in c: eattr[r[0]] = dict(zip(ef, r))
# NHD Sand Creek, both pieces joined (the filtered NHD has a ~25 m gap)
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
def seg(a_pt, b_pt, ma, mb):
    s = sand.segmentAlongLine(ma, mb)
    arr = arcpy.Array([a_pt] + [v for part in s for v in part] + [b_pt])
    return arcpy.Polyline(arr, sr)
m_gage = M(pos["GAGE_13053510"]); m_pool = m_gage - POOL_ABOVE_GAGE_M
pool = sand.positionAlongLine(m_pool).firstPoint
prog = arcpy.Point(*PROG_SAND_POD)
geo = {
    "WRA_E_545": ("DIV_13058370", "WRA_15232", seg(pos["DIV_13058370"], pool, M(pos["DIV_13058370"]), m_pool)),
    "WRA_E_547": ("WRA_15232", "GAGE_13053510", seg(pool, pos["GAGE_13053510"], m_pool, m_gage)),
    "WRA_E_549": ("GAGE_13053510", "DIV_13058515", seg(pos["GAGE_13053510"], pos["DIV_13058515"], m_gage, M(pos["DIV_13058515"]))),
    "WRA_E_550": ("DIV_13058515", "DIV_14903", seg(pos["DIV_13058515"], pos["DIV_14903"], M(pos["DIV_13058515"]), M(pos["DIV_14903"]))),
}
stubs = {"DIV_13058508": pos["DIV_13058508"], "DIV_13058512": pos["DIV_13058512"], "DIV_13058514": pos["DIV_13058514"], "DIV_13058510": prog}
print(f"NHD Sand Creek {len(chain)} lines, {sand.length/1000:.1f} km; gage at {m_gage:.0f} m; pool WRA_15232 -> {pool.X:.0f},{pool.Y:.0f}")
for e, (a, b, g) in geo.items(): print(f"  {e}: {a} -> {b} {g.length:,.0f} m")
for n, p in stubs.items(): print(f"  STUB_{n}: pool -> {n} {arcpy.PointGeometry(pool, sr).distanceTo(arcpy.PointGeometry(p, sr)):.0f} m")
print(f"  DIV_13058510 Progressive Sand Creek moves {arcpy.PointGeometry(pos['DIV_13058510'], sr).distanceTo(arcpy.PointGeometry(prog, sr)):,.0f} m to its POD")
if "--write" not in sys.argv: sys.exit(0)
DELETE = ("WRA_E_546", "WRA_E_555", "WRA_E_556", "WRA_E_557", "WRA_E_550B")
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "NodeName", "IsActive", "SHAPE@XY"], "NodeId IN ('WRA_15232','DIV_13058510','DIV_15231')") as c:
        for r in c:
            if r[0] == "WRA_15232": c.updateRow([r[0], "Willow Creek / Sand Creek regulating pool", r[2], (pool.X, pool.Y)])
            elif r[0] == "DIV_13058510": c.updateRow([r[0], r[1], r[2], (prog.X, prog.Y)])
            else: c.updateRow([r[0], r[1], 0, r[3]])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "SHAPE@"]) as c:
        for r in c:
            if r[0] in DELETE: c.deleteRow()
            elif r[0] in geo: a, b, g = geo[r[0]]; c.updateRow([r[0], a, b, g])
            elif r[0] in ("WRA_E_583", "FLOODWAY_E_1"):
                parts = [arcpy.Array([arcpy.Point(p.X, p.Y) for p in part]) for part in r[3]]
                if r[0] == "WRA_E_583": parts[-1].replace(parts[-1].count - 1, pool)
                else: parts[0].replace(0, pool)
                c.updateRow([r[0], r[1], r[2], arcpy.Polyline(arcpy.Array(parts), sr)])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        t = eattr["STUB_DIV_13087505"]
        for n, p in stubs.items():
            c.insertRow([{**t, "EdgeId": f"STUB_{n}", "FromNodeId": "WRA_15232", "ToNodeId": n, "ReachSubtype": 3, "ReachIndex": eattr["WRA_E_547"]["ReachIndex"],
                          "ReachName": "from the Willow / Sand Creek pool"}.get(k) for k in ef] + [arcpy.Polyline(arcpy.Array([pool, p]), sr)])
print("written")
