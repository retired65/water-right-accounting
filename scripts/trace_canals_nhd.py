"""UpperSnake.gdb: retrace canal edges along their NHD flowlines and type them as canal (ReachSubtype 3). User request 2026-12-17:
Milner-Gooding, North Side and the Twin Falls canal at Milner (with the Lower Milner power turnout placed on the NHD Twin Falls canal at
the point nearest the USGS plant location, and the plant node back on its USGS point).
    python scripts/trace_canals_nhd.py          dry run
    python scripts/trace_canals_nhd.py --write  writes (Pro closed, after a backup)"""
import sys, arcpy

GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"
N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
WRITE = "--write" in sys.argv
sr = arcpy.Describe(N).spatialReference
PLANT_XY = (2497510.90, 1258252.63)          # USGS 13087505 Lower Milner Power Plant (projected)
# edge -> (NHD gnis_name, from node, to node)
EDGES = {
    "WRA_E_303": ("Milner Gooding Canal", "DIV_14335", "DIV_13086510"),
    "WRA_E_304": ("Milner Gooding Canal", "DIV_13086510", "DIV_13086512"),
    "WRA_E_305": ("Milner Gooding Canal", "DIV_13086512", "DIV_13086520"),
    "WRA_E_306": ("Milner Gooding Canal", "DIV_13086520", "DIV_13086530"),
    "WRA_E_307": ("Milner Gooding Canal", "DIV_13086530", "WRA_14803"),
    "WRA_E_309": ("North Side Main Canal", "DIV_14336", "DIV_13087000"),
    "WRA_E_310": ("North Side Main Canal", "DIV_13087000", "WRA_14804"),
    "WRA_E_322": ("Twin Falls Main Canal", "DIV_9717", "JCT_DIV_13087505"),
    "WRA_E_322_J13087505": ("Twin Falls Main Canal", "JCT_DIV_13087505", "DIV_13087500"),
}
pos = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@XY"]) as c:
    for n, xy in c: pos[n] = arcpy.Point(*xy)
lines = {}
with arcpy.da.SearchCursor(NHD, ["OBJECTID", "gnis_name", "SHAPE@"], "gnis_name IN ('Milner Gooding Canal','North Side Main Canal','Twin Falls Main Canal')", spatial_reference=sr) as c:
    for oid, nm, g in c: lines.setdefault(nm, {})[oid] = g
P = lambda p: arcpy.PointGeometry(p, sr)

def on_net(name, p):
    """nearest NHD line of the canal and the distance along it"""
    oid = min(lines[name], key=lambda k: lines[name][k].distanceTo(P(p)))
    q, m, d, _ = lines[name][oid].queryPointAndDistance(P(p))
    return oid, m, d, q.firstPoint

def trace(name, a, b):
    la, ma, da, qa = on_net(name, a); lb, mb, db, qb = on_net(name, b)
    L = lines[name]
    chain = [la]
    while chain[-1] != lb:          # follow the digitized (downstream) direction
        t = L[chain[-1]].lastPoint
        nxt = [k for k in L if k not in chain and abs(L[k].firstPoint.X - t.X) < 1 and abs(L[k].firstPoint.Y - t.Y) < 1]
        if not nxt: raise RuntimeError(f"{name}: no downstream line after {chain[-1]} toward {lb}")
        chain.append(nxt[0])
    arr = arcpy.Array([a])
    for k in chain:
        s = L[k].segmentAlongLine(ma if k == la else 0.0, mb if k == lb else L[k].length)
        if k == la and k == lb and mb < ma: raise RuntimeError(f"{name}: end above start on line {k}")
        for part in s:
            for v in part:
                last = arr[arr.count - 1]
                if abs(last.X - v.X) > 0.01 or abs(last.Y - v.Y) > 0.01: arr.add(v)
    if abs(arr[arr.count - 1].X - b.X) > 0.01 or abs(arr[arr.count - 1].Y - b.Y) > 0.01: arr.add(b)
    return arcpy.Polyline(arr, sr), da, db, chain

# the power turnout on the NHD Twin Falls canal nearest the plant
plant = arcpy.Point(*PLANT_XY)
_, _, dt, turn = on_net("Twin Falls Main Canal", plant)
pos["JCT_DIV_13087505"], pos["DIV_13087505"] = turn, plant
print(f"turnout JCT_DIV_13087505 -> {turn.X:.0f},{turn.Y:.0f} ({dt:.0f} m from the plant); DIV_13087505 -> USGS {plant.X:.0f},{plant.Y:.0f}")
geoms = {}
for eid, (name, a, b) in EDGES.items():
    g, da, db, chain = trace(name, pos[a], pos[b])
    geoms[eid] = g
    print(f"{eid:22} {a:17} -> {b:17} NHD {chain} {g.length:7.0f} m; nodes off the NHD line {da:.0f} m / {db:.0f} m")
geoms["STUB_DIV_13087505"] = arcpy.Polyline(arcpy.Array([turn, plant]), sr)
with arcpy.da.SearchCursor(N, ["SHAPE@XY"], "NodeId = 'GAGE_13088000'") as c: g88 = arcpy.Point(*next(c)[0])
geoms["RET_DIV_13087505"] = arcpy.Polyline(arcpy.Array([plant, g88]), sr)
if not WRITE: sys.exit("dry run: nothing written")
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(N, ["NodeId", "SHAPE@XY"], "NodeId IN ('JCT_DIV_13087505','DIV_13087505')") as c:
        for r in c: c.updateRow([r[0], (pos[r[0]].X, pos[r[0]].Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ReachSubtype", "SHAPE@"]) as c:
        for r in c:
            if r[0] in geoms: c.updateRow([r[0], 4 if r[0] == "RET_DIV_13087505" else 3, geoms[r[0]]])
print("written")
