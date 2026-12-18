"""Real-time options judged against the year-end centered gain (leave-one-year-out, WY2005-2011).
Reference ("truth"): centered 15-day mean of the raw gain (also 7-day as a check).
Current: trailing mean with the reach's current window.
Option 1: trailing window N chosen on the other years (the N whose trailing mean is closest to the reference).
Option 2: current trailing mean + seasonal lag correction = mean over the other years of (reference - trailing) by day of water year,
          smoothed over 31 days.
Score: RMSE (cfs) against the reference, and the bias in the rising (Apr-Jun) and falling (Jul-Sep) seasons."""
import collections, glob, math, os, datetime
import numpy as np
import sys
SP = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))   # folder with rawall_<year>.csv
S = collections.defaultdict(dict); meta = {}
for f in sorted(glob.glob(os.path.join(SP, "rawall_20??.csv"))):
    y = int(os.path.basename(f)[7:11]); by = collections.defaultdict(list)
    for l in open(f):
        if l.startswith("RAWGAIN"):
            p = l.strip().split(","); by[int(p[2])].append((p[1], float(p[3]))); meta[int(p[2])] = (p[4], int(p[5]))
    for r, v in by.items(): S[r][y] = ([datetime.date.fromisoformat(a) for a, _ in v], np.array([b for _, b in v]))
def trail(x, n):
    c = np.cumsum(np.insert(x, 0, 0.0)); i = np.arange(len(x)); lo = np.maximum(0, i + 1 - n)
    return (c[i + 1] - c[lo]) / (i + 1 - lo)
def cent(x, n):
    c = np.cumsum(np.insert(x, 0, 0.0)); i = np.arange(len(x))
    lo = np.maximum(0, i - (n - 1) // 2); hi = np.minimum(len(x), i + n // 2 + 1)
    return (c[hi] - c[lo]) / (hi - lo)
def wyday(d): return (d - datetime.date(d.year if d.month >= 10 else d.year - 1, 10, 1)).days
def rmse(a, b, m): return math.sqrt(np.mean((a[m] - b[m]) ** 2))
NS = (1, 2, 3, 4, 5, 7, 10, 15, 20)
for REF in (15, 7):
    print(f"\n=== reference: centered {REF}-day mean.  RMSE cfs (all years, each judged on the others); bias Apr-Jun / Jul-Sep")
    print(f"{'reach':>5} {'gage':>9} {'now':>3}  {'current':>18}  {'opt1 (N chosen)':>24}  {'opt2 seasonal fix':>18}")
    tot = collections.defaultdict(float)
    for r in sorted(S):
        ys = sorted(S[r]); now = meta[r][1]
        if len(ys) < 4 or np.std(np.concatenate([S[r][y][1] for y in ys])) < 20: continue
        res = {"cur": [], "o1": [], "o2": []}; chosen = []
        for y in ys:
            others = [o for o in ys if o != y]
            # option 1: best N on the other years
            sc = {n: np.mean([np.mean((trail(S[r][o][1], n) - cent(S[r][o][1], REF))[20:] ** 2) for o in others]) for n in NS}
            nb = min(sc, key=sc.get); chosen.append(nb)
            # option 2: seasonal correction from the other years
            acc = np.zeros(366); cnt = np.zeros(366)
            for o in others:
                ds, x = S[r][o]; dd = (cent(x, REF) - trail(x, now))
                for d, v in zip(ds[20:], dd[20:]): k = wyday(d); acc[k] += v; cnt[k] += 1
            corr = np.where(cnt > 0, acc / np.maximum(cnt, 1), 0.0)
            corr = np.convolve(np.concatenate([corr[-15:], corr, corr[:15]]), np.ones(31) / 31, mode="valid")
            ds, x = S[r][y]; ref = cent(x, REF); m = np.zeros(len(x), bool); m[20:] = True
            cur = trail(x, now); o1 = trail(x, nb); o2 = cur + np.array([corr[min(wyday(d), 365)] for d in ds])
            rise = m & np.array([d.month in (4, 5, 6) for d in ds]); fall = m & np.array([d.month in (7, 8, 9) for d in ds])
            for k, s in (("cur", cur), ("o1", o1), ("o2", o2)):
                res[k].append((np.mean((s[m] - ref[m]) ** 2), np.mean(s[rise] - ref[rise]), np.mean(s[fall] - ref[fall])))
        out = {k: (math.sqrt(np.mean([t[0] for t in v])), np.mean([t[1] for t in v]), np.mean([t[2] for t in v])) for k, v in res.items()}
        for k in out: tot[k] += out[k][0] ** 2
        cn = collections.Counter(chosen).most_common(1)[0][0]
        print(f"{r:5d} {meta[r][0]:>9} {now:3d}  {out['cur'][0]:5.0f} ({out['cur'][1]:+4.0f}/{out['cur'][2]:+4.0f})  N={cn:2d}: {out['o1'][0]:5.0f} ({out['o1'][1]:+4.0f}/{out['o1'][2]:+4.0f})  {out['o2'][0]:5.0f} ({out['o2'][1]:+4.0f}/{out['o2'][2]:+4.0f})")
    print(f"basin (root sum of squares): current {math.sqrt(tot['cur']):,.0f}  opt1 {math.sqrt(tot['o1']):,.0f}  opt2 {math.sqrt(tot['o2']):,.0f}")
