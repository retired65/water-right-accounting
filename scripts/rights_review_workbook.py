"""Rights review workbook (Snake WD01): rights_ledger/rights_review.xlsx
Sheet 1 'Current differences': every station/priority bundle where the last Fortran rights file (2011) differs from today's IDWR record,
  one row per IDWR right (right number, rate, owner, report link) under its Fortran bundle; largest differences first.
Sheet 2 'Historical changes': the unexplained changes between yearly Fortran files (>= 10 cfs), with right numbers.
Sheet 3 'How to read'. Decision columns have drop-down choices. Run with ArcGIS Pro's Python (openpyxl)."""
import csv, os, json, re, sys, collections
from openpyxl import Workbook
from openpyxl.styles import Font, PatternFill, Alignment
from openpyxl.worksheet.datavalidation import DataValidation
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LED = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
_bj = json.load(open(os.path.join(REPO, "basins", "snake_wd01", "basin.json"), encoding="utf-8-sig"))
names = _bj.get("StationNames", {})
# reservoir stations: their Fortran lines are storage rights in cfs-days (x 1.9835 = AF), compared with IDWR volumes on their own sheet
RES_STNS = {str(r["StationId"]) for r in _bj.get("Reservoirs", [])}
# diversion names from the yearly .DPL (latest year listed), not StationNames (which also holds storage-report account names)
_dpl = {}
for r in csv.DictReader(open(os.path.join(REPO, "basins", "snake_wd01", "station_registry.csv"), encoding="utf-8")):
    if r["DplName"] and r["Year"] <= "2011": _dpl[r["Station"]] = r["DplName"]
names = {**names, **_dpl}
f = lambda s: float(s or 0)
rate_of, owner_of, report_of, vol_of = {}, {}, {}, {}
idwr = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(LED, "idwr_rights.csv"), encoding="utf-8")):
    for s in r["LinkedStation"].split(";"):
        if s: idwr[(s, r["Priority"])].append(r)
    rate_of[r["WaterRight"]], owner_of[r["WaterRight"]], report_of[r["WaterRight"]], vol_of[r["WaterRight"]] = f(r["RateCfs"]), r["Owner"], r["Report"], f(r["VolumeAf"])
hist = collections.defaultdict(dict)
for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
    hist[(r["Station"], r["Priority"])][r["Year"]] = f(r["LegacyRateCfs"])
cu = collections.defaultdict(set)
for line in open(os.path.join(REPO, "basins", "snake_wd01", "clean_unified.rts"), encoding="utf-8"):
    t = line.split(); m = re.search(r"WR=([^(]+)", line)
    if len(t) >= 3 and t[0].isdigit() and m:
        for w in m.group(1).split(";"):
            if w.strip(): cu[(t[2], f"{t[0][:4]}-{t[0][4:6]}-{t[0][6:]}")].add(w.strip())
rev = list(csv.DictReader(open(os.path.join(LED, "review_list_rights.csv"), encoding="utf-8")))
# IDWR water right reports (scripts/fetch_idwr_reports.py): status, total rate, season schedule, key conditions
REP = json.load(open(os.path.join(LED, "idwr_reports.json"), encoding="utf-8")) if os.path.exists(os.path.join(LED, "idwr_reports.json")) else {}
KEY = re.compile(r"^(P\d+|T\d+|C0[35]|E\d+|F01|X\d+)$")
def split_rep(w):
    m = re.fullmatch(r"(\d+)-(\d+)([A-Z]*)", w)
    return f"https://research.idwr.idaho.gov/apps/shared/WrExtSearch/Reports/WaterRightReport?basin={m.group(1)}&seq={m.group(2)}&suffix={m.group(3)}" if m else ""
def rep_total(w):
    m = re.search(r"([\d.]+)\s*CFS", (REP.get(w) or {}).get("Total", ""))
    return float(m.group(1)) if m else None
