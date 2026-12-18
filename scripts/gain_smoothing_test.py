"""Smoothing options for the American Falls reach gain (Blackfoot -> Neeley), from the raw daily water-budget gain (RAWGAIN lines).
current: trailing 15-day mean (SNKWRAPC / network mode)
option 1: seasonal curve (2 annual harmonics by day of water year) fitted on the other years, shifted to this year's mean (= its total)
option 3a: local-level Kalman filter (one-sided, usable in season); 3b: RTS smoother (two-sided, final accounting)
Metrics per year: monthly-mean RMSE against the raw monthly means (stage noise averages out over a month), roughness (SD of day-to-day
changes), annual total difference."""
import glob, math, os, sys
import numpy as np

SP = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))   # folder with raw_<year>.csv (IDWR_DBG_RAWGAIN=13077000 run output)
data = {}
for f in sorted(glob.glob(os.path.join(SP, "raw_20??.csv"))):
    rows = [l.strip().split(",") for l in open(f) if l.startswith("RAWGAIN")]
    if len(rows) < 300: continue
    y = int(os.path.basename(f)[4:8])
    data[y] = (np.array([r[1] for r in rows]), np.array([float(r[3]) for r in rows]))
years = sorted(data)
print("years:", years, {y: len(data[y][1]) for y in years})

def harm(n, k=2):
    t = np.arange(n) / 365.25 * 2 * math.pi
    cols = [np.ones(n)] + [f(j * t) for j in range(1, k + 1) for f in (np.sin, np.cos)]
    return np.column_stack(cols)

def trailing(x, w=15):
    c = np.cumsum(np.insert(x, 0, 0.0))
    return np.array([(c[i + 1] - c[max(0, i + 1 - w)]) / (i + 1 - max(0, i + 1 - w)) for i in range(len(x))])

def kalman(x, q, r):
    n = len(x); a = np.zeros(n); p = np.zeros(n); af = np.zeros(n); pf = np.zeros(n)
    m, v = x[:15].mean(), r
    ll = 0.0
    for i in range(n):
        a[i], p[i] = m, v + q                      # predict
        s = p[i] + r; k = p[i] / s; e = x[i] - a[i]
        ll += -0.5 * (math.log(2 * math.pi * s) + e * e / s)
        m, v = a[i] + k * e, (1 - k) * p[i]
        af[i], pf[i] = m, v
    sm = af.copy()
    for i in range(n - 2, -1, -1):                 # RTS smoother
        j = pf[i] / p[i + 1]
        sm[i] = af[i] + j * (sm[i + 1] - a[i + 1])
    return af, sm, ll

# noise ratio by maximum likelihood over all years: r from the day-to-day spread, q on a grid
allx = np.concatenate([data[y][1] for y in years])
r0 = np.var(np.diff(allx)) / 2
best = max(((sum(kalman(data[y][1], q, r0)[2] for y in years), q) for q in [r0 * f for f in (0.001, 0.003, 0.01, 0.03, 0.1, 0.3)]))
q = best[1]
print(f"Kalman: measurement noise sd {math.sqrt(r0):,.0f} cfs, level change sd {math.sqrt(q):,.0f} cfs/day (q/r {q / r0:g})")

def monthly(dates, x):
    ms = {}
    for d, v in zip(dates, x): ms.setdefault(d[:7], []).append(v)
    return np.array([np.mean(v) for v in ms.values()])

res = {k: [] for k in ("current 15-day", "1 seasonal curve", "3a Kalman filter", "3b Kalman smoother")}
for y in years:
    dates, x = data[y]; n = len(x)
    # option 1: fit on the other years (each year's own day index), shift to this year's mean
    X = np.vstack([harm(len(data[o][1])) for o in years if o != y]); Y = np.concatenate([data[o][1] for o in years if o != y])
    beta, *_ = np.linalg.lstsq(X, Y, rcond=None)
    s1 = harm(n) @ beta; s1 = s1 - s1.mean() + x.mean()
    af, sm, _ = kalman(x, q, r0)
    series = {"current 15-day": trailing(x), "1 seasonal curve": s1, "3a Kalman filter": af, "3b Kalman smoother": sm}
    mo = monthly(dates, x)
    for k, s in series.items():
        res[k].append((y, math.sqrt(np.mean((monthly(dates, s) - mo) ** 2)), np.std(np.diff(s)), (s.sum() - x.sum()) * 1.9835 / 1000))
print(f"raw daily gain: day-to-day change sd {np.std(np.diff(allx)):,.0f} cfs")
print(f"{'method':22} {'monthly RMSE cfs (mean, by year)':48} {'roughness sd':>12} {'total diff kAF/yr':>18}")
for k, v in res.items():
    print(f"{k:22} {np.mean([t[1] for t in v]):6.0f}  [{', '.join(f'{t[0]}:{t[1]:.0f}' for t in v)}]  {np.mean([t[2] for t in v]):10.1f}  {np.mean([abs(t[3]) for t in v]):14.1f}")
