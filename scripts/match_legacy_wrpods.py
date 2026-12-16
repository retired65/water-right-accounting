"""Match Legacy_WRPODs rows (UpperSnake.gdb) to IDWR right numbers. Dry run writes a CSV; --write adds/fills fields in the gdb.

A legacy WaterRightID is one legacy right; its rows are the PODs/diversions it serves. The legacy right is found in the yearly Fortran
rights files by rate (RateLimit) at the stations of its rows (or by a rate unique in the file), which gives its priority; the IDWR
rights at that station and priority (rights_ledger/idwr_rights.csv) give the right number(s), preferring an equal current rate.
Run with ArcGIS Pro's Python: python scripts/match_legacy_wrpods.py [--write]
"""
import arcpy, csv, math, os, re, sys, collections
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; FC = GDB + "/Legacy_WRPODs"
LED = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
SNAKE = r"D:/Data/SnakeRiver"
RTS = ["2011/SNKWRA.RTS", "2010/SNKWRAfinal2010.RTS", "2009/SNKWRA.RTS", "2008/SNKWRA.RTS", "2007/SNKA07.RTS", "2006/SNKA06.RTS", "2005/SNKA05.RTS",
       "2004/SNKA04.RTS;1", "2003/SNKA03.RTS", "2002/SNKA02.RTS", "2001/SNKA01.RTS", "2000/SNKA2000.RTS", "1998/SNKA98.RTS", "95to97/SNKA96.RTS"]

nodes = [(r[0], str(int(float(r[1]))) if str(r[1] or "").strip() not in ("", "None") else "", r[2][0], r[2][1]) for r in arcpy.da.SearchCursor(GDB + "/AccountingNodes", ["NodeId", "StationOrGageId", "SHAPE@XY"])]
def near(x, y):
    n = min(nodes, key=lambda n: (n[2] - x) ** 2 + (n[3] - y) ** 2); return n, math.dist((x, y), n[2:])

# legacy lines: (station, priority, rate) from every file, newest first
leg = []
for rel in RTS:
    p = os.path.join(SNAKE, rel)
    if not os.path.exists(p): continue
    for line in open(p, encoding="latin-1"):
        t = line.split()
        if len(t) >= 3 and re.fullmatch(r"\d{8}", t[0]):
            try: leg.append((t[2], f"{t[0][:4]}-{t[0][4:6]}-{t[0][6:]}", int(t[1]) / 1000.0, rel.split("/")[0]))
            except ValueError: pass

idwr = collections.defaultdict(list)   # (station, priority) -> [(wr, rate)]
for r in csv.DictReader(open(os.path.join(LED, "idwr_rights.csv"), encoding="utf-8")):
    for st in r["LinkedStation"].split(";"):
        if st: idwr[(st, r["Priority"])].append((r["WaterRight"], float(r["RateCfs"] or 0)))
by_pri = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(LED, "idwr_rights.csv"), encoding="utf-8")): by_pri[r["Priority"]].append((r["WaterRight"], float(r["RateCfs"] or 0), r["LinkedStation"]))

# combined groups and canal rollups: a right filed at one member serves the others
import json
bj = json.load(open(os.path.join(REPO, "basins", "snake_wd01", "basin.json"), encoding="utf-8-sig"))
grp = collections.defaultdict(set)
for g in bj.get("CombinedGroups", []): grp[g["GroupNum"]].add(str(g["StationId"]))
partners = collections.defaultdict(set)
for mem in grp.values():
    for s_ in mem: partners[s_] |= mem
for a_, b_ in bj.get("CanalRollups", {}).items(): partners[str(a_)].add(str(b_)); partners[str(b_)].add(str(a_))
def expand(st): return set(st) | {p for s_ in st for p in partners.get(s_, ())}

pod_by_pri = collections.defaultdict(list)   # priority -> [(wr, rate, [xy...])]
_tmp = collections.defaultdict(lambda: [0.0, set(), ""])
for r in csv.DictReader(open(sys.argv[sys.argv.index("--pods") + 1] if "--pods" in sys.argv else r"C:/Users/gdnewton/Downloads/WaterRightPods.csv", encoding="utf-8-sig")):
    if r["WaterDistrictNumber"].strip() != "01" or "GROUND" in (r["Source"] or "").upper(): continue
    m = re.match(r"(\d{4})/(\d{2})/(\d{2})", r["PriorityDate"] or "")
    if not m: continue
    k = re.sub(r"\s+", "", r["WaterRightNumber"]).upper(); t = _tmp[k]
    t[2] = f"{m.group(1)}-{m.group(2)}-{m.group(3)}"
    try: t[0] = float(r["OverallMaxDiversionRate"] or 0); t[1].add((float(r["X"]), float(r["Y"])))
    except ValueError: pass
for k, (rt, xys, pr) in _tmp.items(): pod_by_pri[pr].append((k, rt, list(xys)))
rowxy = collections.defaultdict(list)
rows = collections.defaultdict(list)
for oid, wid, did, rate, xy in arcpy.da.SearchCursor(FC, ["OBJECTID", "WaterRightID", "DiversionID", "RateLimit", "SHAPE@XY"]):
    n, d = near(*xy); rows[wid].append((oid, did, rate or 0.0, n[1], n[0], d)); rowxy[wid].append(xy)