def rep_cols(w):
    r = REP.get(w)
    if not r: return ["not fetched", None, "", "", ""]
    if not r.get("Found"): return ["no report", None, "", "", ""]
    seas = "; ".join(f'{u["Use"][:5]} {u["From"]}-{u["To"]} {u["Rate"].replace(" CFS", "")}{(" " + u["Volume"]) if u["Volume"] else ""}' for u in r["Uses"])
    conds = " | ".join(f'{c["Code"]}: {c["Text"][:110]}' for c in r["Conditions"] if KEY.match(c["Code"] or ""))
    return [r.get("StatusText", ""), rep_total(w), seas[:250], conds[:600], r.get("DecreedDate") or r.get("LicensedDate") or ""]
cand = {(r["Station"], r["Priority"]): r for r in rev}
# a right missing from the IDWR POD export takes its rate from its IDWR report (active rights only)
def rate_now(x):
    if x in rate_of: return rate_of[x]
    r = REP.get(x) or {}
    return rep_total(x) if "active" in r.get("StatusText", "").lower() else None
# decisions already made by the user (rights_ledger/review_decisions.csv), carried into each new workbook
DEC_P = os.path.join(LED, "review_decisions.csv")
decided = {(r["Station"], r["Priority"]): r for r in csv.DictReader(open(DEC_P, encoding="utf-8"))} if os.path.exists(DEC_P) else {}
DECISIONS = '"Use IDWR rate,Keep Fortran rate,Fortran grouping (no change),Not accounted (power/other),Check later"'
HDR_FILL = PatternFill("solid", fgColor="DDE6F0"); BUNDLE_FILL = PatternFill("solid", fgColor="F3F6F9")
wb = Workbook()
# ---- sheet 1
ws = wb.active; ws.title = "Current differences"
cols = ["Bundle", "Rights in bundle", "Station", "Diversion", "Priority", "Fortran 2011 cfs", "IDWR now cfs", "Difference cfs", "IDWR right", "Right cfs", "Owner", "Source of the number", "IDWR report", "Report status", "Report total cfs", "Report seasons (use from-to cfs)", "Report key conditions", "Decreed/licensed", "Report check (bundle)", "Fortran history (cfs by file year)", "Decision", "Effective date", "Notes"]
ws.append(cols)
bundles = []
for r in csv.DictReader(open(os.path.join(LED, "ledger_events.csv"), encoding="utf-8")):
    if r["DateBasis"].startswith("after the 2011"):
        bundles.append((r["Station"], r["Priority"], f(r["RateBefore"]), f(r["RateAfter"])))
# IDWR now = linked rights + rights noted on the legacy line (clean_unified.rts) that are not linked; bundles that then agree are dropped
full = []
storage_b = [b for b in bundles if b[0] in RES_STNS]
bundles = [b for b in bundles if b[0] not in RES_STNS]
for st, pr, b11, _ in bundles:
    rights = idwr.get((st, pr), [])
    noted = sorted(cu.get((st, pr), set()) - {w["WaterRight"] for w in rights})
    now = sum(f(w["RateCfs"]) for w in rights) + sum(rate_now(x) or 0.0 for x in noted)
    missing = [x for x in noted if rate_now(x) is None]
    if abs(now - b11) <= max(0.01, 0.005 * max(now, b11)): continue
    full.append((st, pr, b11, now, rights, noted, missing))
