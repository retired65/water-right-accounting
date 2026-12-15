import arcpy, os, re, csv, heapq, collections, sys
"""Trace the WD01 legacy (SNKWRAPC) reaches along NHD flowlines into UpperSnake.gdb as LegacyReaches_snake_wd01_<year>.
Usage (ArcGIS Pro Python): trace_legacy_reaches_nhd.py <legacy_reaches_YYYY.csv> <gdb> <basin.json>
Gage positions: USGS published coordinates, else the AccountingNodes node, else a GageAliases node, else a named NHD confluence or
a node of the accounting network for the computed reach ends. NHD dead ends at dams join the nearest same-stream line within 400 m."""
TABLE, gdb, BASIN_JSON = sys.argv[1], sys.argv[2], sys.argv[3]
# optional: NHD flowline feature classes (";"-separated, e.g. the NHD_H Idaho state GDB and a Wyoming HU8 GDB) and the HUC8s to load from them
NHD_ARG = sys.argv[4] if len(sys.argv) > 4 else None
HUC8S = [h.strip() for h in sys.argv[5].split(",")] if len(sys.argv) > 5 else []
YEAR = re.search(r"(\d{4})", os.path.basename(TABLE)).group(1)
nhd = NHD_ARG or os.path.join(gdb, "NHDFlowline_UpperSnake"); nodes_fc = os.path.join(gdb, "AccountingNodes")
out_name = f"LegacyReaches_snake_wd01_{YEAR}" + ("_fullNHD" if NHD_ARG else ""); out_fc = os.path.join(gdb, out_name)
sr_tm = arcpy.Describe(nodes_fc).spatialReference
# legacy reach network and names
ind = {}; names = {}; usgs = {}; supplied = set()
for r in csv.DictReader(open(TABLE, encoding="utf-8")):
    l = int(r["LegacyReach"]); names[l] = r["ReachName"]
    ind[l] = dict(gage=int(r["Gage"]), ids=int(r["DownstreamReach"]), icf={"gaged": 0, "computed outflow": 1, "record only": 2}[r["Type"]])
    if r["UsgsLat"]: usgs[int(r["Gage"])] = (float(r["UsgsLon"]), float(r["UsgsLat"]))
    if "supplied" in (r.get("UsgsName") or "").lower(): supplied.add(int(r["Gage"]))
# gage positions from the accounting nodes (Idaho TM)
gxy = {}
with arcpy.da.SearchCursor(nodes_fc, ["StationOrGageId", "SHAPE@XY", "NodeSubtype"], "BasinId = 'snake_wd01'") as c:
    for st, xy, sub in c:
        if st and xy and (st not in gxy or sub == 6): gxy[int(st)] = xy
# USGS published locations first (projected to Idaho TM), then the gdb node, then a node carrying an aliased station
import json
sr_geo = arcpy.SpatialReference(4269)
src = {}
for st, (lon, lat) in usgs.items():
    gxy_old = gxy.get(st)
    pt = arcpy.PointGeometry(arcpy.Point(lon, lat), sr_geo).projectAs(sr_tm).firstPoint
    gxy[st] = (pt.X, pt.Y); src[st] = "supplied location" if st in supplied else "USGS"
aliases = json.load(open(BASIN_JSON, encoding="utf-8")).get("GageAliases", {})
for a, t in aliases.items():
    if int(t) not in gxy and int(a) in gxy: gxy[int(t)] = gxy[int(a)]; src[int(t)] = f"node of alias {a}"
# NHD lines in Idaho TM, flow graph from shared endpoints
lines = {}
where = " OR ".join(f"reachcode LIKE '{h}%'" for h in HUC8S) or None
# one or more NHD flowline sources (";"-separated, e.g. the Idaho state GDB plus a Wyoming HU8 GDB); lines keyed by a running number,
# a permanent_identifier loaded once
perm = {}; vaa_succ = collections.defaultdict(list); next_key = 0
for src_fc in [x for x in nhd.split(";") if x.strip()]:
    n0 = len(lines); keys = {}
    with arcpy.da.SearchCursor(src_fc, ["SHAPE@", "gnis_name", "flowdir", "ftype", "permanent_identifier"], where, spatial_reference=sr_tm) as c:
        for shp, nm, fd, ft, pid in c:
            if shp is None or shp.length == 0 or pid in perm: continue
            next_key += 1; lines[next_key] = (shp, nm or "", fd, ft); perm[pid] = next_key; keys[pid] = next_key
    print(f"NHD flowlines loaded from {src_fc}: {len(lines) - n0}")
    # network connectivity from the value-added attributes (fromnode/tonode), when the NHD has them
    vaa = os.path.join(os.path.dirname(os.path.dirname(src_fc)), "NHDFlowlineVAA") if NHD_ARG else None
    if vaa and arcpy.Exists(vaa):
        fromn = collections.defaultdict(list); ton = {}
        with arcpy.da.SearchCursor(vaa, ["permanent_identifier", "fromnode", "tonode"]) as c:
            for pid, fn, tn in c:
                if pid in keys and fn and tn: fromn[fn].append(keys[pid]); ton[keys[pid]] = tn
        for o, tn in ton.items(): vaa_succ[o] = [x for x in fromn.get(tn, []) if x != o]
