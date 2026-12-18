"""Snake WD01 rights from IDWR (IDWR-first): the model's natural-flow rights built from the IDWR record, not from the hand-made RTS files.

Step "select": every IDWR surface-water right whose point of diversion is at a model diversion (POD within POD_LINK_M of a
Diversion node, or the 2012 WD1 workbook names the site), in any water district (many WD01 rights are filed as district "TBD"),
plus every WD01 right that could not be linked (listed for review).
    python scripts/build_idwr_model_rights.py select [WaterRightPods.csv]
  -> rights_ledger/idwr_candidates.csv, rights_ledger/idwr_candidates_list.txt (right numbers to fetch reports for)

Step "build": the model rights table from the candidates and their IDWR reports (scripts/fetch_idwr_reports.py), one row per
station, priority, season and right, plus a comparison with the 2011 Fortran file.
    python scripts/build_idwr_model_rights.py build
  -> rights_ledger/idwr_model_rights.csv, rights_ledger/idwr_vs_fortran.csv

Run with ArcGIS Pro's Python (openpyxl)."""
import collections, csv, json, math, os, re, sys

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LED = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
NODES = os.path.join(REPO, "basins", "gis_export", "snake_wd01_nodes.csv")
WORKBOOK = r"D:/Data/Snake/2012-08-22 Sorted WaterRightsSummary.xlsx"
POD_LINK_M = 300.0

def norm_wr(s): return re.sub(r"\s+", "", s or "").upper()
def pdate(s):
    m = re.match(r"(\d{4})/(\d{2})/(\d{2})", s or "")
    return f"{m.group(1)}-{m.group(2)}-{m.group(3)}" if m else ""
def fnum(s):
    try: return float(s)
    except (TypeError, ValueError): return 0.0

def load_nodes():
    out = []
    for r in csv.DictReader(open(NODES, encoding="utf-8")):
        if r["SubtypeName"] == "Diversion" and r["StationOrGageId"]:
            try: out.append((r["NodeId"], r["StationOrGageId"], float(r["LonX"]), float(r["LatY"])))
            except ValueError: pass
    return out

def workbook_sites():
    sites = collections.defaultdict(set)
    try:
        import openpyxl
        ws = openpyxl.load_workbook(WORKBOOK, read_only=True, data_only=True).worksheets[0]
        for i, row in enumerate(ws.iter_rows(values_only=True)):
            if i and row[2]: sites[norm_wr(str(row[2]))].add(str(row[0]).strip())
    except Exception as ex:
        print("2012 workbook not read:", ex)
    return sites

