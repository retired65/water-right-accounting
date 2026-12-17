"""Review list: unexplained (and questionable) legacy right changes of 10 cfs or more, with each group's rate history across the
Fortran files, the current IDWR rights and their report links. Output: rights_ledger/review_list.csv"""
import csv, os, json, collections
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
rows.sort(key=lambda r: -abs(float(r["DeltaCfs"])))
out = os.path.join(LED, "review_list.csv")
with open(out, "w", newline="", encoding="utf-8") as fh:
    w = csv.DictWriter(fh, fieldnames=list(rows[0].keys())); w.writeheader(); w.writerows(rows)
print(len(rows), "changes to review ->", out)
print("with IDWR rights linked:", sum(1 for r in rows if r["IdwrRightsNow"]), "| by file year:", dict(sorted(collections.Counter(r["FileYear"] for r in rows).items())))
for r in rows[:15]: print(f"  {r['Station']} {r['Name'][:22]:22} {r['Priority']} {r['FileYear']} {r['Change']:12} {r['RateBefore']:>9} -> {r['RateAfter']:<9} now {r['IdwrRateNow']:>8}  {r['IdwrRightsNow'][:40]}")
