"""UpperSnake.gdb edits at Milner (user request 2026-12-17; run only with Pro closed, after a backup).
  1. DIV_9717 back on its edges (Twin Falls Main Canal head on Milner Lake), renamed.
  2. The Twin Falls Main Canal (WRA_E_322 ...) typed as canal (ReachSubtype 3), not tributary river.
  3. SWID pumps (DIV_13085350) fed from the river below Milner Lake: JCT_DIV_13085350 moved onto WRA_E_508, which is split.
  4. Lower Milner Power Plant (USGS 13087505): turnout JCT_DIV_13087505 on the Twin Falls canal just above DIV_13087500, stub to
     DIV_13087505, return path to GAGE_13088000 (USGS total flow = 13087995 + 13087505) on the river below GAGE_13087995 (WRA_E_510 split).
    python scripts/edit_milner_power.py          dry run (prints the geometry)
    python scripts/edit_milner_power.py --write  writes"""
import sys, arcpy

GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"
N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
WRITE = "--write" in sys.argv
sr = arcpy.Describe(N).spatialReference
nf = [f.name for f in arcpy.ListFields(N) if f.name not in ("OBJECTID", "Shape")]
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]

def node(nid):
    with arcpy.da.SearchCursor(N, nf + ["SHAPE@"], f"NodeId = '{nid}'") as c:
        r = next(c, None)
    return (dict(zip(nf, r[:-1])), r[-1]) if r else (None, None)
def edge(eid):
    with arcpy.da.SearchCursor(E, ef + ["SHAPE@"], f"EdgeId = '{eid}'") as c:
        r = next(c, None)
    return (dict(zip(ef, r[:-1])), r[-1]) if r else (None, None)
def ll(lat, lon):
    return arcpy.PointGeometry(arcpy.Point(lon, lat), arcpy.SpatialReference(4326)).projectAs(sr)
def line(*pts):
    return arcpy.Polyline(arcpy.Array([arcpy.Point(p.X, p.Y) if hasattr(p, "X") else arcpy.Point(*p) for p in pts]), sr)
def pt(g): return g.firstPoint if isinstance(g, arcpy.PointGeometry) else g

for x in ("DIV_13087505", "JCT_DIV_13087505", "GAGE_13088000"):
    if node(x)[0]: sys.exit(f"{x} already exists: edits were made before")

plant = ll(42.52463396, -114.0303054)          # USGS 13087505 LOWER MILNER POWER PLANT AT MILNER ID
a322, g322 = edge("WRA_E_322"); a322j, g322j = edge("WRA_E_322_J13085350")
a508, g508 = edge("WRA_E_508"); a510, g510 = edge("WRA_E_510"); astub, gstub = edge("STUB_DIV_13085350")
n9717, p9717 = node("DIV_9717"); nswid, pswid = node("DIV_13085350"); njct, pjct = node("JCT_DIV_13085350")
# 1. DIV_9717 to the start of its edges
div9717_xy = g322.firstPoint
# 2+4. Twin Falls canal: DIV_9717 -> (old junction) -> DIV_13087500, turnout TURNOUT_ABOVE_M above DIV_13087500
canal = line(g322.firstPoint, g322.lastPoint, g322j.lastPoint)
# the turnout is the canal point nearest the plant (the USGS plant position is ~600 m above DIV_13087500 along the drawn canal)
turn, d_t, _, _ = canal.queryPointAndDistance(plant)
TURNOUT_ABOVE_M = canal.length - d_t
c_up, c_dn = canal.segmentAlongLine(0, d_t), canal.segmentAlongLine(d_t, canal.length)
# 3. SWID junction on the river below Milner Lake (WRA_E_508), nearest to the pumps
sp, d508, _, _ = g508.queryPointAndDistance(pswid)
e508_up, e508_dn = g508.segmentAlongLine(0, d508), g508.segmentAlongLine(d508, g508.length)
# 4. power return on the river below GAGE_13087995 (WRA_E_510), nearest to the plant
rp, d510, dist_plant, _ = g510.queryPointAndDistance(plant)
e510_up, e510_dn = g510.segmentAlongLine(0, d510), g510.segmentAlongLine(d510, g510.length)
print(f"DIV_9717 node {pt(p9717).X:.0f},{pt(p9717).Y:.0f} -> {div9717_xy.X:.0f},{div9717_xy.Y:.0f}")
print(f"Twin Falls canal {canal.length:.0f} m; turnout JCT_DIV_13087505 at {pt(turn).X:.0f},{pt(turn).Y:.0f} ({TURNOUT_ABOVE_M:.0f} m above DIV_13087500)")
print(f"SWID junction JCT_DIV_13085350 {pt(pjct).X:.0f},{pt(pjct).Y:.0f} -> {pt(sp).X:.0f},{pt(sp).Y:.0f} ({d508:.0f} m down WRA_E_508 of {g508.length:.0f}); stub {pt(sp).distanceTo(pt(pswid)) if False else arcpy.PointGeometry(pt(sp), sr).distanceTo(pswid):.0f} m")
print(f"plant DIV_13087505 at {pt(plant).X:.0f},{pt(plant).Y:.0f}; {dist_plant:.0f} m from the river; return GAGE_13088000 at {pt(rp).X:.0f},{pt(rp).Y:.0f} ({d510:.0f} m below GAGE_13087995)")
print(f"stub turnout->plant {arcpy.PointGeometry(pt(turn), sr).distanceTo(plant):.0f} m")
if not WRITE: sys.exit("dry run: nothing written")