def select(pods_csv):
    divs = load_nodes()
    # coarse grid so 370k PODs are not each compared with every node
    grid = collections.defaultdict(list)
    for n in divs: grid[(int(n[2] // 1000), int(n[3] // 1000))].append(n)
    def nearest(x, y):
        best, bd = None, 1e18
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                for n in grid.get((int(x // 1000) + dx, int(y // 1000) + dy), ()):
                    d = math.dist((x, y), (n[2], n[3]))
                    if d < bd: best, bd = n, d
        return best, bd
    wb = workbook_sites()
    rights = {}
    for r in csv.DictReader(open(pods_csv, encoding="utf-8-sig")):
        if "GROUND" in (r["Source"] or "").upper(): continue
        wr = norm_wr(r["WaterRightNumber"]); wd = r["WaterDistrictNumber"].strip()
        try: x, y = float(r["X"]), float(r["Y"])
        except ValueError: x = y = None
        n, dist = nearest(x, y) if x is not None else (None, 1e18)
        at = n is not None and dist <= POD_LINK_M
        if not (at or wr in wb or wd == "01"): continue
        d = rights.setdefault(wr, {"WaterRight": wr, "Status": r["Status"].strip(), "Basis": r["Basis"].strip(), "Priority": pdate(r["PriorityDate"]),
                                   "RateCfs": r["OverallMaxDiversionRate"].strip(), "VolumeAf": r["OverallMaxDiversionVolume"].strip(), "Uses": r["Uses"].strip(),
                                   "Source": r["Source"].strip(), "TributaryOf": r["TributaryOf"].strip(), "WD": set(), "Owner": r["Owner"].strip(),
                                   "PodStations": {}, "PodNames": set(), "Nearest": "", "NearestM": 1e18, "Pods": set(), "Report": r["WRReport"].strip()})
        d["WD"].add(wd)
        if r["DiversionName"].strip(): d["PodNames"].add(r["DiversionName"].strip())
        if x is None or (x, y) in d["Pods"]: continue
        d["Pods"].add((x, y))
        if at: d["PodStations"][n[1]] = min(dist, d["PodStations"].get(n[1], 1e18))
        if n is not None and dist < d["NearestM"]: d["Nearest"], d["NearestM"] = f"{n[0]}({n[1]})", dist
    with open(os.path.join(LED, "idwr_candidates.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["WaterRight", "Status", "Basis", "Priority", "RateCfs", "VolumeAf", "Uses", "Source", "TributaryOf", "WD", "Owner",
                    "PodStations", "WorkbookSites", "Link", "PodNames", "PodCount", "NearestDiversion", "NearestM", "Report"])
        for d in sorted(rights.values(), key=lambda d: (d["Priority"], d["WaterRight"])):
            ps = sorted(d["PodStations"]); ws_ = sorted(wb.get(d["WaterRight"], ()))
            link = "pod+workbook" if ps and set(ps) & set(ws_) else "pod" if ps else "workbook" if ws_ else "unlinked"
            w.writerow([d["WaterRight"], d["Status"], d["Basis"], d["Priority"], d["RateCfs"], d["VolumeAf"], d["Uses"], d["Source"], d["TributaryOf"],
                        ";".join(sorted(d["WD"])), d["Owner"], ";".join(f"{s}:{d['PodStations'][s]:.0f}m" for s in ps), ";".join(ws_), link,
                        "; ".join(sorted(d["PodNames"])), len(d["Pods"]), d["Nearest"], f"{d['NearestM']:.0f}" if d["NearestM"] < 1e17 else "", d["Report"]])
    act = [d for d in rights.values() if d["Status"].lower() == "active"]
    linked = [d for d in act if d["PodStations"] or wb.get(d["WaterRight"])]
    open(os.path.join(LED, "idwr_candidates_list.txt"), "w").write("\n".join(sorted(d["WaterRight"] for d in linked)) + "\n")
    c = collections.Counter
    print(f"{len(rights)} rights selected, {len(act)} active; linked {len(linked)} "
          f"({sum(fnum(d['RateCfs']) for d in linked):,.0f} cfs); WD of linked: {c(';'.join(sorted(d['WD'])) for d in linked).most_common(6)}")
    unl = [d for d in act if d not in linked]
    print(f"active but unlinked: {len(unl)} ({sum(fnum(d['RateCfs']) for d in unl):,.0f} cfs)")

# power rights at the plants the model has a node for (the Fortran's power stations, typed StreamGage in the map); "" = no node yet
POWER_PLANTS = {
    **{w: ("13081400", "Minidoka Power (POD name Minidoka Power Spillway)") for w in ("1-217", "1-218", "1-4024", "1-4025")},
    **{w: ("13076751", "American Falls Power") for w in ("1-10382", "1-10383", "1-2017", "1-2032", "1-10531", "1-2046", "1-10532", "1-7128")},
    **{w: ("13042600", "Ashton Dam Hydropower") for w in ("21-12917", "21-12916", "21-12915")},
    **{w: ("13059050", "Idaho Falls power plants (city plants above the gage)") for w in
       ("1-40", "1-41", "1-281", "1-2014", "1-4002", "1-360", "1-361", "1-2047", "1-4003", "1-2049", "1-4001", "1-7013", "1-7014", "1-7015", "1-7023", "1-7024")},
    # plants without their own node sit at the gage just below them
    "1-7018": ("13060000", "Gem State Dam (at the Snake near Shelley gage below it)"), "1-4054": ("13032500", "Palisades Dam powerplant (at the Snake near Irwin gage below the dam)"),
    "21-12914": ("13050500", "St. Anthony Hydro (at the Henrys Fork at St. Anthony gage)"),
    "1-7011": ("13087505", "Milner hydro: diverted at Milner Dam into the power canal, returns about a mile below; measured by USGS 13087505, returns to GAGE_13088000 (subordinated)"),
    **{w: ("13086530", "canal hydro on the Milner-Gooding Canal (at the canal node; its water is in the canal's measured diversion)") for w in ("1-7086", "37-7891", "1-10576", "1-7124", "1-10638", "1-7022")},
}

EXCLUDE_USES = ("POWER", "STORAGE", "MINIMUM STREAM", "RECHARGE", "AESTHETIC", "WILDLIFE", "RECREATION", "FISH PROPAGATION")

def doy(mmdd):
    import datetime
    m, d = (int(v) for v in mmdd.split("/"))
    return datetime.date(2001, m, min(d, 28 if m == 2 else d)).timetuple().tm_yday

def rate_of(s):
    m = re.search(r"([\d.]+)\s*CFS", s or "")
    return float(m.group(1)) if m else None

def build():
    import datetime
    bj = json.load(open(os.path.join(REPO, "basins", "snake_wd01", "basin.json"), encoding="utf-8"))
    res_stns = {str(r["StationId"]) for r in bj.get("Reservoirs", [])}
    REP = json.load(open(os.path.join(LED, "idwr_reports.json"), encoding="utf-8"))
    cands = [r for r in csv.DictReader(open(os.path.join(LED, "idwr_candidates.csv"), encoding="utf-8")) if r["Link"] != "unlinked"]
    lp = os.path.join(LED, "diversion_links.csv")
    LINKS = {r["WaterRight"]: r for r in csv.DictReader(open(lp, encoding="utf-8"))} if os.path.exists(lp) else {}
    rows, notes = [], []          # notes: (right, station, reason) for rights left out or adjusted
    per_right = {}                # right -> (station, priority, max cfs) of what went into the table
    for c in cands:
        wr, pr = c["WaterRight"], c["Priority"]
        pods = [p.split(":") for p in c["PodStations"].split(";") if p]
        pod_st = [s for s, _ in sorted(pods, key=lambda p: float(p[1].rstrip("m")))]
        wb = [s for s in c["WorkbookSites"].split(";") if s]
        # the legal POD wins; the 2012 workbook site is used only when no POD is at a model diversion
        st = pod_st[0] if pod_st else wb[0]
        lk = LINKS.get(wr)
        if lk and lk["Station"]: st = lk["Station"]      # the diversion link table (scripts/link_idwr_rights.py, reviewed answers win)
        alt = sorted((set(pod_st) | set(wb)) - {st})
        if lk and lk["Link"] == "REVIEW":
            notes.append((wr, st, "link not yet reviewed: left out until reviewed (candidates " + ";".join(sorted(set(pod_st) | set(wb) | set(lk["NameMatches"].split(";")) - {""})) + ")")); continue
        if st in res_stns: notes.append((wr, st, "at a reservoir: storage right, kept from the Fortran")); continue
        r = REP.get(wr)
        if r and r.get("Found") and "active" not in r.get("StatusText", "").lower():
            notes.append((wr, st, f"not active: {r.get('StatusText')}")); continue
        uses = []
        if r and r.get("Found") and r.get("Uses"):
            for u in r["Uses"]:
                q = rate_of(u["Rate"])
                if q is None or q <= 0: continue
                if any(x in u["Use"].upper() for x in EXCLUDE_USES): continue
                uses.append((u["Use"], doy(u["From"]), doy(u["To"]), q))
            total = rate_of(r.get("Total")) or fnum(c["RateCfs"])
            basis = "report"
        else:
            if any(x in c["Uses"].upper() for x in EXCLUDE_USES) and not re.search(r"IRRIGATION|STOCK|DOMESTIC|COMMERCIAL|INDUSTRIAL|MUNICIPAL", c["Uses"].upper()):
                notes.append((wr, st, f"use not accounted: {c['Uses']}")); continue
            total = fnum(c["RateCfs"]); uses = [("IRRIGATION (no report: season 04/01-10/31 assumed)", doy("04/01"), doy("10/31"), total)]
            basis = "POD export"
        if not uses: notes.append((wr, st, f"no accounted use ({c['Uses']})")); continue
        on = lambda d, a, b: a <= d <= b if a <= b else (d >= a or d <= b)
        daily = [min(total, sum(q for _, a, b, q in uses if on(d, a, b))) for d in range(1, 366)]
        if max(daily) <= 0: notes.append((wr, st, "zero rate")); continue
        # runs of equal daily rate -> rows
        d0 = 0
        for d in range(1, 366):
            if d == 365 or daily[d] != daily[d0]:
                if daily[d0] > 0:
                    rows.append({"Station": st, "Priority": pr, "RateCfs": round(daily[d0], 3), "SeasonStartDoy": d0 + 1, "SeasonEndDoy": d,
                                 "WaterRight": wr, "Uses": "; ".join(sorted({u[0] for u in uses})), "Basis": basis, "Owner": c["Owner"][:80],
                                 "Link": c["Link"], "AltStations": ";".join(alt), "Note": ""})
                d0 = d
        per_right[wr] = (st, pr, max(daily))
        if alt: notes.append((wr, st, "also authorized at " + ";".join(alt) + " (the whole rate is placed at the first POD)"))
    # combined limits (X35 and similar): "Rights A, B and C when combined shall not exceed a total diversion rate of N cfs"; the junior
    # rights are trimmed so the rights at one station never add up to more than N
    for wr, r in REP.items():
        for cnd in r.get("Conditions", []):
            m = re.search(r"Rights?\s+(.*?)\s+when combined shall not exceed a total diversion rate of\s+([\d.]+)\s*cfs", cnd["Text"], re.I)
            if not m: continue
            names = [norm_wr(re.sub(r"^0+", "", x.strip())) for x in re.split(r",\s*|\s+and\s+", m.group(1)) if x.strip()]
            names = [re.sub(r"^0*(\d+)-0*", r"\1-", x) for x in names]
            lim = float(m.group(2))
            inn = sorted((per_right[x][1], x) for x in names if x in per_right)
            if len(inn) < 2: continue
            if len({per_right[x][0] for _, x in inn}) > 1: continue        # different diversions: left for the water-user stage
            used = 0.0
            for _, x in inn:
                cap = max(0.0, lim - used); mx = per_right[x][2]
                if mx > cap + 1e-9:
                    k = cap / mx if mx > 0 else 0.0
                    for row in rows:
                        if row["WaterRight"] == x and not row["Note"].startswith("combined"):
                            row["RateCfs"] = round(row["RateCfs"] * k, 3); row["Note"] = f"combined limit {lim:g} cfs with " + ", ".join(y for _, y in inn if y != x)
                    notes.append((x, per_right[x][0], f"trimmed {mx:g} -> {cap:g} cfs by the combined limit of {lim:g} cfs ({', '.join(y for _, y in inn)})"))
                    per_right[x] = (per_right[x][0], per_right[x][1], cap)
                used += min(mx, cap)
    for r in rows: r.setdefault("RightType", "Diversion"); r.setdefault("EffectivePriority", r["Priority"]); r.setdefault("Subordinated", "")
    # ---- power rights: non-consumptive calls at the plant (the engine treats them like instream rights: reserved at the plant's node,
    # available to users below it). A right whose conditions subordinate it to later rights is placed behind every later right
    # (EffectivePriority = its priority + 250 years, which keeps the subordinated rights in their own order). Plants without a node are noted.
    for wr, (plant, why) in POWER_PLANTS.items():
        r = REP.get(wr)
        if not r or not r.get("Found") or "active" not in r.get("StatusText", "").lower(): notes.append((wr, plant or "", "power right: no active report")); continue
        if not plant: notes.append((wr, "", f"power right without a model node: {why}")); continue
        q = rate_of(r.get("Total"))
        if not q: notes.append((wr, plant, "power right without a cfs rate")); continue
        m_, d_, y_ = (int(v) for v in r["Priority"].split("/"))
        sub = [c["Text"] for c in r.get("Conditions", []) if "subordinat" in c["Text"].lower()]
        eff = f"{y_ + 250:04d}-{m_:02d}-{d_:02d}" if sub else f"{y_:04d}-{m_:02d}-{d_:02d}"
        rows.append({"Station": plant, "Priority": f"{y_:04d}-{m_:02d}-{d_:02d}", "RateCfs": q, "SeasonStartDoy": 1, "SeasonEndDoy": 365, "WaterRight": wr,
                     "Uses": "POWER", "Basis": "report", "Owner": r.get("Owner", "")[:80], "Link": why, "AltStations": "", "RightType": "Power",
                     "EffectivePriority": eff, "Subordinated": (sub[0][:160] if sub else ""), "Note": ""})
        per_right[wr] = (plant, rows[-1]["Priority"], q)
    rows = [r for r in rows if r["RateCfs"] > 0]
    cols = ["Station", "Priority", "RateCfs", "SeasonStartDoy", "SeasonEndDoy", "WaterRight", "RightType", "EffectivePriority", "Subordinated", "Uses", "Basis", "Owner", "Link", "AltStations", "Note"]
    with open(os.path.join(LED, "idwr_model_rights.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=cols); w.writeheader(); w.writerows(sorted(rows, key=lambda r: (r["Priority"], r["Station"], r["WaterRight"], r["SeasonStartDoy"])))
    with open(os.path.join(LED, "idwr_model_rights_notes.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f); w.writerow(["WaterRight", "Station", "Note"]); w.writerows(sorted(notes))
    # ---- comparison with the 2011 Fortran file, per diversion (largest rate in force on any one day, all priorities)
    names = {}
    for r in csv.DictReader(open(os.path.join(REPO, "basins", "snake_wd01", "station_registry.csv"), encoding="utf-8")):
        if r["DplName"] and r["Year"] <= "2011": names[r["Station"]] = r["DplName"]
    fort = collections.defaultdict(float); fort_pr = collections.defaultdict(set)
    for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
        if r["Year"] == "2011" and r["Station"] not in res_stns: fort[r["Station"]] += fnum(r["LegacyRateCfs"]); fort_pr[r["Station"]].add(r["Priority"])
    idwr = collections.defaultdict(float); idwr_n = collections.defaultdict(set); idwr_pr = collections.defaultdict(set)
    for wr, (st, pr, mx) in per_right.items(): idwr[st] += mx; idwr_n[st].add(wr); idwr_pr[st].add(pr)
    with open(os.path.join(LED, "idwr_vs_fortran.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["Station", "Diversion", "Fortran2011Cfs", "IdwrCfs", "DifferenceCfs", "IdwrRights", "FortranPriorities", "IdwrPriorities", "PrioritiesOnlyInFortran", "PrioritiesOnlyInIdwr", "InModel"])
        for st in sorted(set(fort) | set(idwr), key=lambda s: -abs(idwr.get(s, 0) - fort.get(s, 0))):
            a, b = fort.get(st, 0.0), idwr.get(st, 0.0)
            w.writerow([st, names.get(st, ""), round(a, 3), round(b, 3), round(b - a, 3), len(idwr_n[st]), len(fort_pr[st]), len(idwr_pr[st]),
                        "; ".join(sorted(fort_pr[st] - idwr_pr[st])), "; ".join(sorted(idwr_pr[st] - fort_pr[st])), "IDWR" if st in idwr else "Fortran only"])
    tot_f, tot_i = sum(fort.values()), sum(idwr.values())
    only_f = {s for s in fort if s not in idwr}
    print(f"IDWR table: {len(per_right)} rights, {len(rows)} rows, {len(idwr)} diversions, {tot_i:,.0f} cfs; Fortran 2011: {len(fort)} diversions, {tot_f:,.0f} cfs")
    print(f"diversions only in the Fortran (kept from the Fortran in the model): {len(only_f)} ({sum(fort[s] for s in only_f):,.0f} cfs)")
    print(f"notes: {collections.Counter(n[2].split(':')[0].split(' (')[0][:40] for n in notes).most_common(8)}")

if __name__ == "__main__":
    mode = sys.argv[1] if len(sys.argv) > 1 else "select"
    if mode == "select": select(sys.argv[2] if len(sys.argv) > 2 else r"C:/Users/gdnewton/Downloads/WaterRightPods.csv")
    elif mode == "build": build()
