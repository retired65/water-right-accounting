"""Draft review table for WD01 stations that network mode places by legacy reach because they have no node (ArcGIS Pro Python).

Usage: offgraph_station_table.py <offgraph.csv> <UpperSnake.gdb> <graphml> <rights_summary.xlsx> <WaterRightPods.csv> <out.csv> [legacy reach FC]
For each station: an existing node with a similar name (a site-ID station number, e.g. DIV_9607 Teton Irrigation), POD coordinates
through the 2012 rights summary (station -> water rights -> WaterRightPods points) or a diversion-name match in WD01, the distance from
that point to the station's legacy reach line (NHD trace) and to the nearest accounting river edge, the gain reach that edge is in, and a
proposed action."""
import arcpy, csv, os, re, sys, zipfile, difflib, collections
import xml.etree.ElementTree as ET
OFF, GDB, GML, XLSX, PODS, OUT = sys.argv[1:7]
LEG_FC = sys.argv[7] if len(sys.argv) > 7 else os.path.join(GDB, "LegacyReaches_snake_wd01_2011_fullNHD")
nodes_fc, edges_fc = os.path.join(GDB, "AccountingNodes"), os.path.join(GDB, "AccountingReaches")
sr = arcpy.Describe(nodes_fc).spatialReference

ABBR = {"R": "RIVER", "CNL": "CANAL", "CN": "CANAL", "IRRIG": "IRRIGATION", "IRR": "IRRIGATION", "POWR": "POWER", "TETN": "TETON",
        "XCUT": "CROSSCUT", "PMP": "PUMP", "PMPS": "PUMPS", "PU": "PUMP", "BREWNG": "BREWING", "GR": "GROVE", "RESERV": "RESERVATION",
        "MISC": "MISCELLANEOUS", "VY": "VALLEY", "N": "NORTH", "S": "SOUTH", "#": ""}
def norm(s):
    s = re.sub(r"\(\w+\)", " ", (s or "").upper()); s = re.sub(r"[^A-Z0-9 ]", " ", s)
    return " ".join(ABBR.get(t, t) for t in s.split() if ABBR.get(t, t))
def tag(s):
    m = re.search(r"\((\d+)([A-Z])\)?", s or "") or re.search(r"\((\d+)([A-Z])", s or "")
    return (int(m.group(1)), m.group(2)) if m else None

off = list(csv.DictReader(open(OFF, encoding="utf-8")))
dpl_stations = {int(r["Station"]) for r in off}

# graph: node -> derived reach (graphml), node positions and names (gdb)
ns = {"g": "http://graphdrawing.org/xmlns"}
node_reach = {}
for n in ET.parse(GML).getroot().find("g:graph", ns).findall("g:node", ns):
    d = {x.get("key"): x.text for x in n.findall("g:data", ns)}
    if d.get("d_ongraph") != "false": node_reach[n.get("id")] = int(d.get("d_reach") or 0)
nodes = {}
with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "NodeName", "StationOrGageId", "SHAPE@XY", "NodeSubtype"], "BasinId = 'snake_wd01' AND (IsActive = 1 OR IsActive IS NULL)") as c:
    for nid, nm, st, xy, sub in c: nodes[nid] = (nm or "", int(st or 0), xy, sub)
river_edges = []
with arcpy.da.SearchCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "SHAPE@"], "BasinId = 'snake_wd01' AND (IsActive = 1 OR IsActive IS NULL)") as c:
    for eid, f, t, sub, shp in c:
        if sub in (1, 2) and shp: river_edges.append((eid, f, t, shp))
legacy_line = {}
if arcpy.Exists(LEG_FC):
    with arcpy.da.SearchCursor(LEG_FC, ["LegacyReach", "SHAPE@"]) as c:
        for lr, shp in c:
            if shp: legacy_line[int(lr)] = shp

# rights crosswalk: station -> water right numbers (2012 summary)
z = zipfile.ZipFile(XLSX)
ss = [re.sub(r"<[^>]+>", "", m) for m in re.findall(r"<si>(.*?)</si>", z.read("xl/sharedStrings.xml").decode("utf-8"), re.S)]
rights = collections.defaultdict(set)
for row in re.findall(r"<row [^>]*>(.*?)</row>", z.read("xl/worksheets/sheet1.xml").decode("utf-8"), re.S)[1:]:
    cells = {c: (ss[int(v)] if 't="s"' in a else v) for c, a, v in re.findall(r'<c r="([A-Z]+)\d+"([^>]*)>(?:<f>.*?</f>)?<v>(.*?)</v>', row)}
    if cells.get("A", "").isdigit() and cells.get("C"): rights[int(cells["A"])].add(cells["C"].strip())

