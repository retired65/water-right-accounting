"""Snake WD01 water-right ledger, step 1: link the legacy rights files to IDWR right numbers.

Inputs
  - statewide IDWR POD export (WaterRightPods.csv): current rights, rates, owners, POD locations (IDTM)
  - D:/Data/Snake/2012-08-22 Sorted WaterRightsSummary.xlsx: WD1 rights by legacy site id (station), 2012
  - yearly Fortran rights files D:/Data/SnakeRiver/<year>/*.RTS (flow rights by priority and station, rate x1000)
  - basins/gis_export/snake_wd01_nodes.csv: model nodes (station ids, IDTM coordinates)

Outputs (basins/snake_wd01/rights_ledger/)
  - idwr_rights.csv     one row per IDWR right number in WD01 (surface water): current record + the station it is linked to
  - legacy_groups.csv   every legacy (year, station, priority) group with the IDWR rights at that station and priority
  - legacy_changes.csv  year-to-year changes in the legacy files (rate changes, groups added/removed)
  - summary.txt

Run with a Python that has openpyxl (ArcGIS Pro's arcgispro-py3 does):
  python scripts/build_rights_ledger.py C:/Users/.../WaterRightPods.csv
"""
import csv, glob, math, os, re, sys, collections

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
PODS = sys.argv[1] if len(sys.argv) > 1 else r"C:/Users/gdnewton/Downloads/WaterRightPods.csv"
WORKBOOK = r"D:/Data/Snake/2012-08-22 Sorted WaterRightsSummary.xlsx"
SNAKE = r"D:/Data/SnakeRiver"
NODES = os.path.join(REPO, "basins", "gis_export", "snake_wd01_nodes.csv")
POD_LINK_M = 300.0
# legacy rights files by water year; 2015-2025 are byte-identical copies of the 2005 file and are left out
RTS_FILES = {1996: "95to97/SNKA96.RTS", 1998: "1998/SNKA98.RTS", 2000: "2000/SNKA2000.RTS", 2001: "2001/SNKA01.RTS",
             2002: "2002/SNKA02.RTS", 2003: "2003/SNKA03.RTS", 2004: "2004/SNKA04.RTS;1", 2005: "2005/SNKA05.RTS",
             2006: "2006/SNKA06.RTS", 2007: "2007/SNKA07.RTS", 2008: "2008/SNKWRA.RTS", 2009: "2009/SNKWRA.RTS",
             2010: "2010/SNKWRAfinal2010.RTS", 2011: "2011/SNKWRA.RTS"}

def norm_wr(s): return re.sub(r"\s+", "", s or "").upper()
def pdate(s):
    m = re.match(r"(\d{4})/(\d{2})/(\d{2})", s or "")
    return f"{m.group(1)}-{m.group(2)}-{m.group(3)}" if m else ""

# --- model nodes with a station id
nodes = []
for r in csv.DictReader(open(NODES, encoding="utf-8")):
    try: nodes.append((r["NodeId"], r["StationOrGageId"], r["SubtypeName"], float(r["LonX"]), float(r["LatY"])))
    except ValueError: pass
div_nodes = [n for n in nodes if n[2] == "Diversion" and n[1]]

def nearest_div(x, y):
    best = min(div_nodes, key=lambda n: (n[3] - x) ** 2 + (n[4] - y) ** 2)
    return best, math.dist((x, y), (best[3], best[4]))

