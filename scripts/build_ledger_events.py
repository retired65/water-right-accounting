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
    if not ws: continue
    now = sum(w[1] for w in ws)
    if abs(now - rate) > max(0.01, 0.005 * rate):
        events.append({"EffectiveDate": "", "DateBasis": "after the 2011 file, date unknown", "Station": key[0], "Priority": key[1], "Change": "rate changed",
                       "RateBefore": f"{rate:.3f}", "RateAfter": f"{now:.3f}", "WaterRights": "; ".join(w[0] for w in ws), "Source": "IDWR current record vs SNKWRA 2011"})

doc = os.path.join(LED, "documented_events.csv")
if os.path.exists(doc):
    for r in csv.DictReader(open(doc, encoding="utf-8")):
        r = dict(r); r.setdefault("DateBasis", "documented"); events.append(r)

cols = ["EffectiveDate", "DateBasis", "Station", "Priority", "Change", "RateBefore", "RateAfter", "WaterRights", "Source"]
with open(os.path.join(LED, "ledger_events.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=cols, extrasaction="ignore"); w.writeheader()
    w.writerows(sorted(events, key=lambda e: (e["EffectiveDate"] or "9999", e["Priority"], e["Station"])))
ct = collections.Counter((e["DateBasis"].split(" (")[0].split(",")[0], e["Change"]) for e in events)
print(len(events), "events"); [print(f"  {n:4d}  {b} / {c}") for (b, c), n in sorted(ct.items())]
print("with right numbers:", sum(1 for e in events if e["WaterRights"]))
