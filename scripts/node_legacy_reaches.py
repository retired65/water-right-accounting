"""Legacy (SNKWRAPC) reach and NHD stream name for every node and edge of a basin's accounting network (ArcGIS Pro Python).

Usage: node_legacy_reaches.py <gdb> <basin_id> <legacy_reaches_YYYY.csv> <legacy reach FC> <SNKWRA.DPL> <out.csv> [nhd flowlines ;-separated] [HUC8s]
A reach gage takes the reach it ends, a record-only gage the reach legacy adds it to (AddedToReach), after
basin.json GageAliases; stations take the reach of their .DPL row; other nodes and every edge (at its midpoint) the nearest traced legacy reach line within
2 km. NhdStream is the GNIS name of the nearest named NHD flowline within 500 m. The GraphML export adds these as attributes."""
import arcpy, csv, os, sys, collections
GDB, BASIN, TABLE, LEG_FC, DPL, OUT = sys.argv[1:7]
NHD = [x for x in (sys.argv[7].split(";") if len(sys.argv) > 7 else []) if x]
HUC8S = sys.argv[8].split(",") if len(sys.argv) > 8 else []
nodes_fc, edges_fc = os.path.join(GDB, "AccountingNodes"), os.path.join(GDB, "AccountingReaches")
sr = arcpy.Describe(nodes_fc).spatialReference
names = {}; gage_end = {}; record_only = set()
for r in csv.DictReader(open(TABLE, encoding="utf-8")):
    names[int(r["LegacyReach"])] = r["ReachName"]
    if r["Type"] != "record only": gage_end.setdefault(int(r["Gage"]), int(r["LegacyReach"]))   # a reach gage belongs to the reach it ends
    elif (r.get("AddedToReach") or "").strip(): gage_end.setdefault(int(r["Gage"]), int(r["AddedToReach"])); record_only.add(int(r["Gage"]))   # record-only: the reach legacy adds it to
# GIS station numbers aliased to legacy gages (basin.json GageAliases, next to the reach table)
import json
bj = os.path.join(os.path.dirname(os.path.abspath(TABLE)), "basin.json")
aliases = {int(a): int(t) for a, t in (json.load(open(bj, encoding="utf-8")).get("GageAliases", {}) if os.path.exists(bj) else {}).items()}
irch = {}
for l in open(DPL, encoding="latin-1"):
    if l[:10].strip().isdigit():
        try: irch[int(l[:10])] = int(l[10:20])
        except ValueError: pass
lines = [(int(lr), shp) for lr, shp in arcpy.da.SearchCursor(LEG_FC, ["LegacyReach", "SHAPE@"], spatial_reference=sr) if shp]
def nearest_legacy(p):
    best = min(((shp.distanceTo(p), lr) for lr, shp in lines), default=None)
    return best if best and best[0] <= 2000 else None
# named NHD flowlines, gridded for the nearest-name lookup
G = 1000.0; grid = collections.defaultdict(list)
where = " OR ".join(f"reachcode LIKE '{h}%'" for h in HUC8S) or None
for src in NHD:
    with arcpy.da.SearchCursor(src, ["gnis_name", "SHAPE@"], where, spatial_reference=sr) as c:
        for nm, shp in c:
            if not nm or shp is None: continue
            e = shp.extent
            for gx in range(int(e.XMin // G), int(e.XMax // G) + 1):
                for gy in range(int(e.YMin // G), int(e.YMax // G) + 1): grid[(gx, gy)].append((nm, shp))
def nhd_name(p):
    x, y = p.firstPoint.X, p.firstPoint.Y; best = None
    for dx in (-1, 0, 1):
        for dy in (-1, 0, 1):
            for nm, shp in grid.get((int(x // G) + dx, int(y // G) + dy), []):
                d = shp.distanceTo(p)
                if d <= 500 and (best is None or d < best[0]): best = (d, nm)
    return best[1] if best else ""
rows = []
W = f"BasinId = '{BASIN}' AND (IsActive = 1 OR IsActive IS NULL)"
for nid, st, xy in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "StationOrGageId", "SHAPE@XY"], W):
    p = arcpy.PointGeometry(arcpy.Point(*xy), sr)
    lst = aliases.get(int(st), int(st)) if st else 0   # legacy station (through GageAliases)
    if lst in gage_end: lr, how = gage_end[lst], (f"record-only gage, added to reach {gage_end[lst]}" if lst in record_only else "reach gage") + (f" (alias of {lst})" if lst != st else "")
    elif lst in irch and irch[lst] > 0: lr, how = irch[lst], "station (.DPL)"
    else:
        nl = nearest_legacy(p); lr, how = (nl[1], f"nearest traced reach ({round(nl[0])} m)") if nl else (0, "")
    rows.append(("node", nid, lr, names.get(lr, "") if lr else "", how, nhd_name(p)))
node_lr = {r[1]: r[2] for r in rows}
for eid, f, t, shp in arcpy.da.SearchCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "SHAPE@"], W):
    if shp is None: continue
    p = shp.positionAlongLine(0.5, True)
    nl = nearest_legacy(p); lr, how = (nl[1], f"nearest traced reach ({round(nl[0])} m)") if nl else (0, "")
    if not lr and node_lr.get(t) and node_lr.get(t) == node_lr.get(f): lr, how = node_lr[t], "end nodes' legacy reach"
    elif not lr and node_lr.get(t): lr, how = node_lr[t], "downstream node's legacy reach"
    rows.append(("edge", eid, lr, names.get(lr, "") if lr else "", how, nhd_name(p)))
with open(OUT, "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["Kind", "Id", "LegacyReach", "LegacyReachName", "Source", "NhdStream"]); w.writerows(rows)
print(f"{sum(1 for r in rows if r[0] == 'node')} nodes, {sum(1 for r in rows if r[0] == 'edge')} edges; legacy reach assigned to "
      f"{sum(1 for r in rows if r[2])}; NHD stream name to {sum(1 for r in rows if r[5])} -> {OUT}")
