"""Part 2: reservoir accrual, year-end storage account balances, and the American Falls window sweep.
diff = centered - trailing (centered = year-end reference with the current windows)."""
import collections, csv, os
import sys
SP = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))   # folder with l7_T/C_<year>_stn/_res/_sto.csv and win<N>_<year>_stn.csv
SEAS = {4: "Apr-Jun", 5: "Apr-Jun", 6: "Apr-Jun", 7: "Jul-Sep", 8: "Jul-Sep", 9: "Jul-Sep"}
def rows(p):
    with open(p, encoding="utf-8-sig") as f: yield from csv.DictReader(f)
def in_wy(d, y): return f"{y-1}-10-01" <= d <= f"{y}-09-30"

print("=== Reservoir natural-flow accrual, centered - trailing (kAF): under (+) / over (-) by season")
tot = collections.defaultdict(lambda: [0.0, 0.0]); byres = collections.defaultdict(float)
for y in range(2005, 2012):
    a = {}
    for v in "TC":
        a[v] = {(r["ReservoirStn"], r["SimDate"]): float(r["NaturalAccrualAf"] or 0) for r in rows(f"{SP}/l7_{v}_{y}_res.csv") if in_wy(r["SimDate"], y)}
    ys = collections.defaultdict(lambda: [0.0, 0.0])
    for k, t in a["T"].items():
        dv = a["C"].get(k, t) - t
        if abs(dv) < 1e-6: continue
        s = SEAS.get(int(k[1][5:7]), "Oct-Mar"); ys[s][0 if dv > 0 else 1] += dv; tot[s][0 if dv > 0 else 1] += dv; byres[k[0]] += dv
    print(f"  WY{y}: " + "  ".join(f"{s} {ys[s][0]/1000:+.1f}/{ys[s][1]/1000:+.1f}" for s in ("Oct-Mar", "Apr-Jun", "Jul-Sep")))
print("  7-yr: " + "  ".join(f"{s} under {tot[s][0]/1000:+.1f} over {tot[s][1]/1000:+.1f}" for s in ("Oct-Mar", "Apr-Jun", "Jul-Sep")))
print("  net by reservoir (7-yr, AF): " + ", ".join(f"{k} {v:+,.0f}" for k, v in sorted(byres.items(), key=lambda kv: -abs(kv[1])) if abs(v) > 50))

print("\n=== Storage account balances at the end of the water year, centered - trailing (AF), largest accounts")
acc = collections.defaultdict(dict)
for y in range(2005, 2012):
    for v in "TC":
        last = {}
        for r in rows(f"{SP}/l7_{v}_{y}_sto.csv"):
            if in_wy(r["SimDate"], y): last[r["AccountName"]] = float(r["BalanceAf"] or 0)
        acc[y][v] = last
summ = collections.defaultdict(list)
for y in acc:
    for k, t in acc[y]["T"].items():
        summ[k].append(acc[y]["C"].get(k, t) - t)
top = sorted(summ.items(), key=lambda kv: -sum(abs(x) for x in kv[1]))[:12]
for k, v in top:
    print(f"  {k[:34]:34} 7-yr net {sum(v):+8,.0f}   mean |yearly| {sum(abs(x) for x in v)/len(v):7,.0f}   years +{sum(1 for x in v if x > 1)}/-{sum(1 for x in v if x < -1)}")
pos = sum(sum(x for x in v if x > 0) for v in summ.values()); neg = sum(sum(x for x in v if x < 0) for v in summ.values())
print(f"  all accounts, 7-yr: gained under centered {pos:+,.0f} AF, lost {neg:+,.0f} AF")

print("\n=== American Falls window sweep, WY2010-2011: deviation of diversion natural flow from the centered reference (gross kAF)")
def stn(p, y):
    d = {}
    for r in rows(p):
        if in_wy(r["SimDate"], y) and r["NodeId"].startswith("DIV"): d[(r["NodeId"], r["SimDate"])] = float(r["NaturalFlowAllocAf"] or 0)
    return d
for y in (2010, 2011):
    ref = stn(f"{SP}/l7_C_{y}_stn.csv", y)
    for N, p in ((5, f"win5_{y}"), (7, f"win7_{y}"), (10, f"l7_T_{y}"), (15, f"win15_{y}")):
        t = stn(f"{SP}/{p}_stn.csv", y); g = collections.defaultdict(float)
        for k, v in t.items(): g[SEAS.get(int(k[1][5:7]), "Oct-Mar")] += abs(ref.get(k, v) - v)
        print(f"  WY{y} window {N:2d}: Apr-Jun {g['Apr-Jun']/1000:6.1f}  Jul-Sep {g['Jul-Sep']/1000:6.1f}  total {sum(g.values())/1000:6.1f}")
