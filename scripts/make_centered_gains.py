"""Year-end check: centered reach-gain averages for IDWR_GAIN_OVERRIDE.
Input: the RAWGAIN lines of a run with IDWR_DBG_RAWGAIN=all (date, reach, raw cfs, end gage, window).
Output: Date,Reach,GainCfs with each averaged reach's gain centered on the day over its own window (unaveraged reaches are left out).
Usage: python make_centered_gains.py rawall_<year>.csv centered_<year>.csv"""
import collections, csv, sys
by = collections.defaultdict(list)
for l in open(sys.argv[1]):
    if l.startswith("RAWGAIN"):
        p = l.strip().split(","); by[int(p[2])].append((p[1], float(p[3]), int(p[5])))
with open(sys.argv[2], "w", newline="") as f:
    w = csv.writer(f); w.writerow(["Date", "Reach", "GainCfs"])
    for r, rows in by.items():
        N = rows[0][2]
        if N <= 1: continue
        for i, (d, _, _) in enumerate(rows):
            lo, hi = max(0, i - (N - 1) // 2), min(len(rows), i + N // 2 + 1)
            vals = [v for _, v, _ in rows[lo:hi]]
            w.writerow([d, r, f"{sum(vals) / len(vals):.2f}"])