def eq(a, b): return abs(a - b) <= max(0.005, 0.002 * max(a, b))
result = {}
for wid, rs in rows.items():
    rate = max(r[2] for r in rs); stns = expand({r[3] for r in rs if r[3]})
    cand = [l for l in leg if eq(l[2], rate) and l[0] in stns]; how = "rate at own station"
    if not cand:
        allr = {(l[0], l[1]) for l in leg if eq(l[2], rate)}
        if len(allr) == 1: cand = [l for l in leg if eq(l[2], rate)]; how = "rate unique in legacy files"
    keys = list(dict.fromkeys((c[0], c[1]) for c in cand))
    if not keys:
        # no legacy line: an IDWR right with that current rate whose linked station is one of the rows' stations
        hits = [(w, r_, s) for pr, lst in by_pri.items() for (w, r_, s) in lst if eq(r_, rate) and set(s.split(";")) & stns]
        if len(hits) == 1: result[wid] = (hits[0][0], "", hits[0][1], "IDWR rate at row station (no legacy line)"); continue
        result[wid] = ("", "", 0.0, "unmatched"); continue
    if len(keys) > 1: how += f"; {len(keys)} legacy candidates, first used"
    st, pr = keys[0]
    ws = idwr.get((st, pr), [])
    exact = [w for w in ws if eq(w[1], rate)]
    if exact: result[wid] = (exact[0][0], pr, exact[0][1], how + "; IDWR rate equal")
    elif ws: result[wid] = ("; ".join(w[0] for w in ws), pr, sum(w[1] for w in ws), how + "; IDWR rights at station+priority (rate differs)")
    else:
        alt = [w for w in by_pri.get(pr, []) if eq(w[1], rate)]
        part = [w for w in by_pri.get(pr, []) if set(w[2].split(";")) & expand({st} | stns)]
        nearp = [w for w in pod_by_pri.get(pr, []) if any(math.dist(xy, q) <= 1500 for q in rowxy[wid] for xy in w[2])]
        if len(alt) == 1: result[wid] = (alt[0][0], pr, alt[0][1], how + "; IDWR same priority and rate, other station")
        elif part: result[wid] = ("; ".join(w[0] for w in part), pr, sum(w[1] for w in part), how + "; IDWR same priority at a partner station")
        elif nearp:
            ex = [w for w in nearp if eq(w[1], rate)]
            pick = ex[:1] or nearp
            result[wid] = ("; ".join(w[0] for w in pick), pr, sum(w[1] for w in pick), how + "; IDWR same priority, POD within 1.5 km" + (" and rate equal" if ex else ""))
        else: result[wid] = ("", pr, 0.0, how + "; no IDWR right at station+priority")

# last resort for rights still without a number: an IDWR right of equal rate with a POD within 1.5 km of a row (any priority)
allpods = [w for lst in pod_by_pri.values() for w in lst]
for wid, rs in rows.items():
    if result[wid][0]: continue
    rate = max(r[2] for r in rs)
    if rate <= 0: continue
    hit = [(w, pr) for pr, lst in pod_by_pri.items() for w in lst if eq(w[1], rate) and any(math.dist(xy, q) <= 1500 for q in rowxy[wid] for xy in w[2])]
    if len(hit) == 1: result[wid] = (hit[0][0][0], hit[0][1], hit[0][0][1], (result[wid][3] + "; " if result[wid][3] != "unmatched" else "") + "IDWR equal rate, POD within 1.5 km")
    elif len(hit) > 1: result[wid] = ("; ".join(h[0][0] for h in hit), "", 0.0, f"AMBIGUOUS: {len(hit)} IDWR rights of equal rate with a POD within 1.5 km")

out = os.path.join(LED, "legacy_wrpods_match.csv")
with open(out, "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["OBJECTID", "LegacyWaterRightID", "DiversionID", "RateLimit", "NearestNode", "NodeStation", "NodeDistM", "IDWR_WR", "IDWR_Priority", "IDWR_RateCfs", "IDWR_Match"])
    for wid, rs in sorted(rows.items(), key=lambda kv: kv[0] or 0):
        m = result[wid]
        for oid, did, rate, st, nid, d in rs: w.writerow([oid, wid, did, rate, nid, st, f"{d:.0f}", m[0], m[1], f"{m[2]:.3f}", m[3]])
ct = collections.Counter(m[3].split(";")[0] + (" / " + m[3].split("; ")[-1] if ";" in m[3] else "") for m in result.values())
print(f"{len(rows)} legacy WaterRightIDs, {sum(len(v) for v in rows.values())} rows"); [print(f"  {n:4d}  {k}") for k, n in ct.most_common()]
print("wrote", out)

if "--write" in sys.argv:
    have = {f.name for f in arcpy.ListFields(FC)}
    for name, typ, ln in (("IDWR_WR", "TEXT", 250), ("IDWR_Priority", "TEXT", 10), ("IDWR_RateCfs", "DOUBLE", None), ("IDWR_Match", "TEXT", 120)):
        if name not in have: arcpy.management.AddField(FC, name, typ, field_length=ln) if ln else arcpy.management.AddField(FC, name, typ)
    n = 0
    with arcpy.da.UpdateCursor(FC, ["WaterRightID", "IDWR_WR", "IDWR_Priority", "IDWR_RateCfs", "IDWR_Match"]) as cur:
        for r in cur:
            m = result.get(r[0])
            if m: cur.updateRow([r[0], m[0][:250], m[1], m[2], m[3][:120]]); n += 1
    print("updated", n, "rows in", FC)