# --- IDWR rights (WD01, not ground water)
idwr = {}
for r in csv.DictReader(open(PODS, encoding="utf-8-sig")):
    if r["WaterDistrictNumber"].strip() != "01" or "GROUND" in (r["Source"] or "").upper(): continue
    wr = norm_wr(r["WaterRightNumber"])
    d = idwr.setdefault(wr, {"wr": wr, "status": r["Status"].strip(), "basis": r["Basis"].strip(), "priority": pdate(r["PriorityDate"]),
                             "owner": r["Owner"].strip(), "rate": r["OverallMaxDiversionRate"].strip(), "volume": r["OverallMaxDiversionVolume"].strip(),
                             "source": r["Source"].strip(), "tributary_of": r["TributaryOf"].strip(), "uses": r["Uses"].strip(),
                             "right_id": r["RightID"].strip(), "report": r["WRReport"].strip(), "docs": r["WRDocs"].strip(),
                             "div_names": set(), "pods": set(), "pod_nodes": set()})
    if r["DiversionName"].strip(): d["div_names"].add(r["DiversionName"].strip())
    try:
        x, y = float(r["X"]), float(r["Y"])
        if (x, y) in d["pods"]: continue
        d["pods"].add((x, y))
        n, dist = nearest_div(x, y)
        if dist <= POD_LINK_M: d["pod_nodes"].add(f"{n[0]}({n[1]},{dist:.0f}m)")
    except ValueError: pass

# --- 2012 workbook: right number -> legacy site ids
wb_sites = collections.defaultdict(set); wb_rows = []
try:
    import openpyxl
    ws = openpyxl.load_workbook(WORKBOOK, read_only=True, data_only=True).worksheets[0]
    for i, row in enumerate(ws.iter_rows(values_only=True)):
        if i == 0 or not row[2]: continue
        wr = norm_wr(str(row[2])); site = str(row[0]).strip()
        wb_sites[wr].add(site)
        wb_rows.append((site, row[1], wr, f"{int(row[5]):04d}-{int(row[3]):02d}-{int(row[4]):02d}" if row[5] else "", row[6], row[10]))
except ImportError:
    print("openpyxl not available: the 2012 workbook links are skipped")

def pod_station(d):
    st = sorted({re.match(r".*\((\d*),", p).group(1) for p in d["pod_nodes"]} - {""})
    return st

for d in idwr.values():
    ws_ = sorted(wb_sites.get(d["wr"], ()))
    ps = pod_station(d)
    if ws_: d["station"], d["link"] = ";".join(ws_), "workbook2012" + ("+pod" if set(ws_) & set(ps) else "")
    elif ps: d["station"], d["link"] = ";".join(ps), f"pod<= {POD_LINK_M:.0f}m"
    else: d["station"], d["link"] = "", "unlinked"

# --- legacy rights files
legacy = {}   # year -> {(station, priority): rate}
for yr, rel in RTS_FILES.items():
    p = os.path.join(SNAKE, rel)
    if not os.path.exists(p): continue
    # a station+priority bundle's rate = the largest total of its lines in force on any one day: lines can be seasonal pieces of one
    # right (2008+ files carry start/end day-of-year columns, e.g. 21-12922's 600/500/600/500/171 cfs schedule), not rights to add up
    pieces = collections.defaultdict(list)
    for line in open(p, encoding="latin-1"):
        t = line.split()
        if len(t) < 3 or not re.fullmatch(r"\d{8}", t[0]): continue
        try:
            rate = int(t[1]) / 1000.0
            d0, d1 = (int(t[6]), int(t[7])) if len(t) >= 8 else (0, 0)
        except ValueError: continue
        pieces[(t[2], f"{t[0][:4]}-{t[0][4:6]}-{t[0][6:]}")].append((rate, d0, d1))
    g = collections.Counter()
    for k, ps in pieces.items():
        if all(d0 == 0 and d1 == 0 for _, d0, d1 in ps): g[k] = sum(r for r, _, _ in ps); continue
        def on(d, d0, d1): return True if d0 == 0 and d1 == 0 else (d0 <= d <= d1 if d0 <= d1 else (d >= d0 or d <= d1))
        g[k] = max(sum(r for r, d0, d1 in ps if on(d, d0, d1)) for d in range(1, 367))
    legacy[yr] = g

by_stn_pri = collections.defaultdict(list)
for d in idwr.values():
    for st in d["station"].split(";"):
        if st: by_stn_pri[(st, d["priority"])].append(d)

def fnum(s):
    try: return float(s)
    except ValueError: return 0.0

