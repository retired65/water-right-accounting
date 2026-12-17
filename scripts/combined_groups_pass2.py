"""Second evidence pass for combined-group members with no POD of A's rights within 300 m:
(a) one of A's rights also linked to the member's station (2012 WD1 workbook site lists or POD links),
(b) one of A's rights has a POD within 1.5 km of the member's map node,
(c) one of A's rights names the member in its IDWR diversion names or owners (surname / distinctive word).
Updates basins/snake_wd01/combined_groups_review.csv (columns Pass2Evidence, Pass2Verdict)."""
import csv, os, re, sys, math, collections, json
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PODS = sys.argv[1] if len(sys.argv) > 1 else r"C:/Users/gdnewton/Downloads/WaterRightPods.csv"
rev_p = os.path.join(REPO, "basins/snake_wd01/combined_groups_review.csv")
rev = list(csv.DictReader(open(rev_p, encoding="utf-8")))
R = list(csv.DictReader(open(os.path.join(REPO, "basins/snake_wd01/rights_ledger/idwr_rights.csv"), encoding="utf-8")))
rights_at = collections.defaultdict(list)
for r in R:
    for s in r["LinkedStation"].split(";"):
        if s: rights_at[s].append(r)
N = {r["StationOrGageId"]: r for r in csv.DictReader(open(os.path.join(REPO, "basins/gis_export/snake_wd01_nodes.csv"), encoding="utf-8")) if r["SubtypeName"] == "Diversion" and r["StationOrGageId"]}
need = {r["WaterRight"] for row in rev for r in rights_at.get(row["A_Station"], [])}
pods, owners, dnames = collections.defaultdict(set), collections.defaultdict(set), collections.defaultdict(set)
for r in csv.DictReader(open(PODS, encoding="utf-8-sig")):
    w = re.sub(r"\s+", "", r["WaterRightNumber"]).upper()
    if w not in need: continue
    try: pods[w].add((float(r["X"]), float(r["Y"])))
    except ValueError: pass
    owners[w].add(r["Owner"].upper()); dnames[w].add(r["DiversionName"].upper())
STOP = {"PUMP", "PMP", "PMPS", "CANAL", "CNL", "DITCH", "LATERAL", "LAT", "NORTH", "SOUTH", "EAST", "WEST", "THE", "AND", "CO", "INC", "IRR", "IRRIG", "SIPH", "NO", "SIDE", "S", "N", "E", "W"}
def words(name):
    return {w for w in re.findall(r"[A-Z]{3,}", name.upper()) if w not in STOP}
for row in rev:
    ev = []
    ar = rights_at.get(row["A_Station"], [])
    if row["Member"] in {s for r in ar for s in r["LinkedStation"].split(";")}:
        ev.append("A's right also linked to the member: " + ",".join(r["WaterRight"] for r in ar if row["Member"] in r["LinkedStation"].split(";")))
    nd = N.get(row["Member"])
    if nd:
        x, y = float(nd["LonX"]), float(nd["LatY"])
        near = sorted({(round(min(math.dist((x, y), p) for p in pods[r["WaterRight"]])), r["WaterRight"]) for r in ar if pods.get(r["WaterRight"])})
        near = [f"{w} {d} m" for d, w in near if d <= 1500]
        if near: ev.append("A's POD within 1.5 km: " + ", ".join(near[:4]))
    kw = words(row["MemberName"])
    hits = sorted({r["WaterRight"] for r in ar for k in kw if any(k in t for t in dnames[r["WaterRight"]] | owners[r["WaterRight"]])})
    if hits: ev.append(f"A's right names {'/'.join(sorted(kw))}: " + ",".join(hits[:5]))
    row["Pass2Evidence"] = " | ".join(ev)
    if row["Verdict"].startswith("keep"): row["Pass2Verdict"] = "keep (POD at member)"
    elif ev: row["Pass2Verdict"] = "keep (pass 2 evidence)"
    elif not ar: row["Pass2Verdict"] = "check: A has no linked rights"
    else: row["Pass2Verdict"] = "check: no evidence found; see the right reports"
with open(rev_p, "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(rev[0])); w.writeheader(); w.writerows(rev)
print(collections.Counter(r["Pass2Verdict"] for r in rev))
for r in rev:
    if r["Verdict"].startswith("check: no POD"): print(f"  {r['Tag']:4} {r['MemberName'][:14]:14} -> {r['Pass2Verdict'][:30]:30} {r['Pass2Evidence'][:110]}")