ret_tmpl = None
with arcpy.da.SearchCursor(E, ef, "ReachSubtype = 4") as c:
    for r in c: ret_tmpl = dict(zip(ef, r)); break
canal_wra = a322["WraEdgeSubtype"]
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "NodeName", "SHAPE@XY"]) as c:
        for r in c:
            if r[0] == "DIV_9717": c.updateRow([r[0], "Twin Falls Main Canal Head", (div9717_xy.X, div9717_xy.Y)])
            elif r[0] == "JCT_DIV_13085350": c.updateRow([r[0], "Swid Pumps River Turnout", (pt(sp).X, pt(sp).Y)])
            elif r[0] == "GAGE_13087995": c.updateRow([r[0], "Snake River at Milner (river past the dam)", r[2]])
    with arcpy.da.InsertCursor(N, nf + ["SHAPE@XY"]) as c:
        base = dict(njct);
        c.insertRow([{**base, "NodeId": "JCT_DIV_13087505", "NodeName": "Lower Milner Power Canal Turnout"}.get(k) for k in nf] + [(pt(turn).X, pt(turn).Y)])
        c.insertRow([{**nswid, "NodeId": "DIV_13087505", "NodeName": "Lower Milner Power Plant", "StationOrGageId": 13087505}.get(k) for k in nf] + [(pt(plant).X, pt(plant).Y)])
        g = node("GAGE_13087995")[0]
        c.insertRow([{**g, "NodeId": "GAGE_13088000", "NodeName": "Snake River at Milner Total Flow (river + power plant)", "StationOrGageId": 13088000}.get(k) for k in nf] + [(pt(rp).X, pt(rp).Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "ReachName", "SHAPE@"]) as c:
        for r in c:
            if r[0] == "WRA_E_322": c.updateRow([r[0], "DIV_9717", "JCT_DIV_13087505", 3, "Twin Falls Main Canal", c_up])
            elif r[0] == "WRA_E_322_J13085350": c.deleteRow()
            elif r[0] == "STUB_DIV_13085350": c.updateRow([r[0], "JCT_DIV_13085350", "DIV_13085350", 3, "Swid Pumps (from Milner Lake)", line(pt(sp), pt(pswid))])
            elif r[0] == "WRA_E_508": c.updateRow([r[0], "RES_13087900", "JCT_DIV_13085350", r[3], r[4], e508_up])
            elif r[0] == "WRA_E_510": c.updateRow([r[0], "GAGE_13087995", "GAGE_13088000", r[3], r[4], e510_up])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**a322j, "EdgeId": "WRA_E_322_J13087505", "FromNodeId": "JCT_DIV_13087505", "ToNodeId": "DIV_13087500", "ReachSubtype": 3, "WraEdgeSubtype": canal_wra, "ReachName": "Twin Falls Main Canal"}.get(k) for k in ef] + [c_dn])
        c.insertRow([{**astub, "EdgeId": "STUB_DIV_13087505", "FromNodeId": "JCT_DIV_13087505", "ToNodeId": "DIV_13087505", "ReachSubtype": 3, "ReachName": "Lower Milner Power Canal"}.get(k) for k in ef] + [line(pt(turn), pt(plant))])
        c.insertRow([{**(ret_tmpl or astub), "EdgeId": "RET_DIV_13087505", "FromNodeId": "DIV_13087505", "ToNodeId": "GAGE_13088000", "ReachSubtype": 4, "LagDays": 0, "Efficiency": 1.0, "ReturnFraction": 1.0, "ReachName": "Lower Milner Power Plant return", "IsActive": 1, "BasinId": "snake_wd01", "ReachIndex": a510["ReachIndex"]}.get(k) for k in ef] + [line(pt(plant), pt(rp))])
        c.insertRow([{**a508, "EdgeId": "WRA_E_508_J13085350", "FromNodeId": "JCT_DIV_13085350", "ToNodeId": "GAGE_13087995"}.get(k) for k in ef] + [e508_dn])
        c.insertRow([{**a510, "EdgeId": "WRA_E_510_J13088000", "FromNodeId": "GAGE_13088000", "ToNodeId": "WRA_10668"}.get(k) for k in ef] + [e510_dn])
print("written")
