"""Where and when the trailing-average lag does the most damage (WY2005-2011, current windows; centered = year-end reference).
Sign convention: diff = centered - trailing natural flow allocated.
  diff > 0 : the trailing lag UNDER-allocated natural flow (diverters charged storage they should not have been; reservoirs accrued too little)
  diff < 0 : the trailing lag OVER-allocated natural flow (phantom natural flow; the water really came from storage nobody was charged for)"""
import collections, csv, glob, os
import sys
SP = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))   # folder with l7_T/C_<year>_stn/_res/_sto.csv and win<N>_<year>_stn.csv
REPO = "C:/Users/gdnewton/Downloads/IdwrWaterAccounting"
kind, name = {}, {}
with open(f"{REPO}/basins/gis_export/snake_wd01_nodes.csv", encoding="utf-8-sig") as f:
    for r in csv.reader(f):
        if len(r) > 4: kind[r[0]] = r[4]; name[r[0]] = r[1]
def load(p):
    d = {}
    with open(p, encoding="utf-8-sig") as f:
        for r in csv.DictReader(f):
            d[(r["NodeId"], r["SimDate"])] = (float(r["NaturalFlowAllocAf"] or 0), float(r["StorageDrawAf"] or 0))
    return d
SEAS = {4: "Apr-Jun", 5: "Apr-Jun", 6: "Apr-Jun", 7: "Jul-Sep", 8: "Jul-Sep", 9: "Jul-Sep"}
grand = collections.defaultdict(lambda: [0.0, 0.0])          # (season, group) -> [under (+), over (-)]
canal = collections.defaultdict(lambda: collections.defaultdict(float))   # node -> season -> signed
month = collections.defaultdict(float)
years = []
for y in range(2005, 2012):
    pt, pc = f"{SP}/l7_T_{y}_stn.csv", f"{SP}/l7_C_{y}_stn.csv"
    if not (os.path.exists(pt) and os.path.exists(pc)): continue
    years.append(y); T, C = load(pt), load(pc)
    ys = collections.defaultdict(lambda: [0.0, 0.0])
    for k, (nt, _) in T.items():
        node, date = k; mth = int(date[5:7])
        if not (f"{y-1}-10-01" <= date <= f"{y}-09-30"): continue
        dv = C.get(k, (nt, 0))[0] - nt
        if abs(dv) < 1e-6: continue
        grp = "reservoir accrual" if kind.get(node, "").startswith("Res") else "diversions"
        s = SEAS.get(mth, "Oct-Mar")
        slot = 0 if dv > 0 else 1
        grand[(s, grp)][slot] += dv; ys[s][slot] += dv
        if grp == "diversions": canal[node][s] += dv
        month[(y, mth)] += dv
    print(f"WY{y}: " + "   ".join(f"{s}: under {ys[s][0]/1000:+.1f} / over {ys[s][1]/1000:+.1f} kAF" for s in ("Apr-Jun", "Jul-Sep", "Oct-Mar")))
print(f"\nSeven-year totals ({years[0]}-{years[-1]}), kAF (under = natural flow the lag withheld, over = phantom natural flow it handed out):")
for s in ("Apr-Jun", "Jul-Sep", "Oct-Mar"):
    for g in ("diversions", "reservoir accrual"):
        u, o = grand[(s, g)]
        print(f"  {s:8} {g:18} under {u/1000:+7.1f}   over {o/1000:+7.1f}   gross {(u - o)/1000:6.1f}")
print("\nMonthly net (centered - trailing), kAF, by year:")
for y in years:
    print(f"  WY{y}: " + " ".join(f"{m:02d}:{month[(y, m)]/1000:+5.1f}" for m in (4, 5, 6, 7, 8, 9)))
print("\nDiversions most affected (7-yr sum of centered - trailing natural, AF):")
rows = sorted(canal.items(), key=lambda kv: -sum(abs(v) for v in kv[1].values()))[:12]
for node, d in rows:
    print(f"  {node:20} {name.get(node, '')[:28]:28}  Apr-Jun {d['Apr-Jun']:+8,.0f}  Jul-Sep {d['Jul-Sep']:+8,.0f}  total {sum(d.values()):+8,.0f}")