print("VAA links:", sum(len(v) for v in vaa_succ.values()))
T = 5.0   # endpoints within 5 m join (reprojection and dam/waterbody breaks)
def cell(pt): return (int(pt.X // T), int(pt.Y // T))
starts = collections.defaultdict(list); ends = collections.defaultdict(list)
for oid, (shp, nm, fd, ft) in lines.items():
    starts[cell(shp.firstPoint)].append(oid); ends[cell(shp.lastPoint)].append(oid)
def near(tbl, pt):
    cx, cy = cell(pt); out = []
    for dx in (-1, 0, 1):
        for dy in (-1, 0, 1): out += tbl.get((cx + dx, cy + dy), [])
    return out
succ = {oid: list(dict.fromkeys(vaa_succ.get(oid, []) + [o for o in near(starts, shp.lastPoint) if o != oid])) for oid, (shp, nm, fd, ft) in lines.items()}
pred = collections.defaultdict(list)
for oid, ss in succ.items():
    for o in ss: pred[o].append(oid)
# dams and waterbody outlets: a dead-end line joins the nearest downstream line start of the same stream within 400 m (any within 50 m)
dam_links = 0
start_grid = collections.defaultdict(list); SG = 500.0
for oid, (shp, nm, fd, ft) in lines.items(): start_grid[(int(shp.firstPoint.X // SG), int(shp.firstPoint.Y // SG))].append(oid)
for oid, (shp, nm, fd, ft) in lines.items():
    if succ[oid]: continue
    e = shp.lastPoint; cx, cy = int(e.X // SG), int(e.Y // SG); best = None
    for dx in (-1, 0, 1):
        for dy in (-1, 0, 1):
            for o in start_grid.get((cx + dx, cy + dy), []):
                if o == oid: continue
                f = lines[o][0].firstPoint; d = ((f.X - e.X) ** 2 + (f.Y - e.Y) ** 2) ** 0.5
                ok = d <= 50.0 or (d <= 400.0 and nm and lines[o][1] == nm)
                if ok and (best is None or d < best[0]): best = (d, o)
    if best: succ[oid] = [best[1]]; pred[best[1]] = pred[best[1]] + [oid]; dam_links += 1
print("dead ends joined across dams/outlets:", dam_links)
# named confluences for computed reach ends: (tributary, main stream)
def confluence(trib, main):
    for oid, (shp, nm, fd, ft) in lines.items():
        if nm != trib: continue
        e = shp.lastPoint
        for o in succ[oid] + [x for x in near(starts, e)]:
            if lines[o][1] == main: return (e.X, e.Y)
    # looser: a tributary end within 150 m of the main stream
    best = None
    for oid, (shp, nm, fd, ft) in lines.items():
        if nm != trib: continue
        e = arcpy.PointGeometry(shp.lastPoint, sr_tm)
        for o, (sh2, nm2, fd2, ft2) in lines.items():
            if nm2 == main:
                d = sh2.distanceTo(e)
                if d <= 150 and (best is None or d < best[0]): best = (d, sh2.snapToLine(e).firstPoint)
    return (best[1].X, best[1].Y) if best else None
named_ends = {13050590: ("North Fork Teton River", "Henrys Fork"), 13046450: ("Fall River", "Henrys Fork"),
              13055300: ("Teton River", "Henrys Fork"), 13063600: ("Blackfoot River", "Snake River")}
prefer_name = {}
for r in csv.DictReader(open(TABLE, encoding="utf-8")):
    m = re.match(r"^(.*?)\s+(NR|NEAR|AT|ABV|ABOVE|BLW|BELOW|BL|AB)", r.get("UsgsName") or "")
    if m: prefer_name[int(r["Gage"])] = m.group(1).title().replace("'S", "s")
for st, (tr, mn) in named_ends.items():
    prefer_name[st] = mn
for st, (tr, mn) in named_ends.items():
    c = confluence(tr, mn)
    if c: gxy[st] = c; src[st] = f"NHD confluence {tr} / {mn}"
    else: print("confluence not found:", tr, mn)
node_xy = {}
with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"], "BasinId = 'snake_wd01'") as c:
    for nid, xy in c: node_xy[nid] = xy
prefer_name.update({13050590: "Henrys Fork", 13055300: "Henrys Fork", 13057260: "Snake River", 13046510: "Grassy Creek"})
for st, nid, why in ((13050590, "WRA_13836", "North Fork Teton mouth on the accounting network"), (13055300, "WRA_13837", "Teton forks mouth on the accounting network"),
                     (13046510, "RES_13046500", "Grassy Lake reservoir node (gage below the dam)")):
    if st not in src and nid in node_xy: gxy[st] = node_xy[nid]; src[st] = f"{why} ({nid})"
if 13058550 in gxy and 13057260 not in gxy: gxy[13057260] = gxy[13058550]; src[13057260] = "floodway mouth (node of 13058550)"
# snap: nearest flowline (prefer named, non-canal) within 1500 m
grid = collections.defaultdict(list); G = 2000.0
for oid, (shp, nm, fd, ft) in lines.items():
    e = shp.extent
    for gx in range(int(e.XMin // G), int(e.XMax // G) + 1):
        for gy in range(int(e.YMin // G), int(e.YMax // G) + 1): grid[(gx, gy)].append(oid)
def snap(xy, prefer=None):
    pt = arcpy.PointGeometry(arcpy.Point(*xy), sr_tm); best = None
    gx, gy = int(xy[0] // G), int(xy[1] // G)
    cand = {o for dx in (-1, 0, 1) for dy in (-1, 0, 1) for o in grid.get((gx + dx, gy + dy), [])}
    for o in cand:
        shp, nm, fd, ft = lines[o]
        d = shp.distanceTo(pt) + (0 if nm else 150.0) + (300.0 if ft == 336 else 0.0) + (100.0 if prefer and nm.lower() != prefer.lower() else 0.0)   # canals/ditches, unnamed and other streams last
        if d < 2500 and (best is None or d < best[0]): best = (d, o)
    return best
def m_on(o, xy): return lines[o][0].measureOnLine(arcpy.Point(*xy))
def path(o1, o2):   # shortest downstream path by length, o1 -> o2
    dist = {o1: 0.0}; prev = {}; h = [(0.0, o1)]
    while h:
        d, o = heapq.heappop(h)
        if o == o2: break
        if d > dist.get(o, 1e18): continue
        for s in succ[o]:
            nd = d + lines[s][0].length
            if nd < dist.get(s, 1e18) and nd < 600000: dist[s] = nd; prev[s] = o; heapq.heappush(h, (nd, s))
    if o2 not in dist: return None
    p = [o2]
    while p[-1] != o1: p.append(prev[p[-1]])
    return p[::-1]
def upstream_named(o0, nm):   # headwater reach: follow the same-named stream upstream to its source
    p = [o0]; o = o0; seen = {o0}
    while True:
        cs = [q for q in pred[o] if q not in seen and lines[q][1] == nm] or ([q for q in pred[o] if q not in seen] if not nm else [])
        if not cs: break
        o = max(cs, key=lambda q: lines[q][0].length); seen.add(o); p.append(o)
        if len(p) > 3000: break
    return p[::-1]
def clip(o, frm=None, to=None):
    shp = lines[o][0]; a = 0.0 if frm is None else frm; b = shp.length if to is None else to
    if b - a < 1.0: return None
    return shp.segmentAlongLine(a, b)
# computed reach ends at a mouth: follow the NHD channel down from the gage above until it first meets the receiving stream
def mouth(up_st, main):
    if up_st not in gxy: return None
    s0 = snap(gxy[up_st], prefer_name.get(up_st))
    if s0 is None: return None
    q = collections.deque([s0[1]]); seen = {s0[1]}
    while q and len(seen) < 5000:
        o = q.popleft()
        for n2 in succ[o]:
            if lines[n2][1] == main: p0 = lines[n2][0].firstPoint; return (p0.X, p0.Y)
            if n2 not in seen: seen.add(n2); q.append(n2)
    return None
for st, up, mn, why in ((13058550, 13058520, "Snake River", "floodway mouth"), (13055300, 13055340, "Henrys Fork", "Teton forks mouth")):
    mp = mouth(up, mn)
    if mp: gxy[st] = mp; src[st] = f"NHD {why}: channel below {up} meets {mn}"; prefer_name[st] = mn
    if mp and st == 13058550: gxy[13057260] = mp; src[13057260] = "NHD floodway mouth (above Willow Creek)"; prefer_name[13057260] = mn
    else: print(f"{why}: no NHD channel from {up} to {mn}")
rows = []
for l in sorted(ind):
    r = ind[l]; nm = names.get(l, f"reach {l}"); dn = r["gage"]
    ups = [ind[u]["gage"] for u in ind if ind[u]["ids"] == l and ind[u]["icf"] != 2]
    rtype = {0: "gaged", 1: "computed outflow", 2: "record only"}.get(r["icf"], str(r["icf"]))
    if r["icf"] == 2: rows.append((l, nm, dn, ups, rtype, None, "record-only station: no reach line")); continue
    if dn not in gxy: rows.append((l, nm, dn, ups, rtype, None, f"downstream gage {dn} has no node")); continue
    sd = snap(gxy[dn], prefer_name.get(dn))
    if sd is None: rows.append((l, nm, dn, ups, rtype, None, f"downstream gage {dn} not near NHD")); continue
    od = sd[1]; md = m_on(od, gxy[dn]); parts = []; notes = []
    if ups:
        for u in ups:
            if u not in gxy: notes.append(f"upstream gage {u} has no node"); continue
            su = snap(gxy[u], prefer_name.get(u))
            if su is None: notes.append(f"upstream gage {u} not near NHD"); continue
            ou = su[1]; mu = m_on(ou, gxy[u])
            if ou == od: parts.append(clip(ou, mu, md)); continue
            p = path(ou, od)
            if p is None: notes.append(f"no downstream NHD path {u}->{dn}"); continue
            parts.append(clip(p[0], mu, None)); parts += [clip(o) for o in p[1:-1]]; parts.append(clip(p[-1], None, md))
    else:
        p = upstream_named(od, lines[od][1]); parts += [clip(o) for o in p[:-1]]; parts.append(clip(od, None, md)); notes.append(f"headwater: traced up {lines[od][1] or 'unnamed stream'}")
    parts = [g for g in parts if g is not None]
    if not parts: rows.append((l, nm, dn, ups, rtype, None, "; ".join(notes) or "empty trace")); continue
    arr = arcpy.Array()
    for g in parts:
        for k in range(g.partCount): arr.add(arcpy.Array([arcpy.Point(pt.X, pt.Y) for pt in g.getPart(k) if pt]))
    geom = arcpy.Polyline(arr, sr_tm)
    rows.append((l, nm, dn, ups, rtype, geom, ("; ".join(notes) + "; " if notes else "") + "traced; gages from " + ", ".join(sorted({src.get(g, "gdb node") for g in [dn] + ups}))))
if arcpy.Exists(out_fc): arcpy.management.Delete(out_fc)
arcpy.management.CreateFeatureclass(gdb, out_name, "POLYLINE", spatial_reference=sr_tm)
for f, t, ln in (("LegacyReach", "SHORT", None), ("ReachName", "TEXT", 40), ("DownstreamGage", "LONG", None), ("UpstreamGages", "TEXT", 120),
                 ("ReachType", "TEXT", 20), ("LengthKm", "DOUBLE", None), ("TraceStatus", "TEXT", 200)):
    arcpy.management.AddField(out_fc, f, t, field_length=ln)
with arcpy.da.InsertCursor(out_fc, ["SHAPE@", "LegacyReach", "ReachName", "DownstreamGage", "UpstreamGages", "ReachType", "LengthKm", "TraceStatus"]) as ic:
    for l, nm, dn, ups, rt, geom, st in rows:
        ic.insertRow([geom, l, nm, dn, " ".join(map(str, ups)), rt, round(geom.length / 1000.0, 1) if geom else None, st[:200]])
for l, nm, dn, ups, rt, geom, st in rows:
    print(f"{l:3} {nm[:24]:24} {dn:9} up {' '.join(map(str, ups)):27} {rt:16} {(geom.length/1000 if geom else 0):7.1f} km  {st}")
