"""Per-reach gain noise and averaging window (Snake WD01 network mode, raw daily gains WY2005-2011 from IDWR_DBG_RAWGAIN=all).
For each reach: daily noise (fitted as contents-type differenced error + 1-day correlated error + white error from the autocovariance of
daily changes), mean gain, the total error of a trailing N-day mean (noise left + lag cost of following real changes), the best N, and
the window the model uses now."""
import collections, glob, math, os, re
import numpy as np

import sys
SP = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))   # folder with rawall_<year>.csv (IDWR_DBG_RAWGAIN=all run output)
series = collections.defaultdict(list)          # reach -> list of yearly arrays
meta = {}
for f in sorted(glob.glob(os.path.join(SP, "rawall_20??.csv"))):
    by = collections.defaultdict(list)
    for l in open(f):
        if not l.startswith("RAWGAIN"): continue
        p = l.strip().split(",")
        by[int(p[2])].append(float(p[3])); meta[int(p[2])] = (p[4], int(p[5]))
    for r, v in by.items():
        if len(v) > 300: series[r].append(np.array(v))
names = {}
for f in glob.glob(os.path.join(SP, "reaches_20??.txt")):
    for l in open(f):
        m = re.match(r"\s+reach\s+(\d+) -> (\d+) (\S+): inflow ([^,]+),", l)
        if m: names[int(m.group(1))] = (m.group(3)[:34], m.group(4)[:40])

def centered(x, w=31):
    pad = w // 2; xp = np.concatenate([np.full(pad, x[:pad].mean()), x, np.full(pad, x[-pad:].mean())])
    return np.convolve(xp, np.ones(w) / w, mode="valid")

K = 6
def fit(xs):
    D = [np.diff(x) for x in xs]
    emp = np.array([np.mean(np.concatenate([d[k:] * d[:len(d) - k] for d in D])) for k in range(K + 1)])
    def model(sc2, sd2, phi, sw2):
        c = np.zeros(K + 1); c[0], c[1], c[2] = 6 * sc2, -4 * sc2, sc2
        a = np.array([2 * sd2 * (1 - phi) if k == 0 else sd2 * (2 * phi ** k - phi ** (k - 1) - phi ** (k + 1)) for k in range(K + 1)])
        w = np.zeros(K + 1); w[0], w[1] = 2 * sw2, -sw2
        return c + a + w
    best = None; tot = emp[0]
    for phi in np.arange(0.05, 0.995, 0.05):
        for fc in np.linspace(0, 1, 21):
            for fw in np.linspace(0, 1 - fc, 11):
                sc2, sw2 = fc * tot / 6, fw * tot / 2; rest = tot - 6 * sc2 - 2 * sw2
                sd2 = rest / (2 * (1 - phi)) if rest > 0 else 0.0
                e = np.sum((model(sc2, sd2, phi, sw2)[1:] - emp[1:]) ** 2)
                if best is None or e < best[0]: best = (e, sc2, sd2, phi, sw2)
    return best[1:]

rows = []
for r, xs in sorted(series.items()):
    sc2, sd2, phi, sw2 = fit(xs)
    sig = [centered(x) for x in xs]
    def total(N):
        dvar = sd2 * (N + 2 * sum((N - k) * phi ** k for k in range(1, N))) / N ** 2
        h = max(1, round((N - 1) / 2))
        lag = float(np.std(np.concatenate([s[h:] - s[:-h] for s in sig]))) if N > 1 else 0.0
        return math.sqrt(2 * sc2 / N ** 2 + sw2 / N + dvar + lag * lag)
    errs = {N: total(N) for N in (1, 2, 3, 5, 7, 10, 15, 20, 30)}
    bestN = min(errs, key=errs.get)
    # smallest window within 10% of the best total error
    okN = min(N for N, e in errs.items() if e <= 1.10 * errs[bestN])
    mean_gain = float(np.mean(np.concatenate(xs)))
    noise1 = errs[1]
    rows.append((r, meta[r][0], names.get(r, ("", ""))[0], meta[r][1], mean_gain, noise1, bestN, okN, errs))
print(f"{'reach':>5} {'end gage':>9} {'name':34} {'now':>4} {'mean gain':>10} {'daily noise':>11} {'best N':>6} {'N within 10%':>12}   total error by window (cfs) 1/3/7/15/30")
for r, g, nm, now, mg, n1, bN, oN, e in rows:
    print(f"{r:5d} {g:>9} {nm:34} {now:4d} {mg:10,.0f} {n1:11,.0f} {bN:6d} {oN:12d}   {e[1]:,.0f}/{e[3]:,.0f}/{e[7]:,.0f}/{e[15]:,.0f}/{e[30]:,.0f}")