# PODs: by water right number, and WD01 PODs by diversion name
want = {r for st in dpl_stations for r in rights.get(st, ())}
pods_by_right = collections.defaultdict(list); wd01 = []
with open(PODS, encoding="utf-8-sig", newline="") as f:
    for r in csv.DictReader(f):
        try: xy = (float(r["X"]), float(r["Y"]))
        except (TypeError, ValueError): continue
        wr = (r["WaterRightNumber"] or "").strip()
        if wr in want: pods_by_right[wr].append((xy, r["DiversionName"] or "", r["Source"] or ""))
        if (r["WaterDistrictNumber"] or "").strip() == "01" and "GROUND" not in (r["Source"] or "").upper() and r["DiversionName"]:
            wd01.append((xy, r["DiversionName"], r["WaterRightNumber"], r["Source"] or ""))

def pt(xy): return arcpy.PointGeometry(arcpy.Point(*xy), sr)
def nearest_edge(xy):
    p = pt(xy); best = None
    for eid, f, t, shp in river_edges:
        d = shp.distanceTo(p)
        if best is None or d < best[0]: best = (d, eid, t)
    return best

out = []
for r in off:
    st = int(r["Station"]); name = r["Name"]; lr = int(r["LegacyReach"]); eng = int(r["EngineReach"]); n_name = norm(name)
    # 1. existing node with a similar name and a station number that is not a legacy station
    cand = []
    for nid, (nm, nst, xy, sub) in nodes.items():
        if nst in dpl_stations or 13000000 <= nst <= 13999999 and nst != 0: continue
        sc = difflib.SequenceMatcher(None, n_name, norm(nm)).ratio()
        if sc >= 0.72: cand.append((sc, nid, nm, nst, xy))
    cand.sort(reverse=True)
    # 2. POD coordinates through the rights crosswalk, else a WD01 diversion-name match
    pods = [p for w in rights.get(st, ()) for p in pods_by_right.get(w, [])]
    src = f"rights {','.join(sorted(rights.get(st, ())))}" if pods else ""
    if not pods:
        nm_hits = sorted(((difflib.SequenceMatcher(None, n_name, norm(dn)).ratio(), (xy, dn, wr)) for xy, dn, wr, so in wd01), reverse=True)[:3]
        pods = [(h[1][0], h[1][1], "") for h in nm_hits if h[0] >= 0.8]
        if pods: src = f"WD01 POD name match '{nm_hits[0][1][1]}' ({nm_hits[0][1][2]})"
    line = legacy_line.get(lr)
    chosen = None
    if pods:
        chosen = min(pods, key=lambda p: line.distanceTo(pt(p[0])) if line else 0.0)[0]
    d_leg = round(line.distanceTo(pt(chosen))) if (chosen and line) else None
    ne = nearest_edge(chosen) if chosen else None
    join_reach = node_reach.get(ne[2]) if ne else None
    # 3. proposed action
    t = tag(name)
    if "MISC" in name.upper(): action = "leave off graph: aggregate of small diversions, no single point"
    elif st == 13049561: action = "leave off graph: accounting split of the Crosscut head (DiversionDerivations)"
    elif cand and cand[0][0] >= 0.8: action = f"renumber existing node {cand[0][1]} ({cand[0][2]}, station {cand[0][3]}) to {st}"
    elif t and t[1] != "A" and not pods: action = f"combined-canal secondary {t[0]}{t[1]}: node on its main canal's branch, or leave off"
    elif chosen and d_leg is not None and d_leg <= 1500: action = "add diversion node at POD + junction/branch to the river"
    elif chosen: action = "review: POD found but far from its legacy reach line" if d_leg is not None else "add at POD (no legacy reach line to check)"
    elif cand: action = f"review: possible existing node {cand[0][1]} ({cand[0][2]})"
    else: action = "review: no POD or node found; place from your map"
    out.append(dict(Station=st, Name=name, LegacyReach=lr, LegacyReachName=r["LegacyReachName"], EngineReach=eng, Div2011AF=r["Div2011AF"],
                    ExistingNodeMatch=f"{cand[0][1]} '{cand[0][2]}' st {cand[0][3]} ({cand[0][0]:.2f})" if cand else "",
                    PodSource=src, PodCount=len(pods), PodX=round(chosen[0], 1) if chosen else "", PodY=round(chosen[1], 1) if chosen else "",
                    DistToLegacyReachM=d_leg if d_leg is not None else "", NearestRiverEdge=ne[1] if ne else "", DistToEdgeM=round(ne[0]) if ne else "",
                    WouldJoinReach=join_reach if join_reach is not None else "", Action=action))
with open(OUT, "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(out[0].keys())); w.writeheader(); w.writerows(out)
for o in out:
    print(f"{o['Station']} {o['Name'][:17]:17} L{o['LegacyReach']:<2} E{o['EngineReach']:<2} div {o['Div2011AF']:>7} | pods {o['PodCount']:2} dLeg {str(o['DistToLegacyReachM']):>6} edge {str(o['DistToEdgeM']):>6} joins {str(o['WouldJoinReach']):>3} | {o['Action'][:80]}")
