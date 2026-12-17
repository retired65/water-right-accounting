"""Review list: unexplained (and questionable) legacy right changes of 10 cfs or more, with each group's rate history across the
Fortran files, the current IDWR rights and their report links. Output: rights_ledger/review_list.csv"""
import csv, os, json, collections, math, re, sys
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LED = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
MIN_CFS = 10.0
names = json.load(open(os.path.join(REPO, "basins", "snake_wd01", "basin.json"), encoding="utf-8-sig")).get("StationNames", {})
series = collections.defaultdict(dict)
for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
    series[(r["Station"], r["Priority"])][r["Year"]] = float(r["LegacyRateCfs"])
idwr = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(LED, "idwr_rights.csv"), encoding="utf-8")):
    for st in r["LinkedStation"].split(";"):
        if st: idwr[(st, r["Priority"])].append(r)
f = lambda s: float(s or 0)
# candidates for rows with no linked right: IDWR rights of the same priority with a POD near the station's map node, or of the same priority
# and a rate equal to the legacy rate before or after the change (WD01, surface water)
PODS = sys.argv[1] if len(sys.argv) > 1 else r"C:/Users/gdnewton/Downloads/WaterRightPods.csv"
node_xy = {}
for r in csv.DictReader(open(os.path.join(REPO, "basins", "gis_export", "snake_wd01_nodes.csv"), encoding="utf-8")):
    if r["StationOrGageId"] and r["StationOrGageId"] not in node_xy:
        try: node_xy[r["StationOrGageId"]] = (float(r["LonX"]), float(r["LatY"]))
        except ValueError: pass
by_pri = collections.defaultdict(dict)   # priority -> wr -> [rate, owner, report, set of xy]
for r in csv.DictReader(open(PODS, encoding="utf-8-sig")):
    if r["WaterDistrictNumber"].strip() != "01" or "GROUND" in (r["Source"] or "").upper(): continue
    m = re.match(r"(\d{4})/(\d{2})/(\d{2})", r["PriorityDate"] or "")
    if not m: continue
    w = re.sub(r"\s+", "", r["WaterRightNumber"]).upper()
    d = by_pri[f"{m.group(1)}-{m.group(2)}-{m.group(3)}"].setdefault(w, [f(r["OverallMaxDiversionRate"]), r["Owner"].strip(), r["WRReport"].strip(), set()])
    try: d[3].add((float(r["X"]), float(r["Y"])))
    except ValueError: pass
# WR numbers noted in the clean unified rights file (legacy lines annotated with decree right numbers): station + priority -> numbers
cu = collections.defaultdict(set)
cu_p = os.path.join(REPO, "basins", "snake_wd01", "clean_unified.rts")
if os.path.exists(cu_p):
    for line in open(cu_p, encoding="utf-8"):
        t = line.split()
        m = re.search(r"WR=([^(]+)", line)
        if len(t) >= 3 and t[0].isdigit() and m:
            for w in m.group(1).split(";"):
                if w.strip(): cu[(t[2], f"{t[0][:4]}-{t[0][4:6]}-{t[0][6:]}")].add(w.strip())
def candidates(stn, pri, rates):
    out = []
    xy = node_xy.get(stn)
    for w, (rate, own, rep, pts) in by_pri.get(pri, {}).items():
        dist = min((math.dist(xy, p) for p in pts), default=1e9) if xy else 1e9
        if dist <= 1500: out.append((0, dist, w, rate, own, rep, f"POD {dist:.0f} m"))
        elif any(rt and abs(rate - rt) <= max(0.01, 0.005 * rt) for rt in rates): out.append((1, dist, w, rate, own, rep, "same priority and rate"))
    return sorted(out)[:6]