full.sort(key=lambda b: -abs(b[3] - b[2]))
bundles = [(b[0], b[1], b[2], b[3]) for b in full]
full.sort(key=lambda b: (bool(b[6]), -abs(b[3] - b[2])))   # bundles with a noted right missing from the IDWR export go last (the difference may not be real)
n = 0
for st, pr, b11, now, rights, noted, missing in full:
    n += 1
    rows = [(w["WaterRight"], f(w["RateCfs"]), w["Owner"], "linked" + (" (one of many at this station/priority: check it belongs)" if len(rights) > 4 else ""), w["Report"]) for w in rights]
    for extra in noted:
        src = "noted on the legacy line (clean_unified.rts)"
        if extra in missing: src += "; NOT IN THE IDWR POD EXPORT and no active report: rate unknown, difference may not be real"
        elif extra not in rate_of: src += "; not in the IDWR POD export: rate from the IDWR report"
        p_ = split_rep(extra)
        rows.append((extra, rate_now(extra), owner_of.get(extra) or (REP.get(extra) or {}).get("Owner", ""), src, report_of.get(extra) or p_))
    if not rows: rows = [("", None, "", "none found", "")]
    h = " | ".join(f"{y}:{v:g}" for y, v in sorted(hist[(st, pr)].items()))
    for i, (w, rc, own, src, rep) in enumerate(rows):
        first = i == 0
        # bundle columns repeated on every row so sorting and filtering keep each right with its bundle; the bundle totals shaded on its first row
        if first:
            tots = [rep_total(x[0]) for x in rows if x[0]]
            act = [x[0] for x in rows if x[0] and "active" in (REP.get(x[0]) or {}).get("StatusText", "").lower()]
            rsum = sum(rep_total(x) or 0.0 for x in act)
            if not rows[0][0]: chk = "no right number"
            elif any(t is None for t in tots): chk = f"reports incomplete; active rights total {rsum:g} cfs"
            elif abs(rsum - b11) <= max(0.01, 0.005 * max(rsum, b11)): chk = f"reports total {rsum:g} = Fortran: the difference is a linking gap, not a change"
            elif abs(rsum - now) <= max(0.01, 0.005 * max(rsum, now)): chk = f"reports total {rsum:g} = IDWR now: Fortran {b11:g} differs"
            else: chk = f"reports total {rsum:g} cfs (Fortran {b11:g}, IDWR now {now:g})"
            inactive = [x[0] for x in rows if x[0] and REP.get(x[0], {}).get("Found") and x[0] not in act]
            if inactive: chk += "; not active: " + ", ".join(f'{x} ({REP[x]["StatusText"]})' for x in inactive)
            # suggestion from the reports' dates and conditions
            import datetime as _d
            def _dt(x):
                try: m, d_, y = (int(v) for v in x.split("/")); return _d.date(y, m, d_)
                except Exception: return None
            late = sorted({(_dt(REP[x].get("DecreedDate") or REP[x].get("LicensedDate") or ""), x) for x in act if _dt(REP[x].get("DecreedDate") or REP[x].get("LicensedDate") or "")}, key=lambda t: t[0])
            after = [(d_, x) for d_, x in late if d_ > _d.date(2011, 10, 31)]
            xfer = [x for x in act if any(c["Code"] in ("T07", "T08") for c in REP[x]["Conditions"])]
            dname = names.get(st, "").upper()
            canal_words = {w for w in re.findall(r"[A-Z]{4,}", dname) if w not in ("CANAL", "PUMP", "DITCH")}
            # a right the watermaster noted on this Fortran line is not flagged: F01 then names the canal this diversion takes from
            elsewhere = [x for x in act if x not in noted for c in REP[x]["Conditions"] if c["Code"] == "F01" and canal_words and not any(w in c["Text"].upper() for w in canal_words)]
            sugg = []
            if after: sugg.append("decreed/licensed after the 2011 file: " + ", ".join(f"{x} {d_:%Y-%m-%d}" for d_, x in after) + " -> Use IDWR rate from that date")
            if xfer: sugg.append("transfer conditions (T07/T08) on " + ", ".join(xfer) + " -> check the transfer date (Docs)")
            if elsewhere: sugg.append("delivered through another canal (F01): " + ", ".join(sorted(set(elsewhere))) + " -> probably linked to the wrong bundle")
            if not sugg and rows[0][0] and abs(rsum - b11) > max(0.01, 0.005 * max(rsum, b11)) and late:
                sugg.append(f"decreed by {late[-1][0]:%Y-%m-%d}, before the 2011 file -> Fortran grouped or out of date; Use IDWR rate unless the bundle holds other rights")
            if sugg: chk += " || SUGGEST: " + " | ".join(sugg)
        ws.append([n, len(rows), st, names.get(st, "")[:40], pr, round(b11, 3), round(now, 3), round(now - b11, 3), w, rc, own, src, rep] + (rep_cols(w) if w else ["", None, "", "", ""]) + [chk, h] + ([decided[(st, pr)]["Decision"], decided[(st, pr)]["EffectiveDate"], decided[(st, pr)]["Notes"]] if (st, pr) in decided else ["", "", ""]))
        if n % 2 == 0:
            for c in ws[ws.max_row][:8]: c.fill = BUNDLE_FILL
        if not first:
            for c in ws[ws.max_row][5:8]: c.font = Font(color="999999")
        if rep: ws.cell(ws.max_row, 13).hyperlink = rep; ws.cell(ws.max_row, 13).value = "report"; ws.cell(ws.max_row, 13).font = Font(color="1A5FB4", underline="single")
