"""Snake WD01 station registry: what each station number meant in each year.
Per station and year: .DPL name, reach and combined-group tag; HST record types (D diversion, F flow, R reservoir, E exchange well, ...);
map node(s) carrying the number; IDWR rights linked to it (rights_ledger/idwr_rights.csv).
Flags: name changed to an unrelated name (possible reuse), same name under another number (renumbering), number on several map nodes,
number with HST records but no .DPL entry, .DPL number with no map node.
Outputs: basins/snake_wd01/station_registry.csv (station x year) and station_registry_flags.csv"""
import csv, glob, os, re, collections
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
D = r"D:/Data/SnakeRiver"
SKIP = re.compile(r"prelim|copy|usgs|tape|asof", re.I)
def pick(year_dir, ext):
    fs = [f for f in glob.glob(os.path.join(year_dir, "*" + ext)) + glob.glob(os.path.join(year_dir, "*" + ext.lower())) if not SKIP.search(os.path.basename(f))]
    return sorted(set(fs))[0] if fs else None
years = {}
for yd in sorted(glob.glob(os.path.join(D, "*"))):
    y = os.path.basename(yd)
    if re.fullmatch(r"\d{4}", y): years[y] = yd
years["1996"] = os.path.join(D, "95to97")
clean = lambda s: re.sub(r"\s+", " ", re.sub(r"\(\d+[A-Z]\)|[^A-Z0-9 ]", "", s.upper())).strip()
reg = collections.defaultdict(dict)   # (station, year) -> fields
stale = set()
prev_dpl = None
for y, yd in sorted(years.items()):
    dpl = pick(yd, ".DPL"); hst = pick(yd, ".HST")
    if dpl:
        txt = open(dpl, encoding="latin-1").read()
        if prev_dpl == txt: stale.add(y)
        prev_dpl = txt
        for line in txt.splitlines():
            m = re.match(r"\s*(\d{8})\s+(\d+)\s+\d+\s+(.*?)\s*$", line)
            if m:
                t = re.search(r"\((\d+[A-Z])\)", m.group(3))
                reg[(m.group(1), y)].update(name=m.group(3).strip(), reach=m.group(2), group=t.group(1) if t else "")
    if hst:
        types = collections.defaultdict(set)
        for line in open(hst, encoding="latin-1"):
            if len(line) > 9 and line[:8].isdigit() and line[8].isalpha(): types[line[:8]].add(line[8])
        for s, ts in types.items(): reg[(s, y)]["hst"] = "".join(sorted(ts))
nodes = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(REPO, "basins/gis_export/snake_wd01_nodes.csv"), encoding="utf-8")):
    if r["StationOrGageId"]: nodes[r["StationOrGageId"]].append(f"{r['NodeId']}:{r['SubtypeName']}:{r['NodeName']}")
rights = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(REPO, "basins/snake_wd01/rights_ledger/idwr_rights.csv"), encoding="utf-8")):
    for s in r["LinkedStation"].split(";"):
        if s: rights[s].append(r["WaterRight"])
out = os.path.join(REPO, "basins/snake_wd01/station_registry.csv")
stations = sorted({s for s, _ in reg})
with open(out, "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["Station", "Year", "StaleCopyOfPreviousYear", "DplName", "DplReach", "GroupTag", "HstRecordTypes", "MapNodes", "LinkedRights"])
    for s in stations:
        for y in sorted(years):
            v = reg.get((s, y))
            if v: w.writerow([s, y, "Y" if y in stale else "", v.get("name", ""), v.get("reach", ""), v.get("group", ""), v.get("hst", ""), " | ".join(nodes.get(s, [])), "; ".join(rights.get(s, [])[:12])])
flags = []
by_name = collections.defaultdict(set)
for (s, y), v in reg.items():
    if v.get("name"): by_name[clean(v["name"])].add(s)
for s in stations:
    nm = collections.OrderedDict()
    for y in sorted(years):
        v = reg.get((s, y), {})
        if v.get("name"): nm.setdefault(clean(v["name"]), []).append(y)
    ks = list(nm)
    for a, b in zip(ks, ks[1:]):
        if not set(a.split()) & set(b.split()): flags.append((s, "name changed to an unrelated name (possible reuse)", f"{a} ({nm[a][0]}-{nm[a][-1]}) -> {b} ({nm[b][0]}-{nm[b][-1]})"))
    if len(nodes.get(s, [])) > 1: flags.append((s, "number on several map nodes", " | ".join(nodes[s])))
    hy = [y for y in sorted(years) if reg.get((s, y), {}).get("hst") and not reg.get((s, y), {}).get("name")]
    dy = [y for y in sorted(years) if reg.get((s, y), {}).get("name")]
    if dy and not nodes.get(s) and dy[-1] >= "2008": flags.append((s, ".DPL station with no map node", f"{reg[(s, dy[-1])]['name']} (last {dy[-1]})"))
    if hy and not dy and "D" in "".join(reg[(s, y)]["hst"] for y in hy) and not nodes.get(s): flags.append((s, "diversion records but never on a .DPL and no map node", ",".join(hy[:6])))
for n, ss in by_name.items():
    if len(ss) > 1 and len(n) > 3: flags.append((";".join(sorted(ss)), "same name under several numbers (renumbering?)", n))
fo = os.path.join(REPO, "basins/snake_wd01/station_registry_flags.csv")
with open(fo, "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["Station", "Flag", "Detail"]); w.writerows(sorted(flags, key=lambda r: (r[1], r[0])))
print(len(stations), "station numbers,", len(reg), "station-years ->", out)
print("stale year copies:", ",".join(sorted(stale)))
c = collections.Counter(f[1] for f in flags); [print(f"  {n:4d}  {k}") for k, n in c.most_common()]
