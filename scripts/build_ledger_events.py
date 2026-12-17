"""Snake WD01 rights ledger, step 2: dated change events by IDWR right number.

From the yearly Fortran rights files (rights_ledger/legacy_changes.csv) and the current IDWR record:
  - every legacy change (group added, removed, rate changed) becomes an event dated at the start of the accounting year of the
    first file that shows it (DateBasis = "legacy file, estimated"): the true date lies between the two files
  - the difference between the last legacy file (2011) and the current IDWR record becomes an event dated "after 2011, unknown"
  - documented events (basins/snake_wd01/rights_ledger/documented_events.csv, hand-entered from right reports) override both
Each event carries the right number(s) at that station and priority (rights_ledger/idwr_rights.csv) where they are known.
Output: rights_ledger/ledger_events.csv
"""
import csv, os, collections
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LED = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
YEAR_START_MONTH = 11   # Snake accounting year starts Nov 1 of the previous calendar year

idwr_at = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(LED, "idwr_rights.csv"), encoding="utf-8")):
    for st in r["LinkedStation"].split(";"):
        if st: idwr_at[(st, r["Priority"])].append((r["WaterRight"], float(r["RateCfs"] or 0)))

def start_of(year): return f"{year - 1}-{YEAR_START_MONTH:02d}-01"
events = []
prev_year = {}
for r in csv.DictReader(open(os.path.join(LED, "legacy_changes.csv"), encoding="utf-8")):
    y = int(r["Year"]); key = (r["Station"], r["Priority"])
    ws = idwr_at.get(key, [])
    events.append({"EffectiveDate": start_of(y), "DateBasis": "legacy file, estimated (between the previous file and the " + r["Year"] + " file)",
                   "Station": r["Station"], "Priority": r["Priority"], "Change": r["Change"], "RateBefore": r["RateBefore"], "RateAfter": r["RateAfter"],
                   "WaterRights": "; ".join(w[0] for w in ws), "Source": f"SNKWRA rights files {r['Year']}"})

# last legacy file vs current IDWR
last = collections.Counter()
for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
    if r["Year"] == "2011": last[(r["Station"], r["Priority"])] = float(r["LegacyRateCfs"])
for key, rate in sorted(last.items(), key=lambda kv: (kv[0][1], kv[0][0])):
    ws = idwr_at.get(key, [])
    if not ws or rate >= 10000: continue   # storage rights (cfs-days) are compared by volume in storage_compare.csv
    now = sum(w[1] for w in ws)
    if abs(now - rate) > max(0.01, 0.005 * rate):
        events.append({"EffectiveDate": "", "DateBasis": "after the 2011 file, date unknown", "Station": key[0], "Priority": key[1], "Change": "rate changed",
                       "RateBefore": f"{rate:.3f}", "RateAfter": f"{now:.3f}", "WaterRights": "; ".join(w[0] for w in ws), "Source": "IDWR current record vs SNKWRA 2011"})

doc = os.path.join(LED, "documented_events.csv")
if os.path.exists(doc):
    for r in csv.DictReader(open(doc, encoding="utf-8")):
        r = dict(r); r.setdefault("DateBasis", "documented"); events.append(r)

# --- classify legacy events from each group's timeline across the files
series = collections.defaultdict(dict)   # (station, priority) -> {year: rate}
for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
    series[(r["Station"], r["Priority"])][int(r["Year"])] = float(r["LegacyRateCfs"])
years = sorted({y for v in series.values() for y in v})
def rate_in(key, y): return series[key].get(y)
REVERT_FILES = 3
by_year_pri_rate = collections.defaultdict(set)   # (year, priority, rate) -> stations (to spot station moves)
for key, v in series.items():
    for y, rt in v.items(): by_year_pri_rate[(y, key[1], round(rt, 3))].add(key[0])
for e in events:
    if not e["DateBasis"].startswith("legacy file"): e.setdefault("Status", "documented" if "documented" in e["DateBasis"] or "estimated:" in e["DateBasis"] else "unknown"); continue
    key = (e["Station"], e["Priority"]); y = int(e["Source"].split()[-1]); i = years.index(y)
    before = rate_in(key, years[i - 1]) if i > 0 else None
    later = [rate_in(key, yy) for yy in years[i + 1:i + 1 + REVERT_FILES]]
    status = "unknown"
    bef_, aft_ = float(e["RateBefore"] or 0), float(e["RateAfter"] or 0)
    if max(series[key].values()) >= 10000: e["Status"] = "storage right (volume, AF): compare separately"; continue
    if e["Change"] == "rate changed" and abs(aft_ - bef_) <= max(0.02, 0.005 * max(aft_, bef_)): e["Status"] = "rounding"; continue
    if e["Change"] in ("rate changed", "removed") and before is not None and any(l is not None and abs(l - before) < 0.0005 for l in later):
        status = "probable legacy error: reverts within %d files" % REVERT_FILES
    elif e["Change"] == "added" and i > 0 and rate_in(key, y) is not None and any(l is None for l in later):
        status = "probable legacy error: added then removed again within %d files" % REVERT_FILES
    if status == "unknown" and e["Change"] in ("added", "removed"):
        rt = float(e["RateAfter"] or e["RateBefore"])
        yy = y if e["Change"] == "added" else years[i - 1]
        other = (by_year_pri_rate.get((y, e["Priority"], round(rt, 3)), set()) | by_year_pri_rate.get((years[i - 1] if i > 0 else y, e["Priority"], round(rt, 3)), set())) - {e["Station"]}
        if other: status = "station move (same priority and rate at " + ";".join(sorted(other)) + ")"
    if status == "unknown":
        # does the change bring the legacy group to the current IDWR rate (likely a real update), or away from it?
        ws = idwr_at.get(key, [])
        if ws:
            now = sum(w[1] for w in ws); aft = float(e["RateAfter"] or 0); bef = float(e["RateBefore"] or 0)
            tol = lambda a_, b_: abs(a_ - b_) <= max(0.01, 0.005 * max(a_, b_))
            if tol(aft, now) and not tol(bef, now): status = "likely real: brings the file to the current IDWR rate"
            elif tol(bef, now) and not tol(aft, now): status = "questionable: moves the file away from the current IDWR rate"
    e["Status"] = status

cols = ["EffectiveDate", "DateBasis", "Status", "Station", "Priority", "Change", "RateBefore", "RateAfter", "WaterRights", "Source"]
with open(os.path.join(LED, "ledger_events.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=cols, extrasaction="ignore"); w.writeheader()
    w.writerows(sorted(events, key=lambda e: (e["EffectiveDate"] or "9999", e["Priority"], e["Station"])))
ct = collections.Counter((e["Status"].split(":")[0].split(" (")[0], e["Change"]) for e in events)
print(len(events), "events"); [print(f"  {n:4d}  {b} / {c}") for (b, c), n in sorted(ct.items())]
print("with right numbers:", sum(1 for e in events if e["WaterRights"]))
yc = collections.Counter((e["Source"].split()[-1], e["Status"].split(":")[0].split(" (")[0]) for e in events if e["DateBasis"].startswith("legacy file"))
for y in sorted({k[0] for k in yc}): print("  ", y, ", ".join(f"{s_} {n}" for (yy, s_), n in sorted(yc.items()) if yy == y))