dv = DataValidation(type="list", formula1=DECISIONS, allow_blank=True); ws.add_data_validation(dv); dv.add(f"U2:U{ws.max_row}")
# ---- storage sheet: reservoir-station bundles, Fortran cfs-days x 1.9835 = AF vs IDWR volume
wsS = wb.create_sheet("Storage rights")
wsS.append(["Station", "Reservoir", "Priority", "Fortran 2011 (cfs-days)", "Fortran 2011 AF", "IDWR right(s)", "IDWR volume AF", "Difference AF", "Owner", "IDWR report", "Decision", "Notes"])
scmp = {(r["Station"], r["Priority"]): r for r in csv.DictReader(open(os.path.join(LED, "storage_compare.csv"), encoding="utf-8"))}
for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
    if r["Year"] != "2011" or r["Station"] not in RES_STNS: continue
    st, pr, cd = r["Station"], r["Priority"], f(r["LegacyRateCfs"])
    ws_ = idwr.get((st, pr), []); noted = sorted(cu.get((st, pr), set()) - {w["WaterRight"] for w in ws_})
    nums = [w["WaterRight"] for w in ws_] + noted
    sc = scmp.get((st, pr))
    if sc and sc["IdwrRights"]:   # the volume match from storage_compare.csv (priority + volume, incl. rights filed outside WD01) wins
        nums = [x.strip() for x in sc["IdwrRights"].split(";") if x.strip()]
    vol = sum(vol_of.get(x, 0.0) for x in nums) or (f(sc["IdwrVolumeAf"]) if sc else 0.0)
    wsS.append([st, names.get(st, "")[:30], pr, cd, round(cd * 1.9835), "; ".join(nums), round(vol) if nums else None, round(vol - cd * 1.9835) if nums else None,
                ("; ".join(sorted({owner_of.get(x, "") for x in nums} - {""})) or (sc["IdwrOwners"] if sc else ""))[:60], " ".join(report_of.get(x, "") for x in nums if report_of.get(x)), "", (sc["Match"] if sc else "")[:200]])
for c in wsS[1]: c.font = Font(bold=True); c.fill = HDR_FILL
for i, wd in enumerate([10, 24, 11, 14, 12, 18, 13, 12, 40, 30, 22, 30]): wsS.column_dimensions[chr(65 + i)].width = wd
# ---- sheet 2
ws2 = wb.create_sheet("Historical changes")
cols2 = ["IDWR right numbers", "Source of the numbers", "Station", "Diversion", "Priority", "File year", "Change", "Before cfs", "After cfs", "Difference cfs", "Status", "Fortran history (cfs by file year)", "IDWR now cfs", "Owners", "Decision", "Effective date", "Notes"]
ws2.append(cols2)
for r in rev:
    if r["FileYear"].startswith("after") or r["Station"] in RES_STNS: continue
    ws2.append([r["IdwrRightNumbers"], r["Match"][:120], r["Station"], r["Name"][:40], r["Priority"], r["FileYear"], r["Change"], f(r["RateBefore"]) if r["RateBefore"] else None,
                f(r["RateAfter"]) if r["RateAfter"] else None, f(r["DeltaCfs"]), r["Status"][:60], r["LegacyHistory"], f(r["IdwrRateNow"]) if r["IdwrRateNow"] else None, r["Owners"][:80], "", "", ""])