rows = []
for e in csv.DictReader(open(os.path.join(LED, "ledger_events.csv"), encoding="utf-8")):
    if not (e["Status"] == "unknown" or e["Status"].startswith("questionable")): continue
    if abs(f(e["RateAfter"]) - f(e["RateBefore"])) < MIN_CFS: continue
    if max(series[(e["Station"], e["Priority"])].values() or [0]) >= 10000: continue   # storage (cfs-days)
    key = (e["Station"], e["Priority"]); ws = idwr.get(key, [])
    hist = " | ".join(f"{y}:{v:g}" for y, v in sorted(series[key].items()))
    rows.append({"Station": e["Station"], "Name": names.get(e["Station"], ""), "Priority": e["Priority"], "FileYear": "after 2011 (IDWR now)" if e["Source"].startswith("IDWR") else e["Source"].split()[-1],
                 "Change": e["Change"], "RateBefore": e["RateBefore"], "RateAfter": e["RateAfter"], "DeltaCfs": f"{f(e['RateAfter']) - f(e['RateBefore']):+.2f}",
                 "Status": e["Status"], "LegacyHistory": hist, "IdwrRightsNow": "; ".join(f"{w['WaterRight']} {w['RateCfs']} cfs" for w in ws),
                 "IdwrRateNow": f"{sum(f(w['RateCfs']) for w in ws):.2f}" if ws else "", "Owners": "; ".join(sorted({w["Owner"] for w in ws}))[:120],
                 "Reports": " ".join(w["Report"] for w in ws if w["Report"]), "Decision": "", "EffectiveDate": "", "Notes": ""})
    if ws:
        noted = sorted(cu.get((e["Station"], e["Priority"]), set()) - {w["WaterRight"] for w in ws})
        rows[-1]["IdwrRightNumbers"] = "; ".join([w["WaterRight"] for w in ws] + noted)
        rows[-1]["Match"] = "linked" + (f" | also noted in clean_unified.rts: {', '.join(noted)}" if noted else "")
    else:
        c = candidates(e["Station"], e["Priority"], [f(e["RateBefore"]), f(e["RateAfter"])])
        noted = sorted(cu.get((e["Station"], e["Priority"]), set()))
        nums = list(dict.fromkeys(noted + [x[2] for x in c]))
        rows[-1]["IdwrRightNumbers"] = "; ".join(nums)
        parts = (["noted in clean_unified.rts: " + ", ".join(noted)] if noted else []) + ([ "candidates: " + "; ".join(f"{x[2]} {x[3]:g} cfs {x[4][:24]} ({x[6]})" for x in c)] if c else [])
        rows[-1]["Match"] = " | ".join(parts) if parts else "no IDWR right of that priority found"
        if c and not rows[-1]["Reports"]: rows[-1]["Reports"] = " ".join(x[5] for x in c if x[5])
rows.sort(key=lambda r: -abs(float(r["DeltaCfs"])))
out = os.path.join(LED, sys.argv[2] if len(sys.argv) > 2 else "review_list.csv")
with open(out, "w", newline="", encoding="utf-8") as fh:
    order = ["IdwrRightNumbers", "Match", "Station", "Name", "Priority", "FileYear", "Change", "RateBefore", "RateAfter", "DeltaCfs", "Status", "LegacyHistory", "IdwrRightsNow", "IdwrRateNow", "Owners", "Reports", "Decision", "EffectiveDate", "Notes"]
    w = csv.DictWriter(fh, fieldnames=order); w.writeheader(); w.writerows(rows)
print(len(rows), "changes to review ->", out)
print("linked:", sum(1 for r in rows if r["Match"].startswith("linked")), "| numbers from notes or candidates:", sum(1 for r in rows if not r["Match"].startswith(("linked", "no IDWR"))), "| none:", sum(1 for r in rows if r["Match"].startswith("no IDWR")), "| with IDWR rights linked:", sum(1 for r in rows if r["IdwrRightsNow"]), "| by file year:", dict(sorted(collections.Counter(r["FileYear"] for r in rows).items())))
for r in rows[:15]: print(f"  {r['Station']} {r['Name'][:22]:22} {r['Priority']} {r['FileYear']} {r['Change']:12} {r['RateBefore']:>9} -> {r['RateAfter']:<9} now {r['IdwrRateNow']:>8}  {r['IdwrRightsNow'][:40]}")