os.makedirs(OUT, exist_ok=True)
with open(os.path.join(OUT, "idwr_rights.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["WaterRight", "Status", "Basis", "Priority", "RateCfs", "VolumeAf", "Owner", "Source", "TributaryOf", "Uses", "LinkedStation", "LinkMethod",
                "PodNodes", "DiversionNames", "PodCount", "InLegacy2011", "RightID", "Report", "Docs"])
    for d in sorted(idwr.values(), key=lambda d: (d["priority"], d["wr"])):
        inleg = any(legacy.get(2011, {}).get((st, d["priority"])) for st in d["station"].split(";") if st)
        w.writerow([d["wr"], d["status"], d["basis"], d["priority"], d["rate"], d["volume"], d["owner"], d["source"], d["tributary_of"], d["uses"],
                    d["station"], d["link"], "; ".join(sorted(d["pod_nodes"])), "; ".join(sorted(d["div_names"])), len(d["pods"]), "Y" if inleg else "",
                    d["right_id"], d["report"], d["docs"]])

status_ct = collections.Counter()
with open(os.path.join(OUT, "legacy_groups.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["Year", "Station", "Priority", "LegacyRateCfs", "IdwrRights", "IdwrActiveRateCfs", "IdwrStatuses", "Match"])
    for yr in sorted(legacy):
        for (st, pr), rate in sorted(legacy[yr].items(), key=lambda kv: (kv[0][1], kv[0][0])):
            ds = by_stn_pri.get((st, pr), [])
            act = sum(fnum(d["rate"]) for d in ds if d["status"].lower() == "active")
            if not ds: m = "no IDWR right linked"
            elif abs(act - rate) <= max(0.01, 0.005 * rate): m = "equal"
            else: m = "rate differs"
            if yr == 2011: status_ct[m] += 1
            w.writerow([yr, st, pr, f"{rate:.3f}", "; ".join(d["wr"] for d in ds), f"{act:.3f}", "; ".join(sorted({d['status'] for d in ds})), m])

changes = []
yrs = sorted(legacy)
for a, b in zip(yrs, yrs[1:]):
    for k in sorted(set(legacy[a]) | set(legacy[b]), key=lambda k: (k[1], k[0])):
        ra, rb = legacy[a].get(k), legacy[b].get(k)
        if ra is None: changes.append((b, k[0], k[1], "", f"{rb:.3f}", "added"))
        elif rb is None: changes.append((b, k[0], k[1], f"{ra:.3f}", "", "removed"))
        elif abs(ra - rb) > 0.0005: changes.append((b, k[0], k[1], f"{ra:.3f}", f"{rb:.3f}", "rate changed"))
with open(os.path.join(OUT, "legacy_changes.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["Year", "Station", "Priority", "RateBefore", "RateAfter", "Change"]); w.writerows(changes)

# IDWR active surface rights linked to a station that no legacy 2011 group carries
linked_active = [d for d in idwr.values() if d["status"].lower() == "active" and d["station"]]
not_in_leg = [d for d in linked_active if not any(legacy.get(2011, {}).get((st, d["priority"])) for st in d["station"].split(";"))]
link_ct = collections.Counter(d["link"].split("+")[0] if d["link"].startswith("workbook") else d["link"] for d in idwr.values())
chg_ct = collections.Counter((c[0], c[5]) for c in changes)
lines = [f"IDWR WD01 surface rights in the POD export: {len(idwr)} ({sum(1 for d in idwr.values() if d['status'].lower()=='active')} active)",
         "Linked to a model station: " + ", ".join(f"{k} {v}" for k, v in link_ct.most_common()),
         f"Legacy files used: {', '.join(str(y) for y in yrs)} (2015-2025 files are copies of 2005; not used)",
         "2011 legacy groups (station, priority) vs IDWR active rights at that station and priority: " + ", ".join(f"{k} {v}" for k, v in status_ct.most_common()),
         f"Active IDWR rights linked to a station but with no 2011 legacy group at that station and priority: {len(not_in_leg)}",
         "Legacy year-to-year changes: " + "; ".join(f"{y} {c} {n}" for (y, c), n in sorted(chg_ct.items()))]
open(os.path.join(OUT, "summary.txt"), "w", encoding="utf-8").write("\n".join(lines) + "\n")
print("\n".join(lines))