dv2 = DataValidation(type="list", formula1=DECISIONS.replace("Use IDWR rate,Keep Fortran rate", "Real change (enter date),Legacy data error"), allow_blank=True); ws2.add_data_validation(dv2); dv2.add(f"O2:O{ws2.max_row}")
# ---- sheet 3
ws3 = wb.create_sheet("How to read")
for line in [
    "What a 'bundle' is: the Fortran rights files have no right numbers. Each line is priority, rate, station. A bundle = all lines at one station with one priority date; it can hold one right or several.",
    "",
    "Sheet 'Current differences' (do these first): bundles where the 2011 Fortran file (the last one the model uses) differs from today's IDWR record.",
    "  These affect every run from 2012 on. One row per IDWR right; the bundle number, station and priority repeat on every row of the bundle",
    "  (alternate bundles shaded, so sorting and filtering keep rights with their bundle). 'Fortran 2011', 'IDWR now' and 'Difference' are bundle totals",
    "  (grey on the 2nd and later rows of a bundle). Make one decision per bundle, on any of its rows.",
    "  Question: should the model use today's IDWR rate for this bundle? Decision choices: Use IDWR rate / Keep Fortran rate / Fortran grouping (no change) / Not accounted / Check later.",
    "  'Effective date': when the change happened, if known (transfer approval, decree date); blank = from now on.",
    "",
    "Sheet 'Historical changes': changes between consecutive yearly Fortran files (>= 10 cfs) that could not be explained automatically",
    "  (not rounding, not a station move, not reversed within 3 files, not a move to today's IDWR rate). They only matter for reproducing those years.",
    "  Question: was it a real change in the right (enter its date), a Fortran data error, or Fortran grouping?",
    "",
    "Source of the number: 'linked' = right linked to that station and priority (2012 WD1 workbook site or a POD within 300 m);",
    "  'IDWR now' = linked rights + rights noted on the Fortran line; a noted right missing from the POD export takes its rate from its IDWR report.",
    "  Decisions already made are kept in rights_ledger/review_decisions.csv and filled in on each new workbook.",
    "  'noted in clean_unified.rts' = decree number noted on the legacy line; 'candidates' = same priority with a POD within 1.5 km, or same priority and rate.",
    "Decisions marked 'Use IDWR rate' or 'Real change' become dated events in rights_ledger/documented_events.csv, which network mode applies by date.",
    "",
    "Sheet 'Storage rights': the Fortran lines at reservoir stations are storage rights in cfs-days (x 1.9835 = acre-feet), compared with IDWR volumes",
    "  (e.g. Grassy Lake 1936-02-13: 7,665.238 cfs-days = 15,204 AF). They are not on 'Current differences'."]:
    ws3.append([line])
for w_, widths in ((ws, [7, 8, 10, 30, 11, 12, 12, 12, 11, 10, 34, 24, 9, 16, 10, 40, 60, 12, 45, 60, 26, 13, 30]), (ws2, [22, 40, 10, 30, 11, 10, 12, 10, 10, 11, 30, 60, 11, 40, 26, 13, 30]), (ws3, [180])):
    for i, wd in enumerate(widths): w_.column_dimensions[(chr(64 + i // 26) if i >= 26 else "") + chr(65 + i % 26)].width = wd
    if w_ is not ws3:
        for c in w_[1]: c.font = Font(bold=True); c.fill = HDR_FILL; c.alignment = Alignment(wrap_text=True, vertical="top")
        w_.freeze_panes = "B2"; w_.auto_filter.ref = w_.dimensions
out = os.path.join(LED, sys.argv[1] if len(sys.argv) > 1 else "rights_review.xlsx"); wb.save(out)
print(f"{n} current-difference bundles ({sum(1 for b in bundles if abs(b[3]-b[2]) >= 10)} of 10 cfs or more), {ws.max_row - 1} rows; {ws2.max_row - 1} historical rows -> {out}")
