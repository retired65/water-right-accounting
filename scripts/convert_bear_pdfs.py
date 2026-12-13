import os, re, csv, glob, shutil
from datetime import date, timedelta
from pypdf import PdfReader

pdf_root      = r"C:\Users\gdnewton\Desktop\IDWR_WD01_Reports\BearRIver"
output_root   = r"D:\Data\BearRiver"
template_year = r"D:\Data\BearRiver\2011"

REACH_STATIONS = {
    2: "10044000", 3: "10046500", 4: "10059500", 5: "10068500", 6: "10075000",
    7: "10079500", 8: "10080000", 9: "10080200", 10: "10086500", 11: "10090500",
    12: "10092700", 16: "10118000", 17: "10126000",
}
RESERVOIR_STATIONS = {
    1: "10055500", 2: "10079000", 3: "10086000", 4: "10117800",
}
MONTHS = {"JAN":1,"FEB":2,"MAR":3,"APR":4,"MAY":5,"JUN":6,"JUL":7,"AUG":8,"SEP":9,"OCT":10,"NOV":11,"DEC":12}

div_lookup, dpl_ordered = {}, []
dpl_file = os.path.join(template_year, "BARWRA.DPL")
if os.path.exists(dpl_file):
    for line in open(dpl_file, encoding="utf-8", errors="ignore"):
        m = re.match(r"^\s*(\d{8})\s+\d+\s+(?:-?\d+\s+)?(.+?)\s*$", line)
        if m and m.group(1) not in RESERVOIR_STATIONS.values():
            sid, nm = m.group(1), m.group(2).strip().upper()
            dpl_ordered.append((sid, nm))
            div_lookup[nm] = sid
            np = re.sub(r"\s*\([^)]*\)\s*", "", nm).strip()
            div_lookup.setdefault(np, sid)
            div_lookup.setdefault(np[:16].strip(), sid)

def resolve_actual_date(rep_dt, mon_str, day_int):
    m = MONTHS[mon_str.upper()]
    for delta in range(-15, 3):
        cand = rep_dt + timedelta(days=delta)
        if cand.month == m and cand.day == day_int:
            return cand
    return date(rep_dt.year - 1 if (rep_dt.month == 1 and m == 12) else rep_dt.year, m, day_int)

hdr_re = re.compile(r"BEAR RIVER FLOW ACCOUNTING.*-\s+([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
div_hdr_re = re.compile(r"DIVERSION DATA\s*-\s*([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
rch_re = re.compile(r"^(?:\d{1,2}\s+)?(\d{1,2})\s+([A-Z0-9 /#.-]+?)\s+(\*?)\s*([A-Za-z]{3})\s+(\d{1,2})\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(\d{8})(?:\s+\d{1,2})?\s*$")
res_re = re.compile(r"^(?:\d{1,2}\s+)?([1-6])\s+(BEAR LAKE|SODA|ONEIDA|CUTLER|ALEXANDER)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)")
div_line_re = re.compile(r"^(?:\d{1,2}\s+)?\d{1,3}\s+[A-Za-z0-9]")
div_re = re.compile(r"(\d{1,3})\s+([A-Za-z0-9 ./#&'()-]+?)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(?=\s+\d{1,3}\s+[A-Za-z]|\s*$)")

def parse_accounting_pdf(pdf_path):
    reader = PdfReader(pdf_path)
    pages, reaches, res, divs, hst = [], [], [], [], []
    current_dt = None
    for p in reader.pages:
        txt = p.extract_text() or ""
        if not txt.strip():
            continue
        pages.append(txt)
        mh = hdr_re.search(txt) or div_hdr_re.search(txt)
        if mh:
            current_dt = date(int(mh.group(3)), MONTHS[mh.group(1).upper()], int(mh.group(2)))
        if current_dt is None:
            continue
        rep_iso, rep_jd = current_dt.isoformat(), f"{current_dt.year}{current_dt.timetuple().tm_yday:03d}"
        for raw_line in txt.splitlines():
            line = raw_line.strip()
            if not line:
                continue
            mr = rch_re.match(line)
            if mr:
                rn, rname, est = int(mr.group(1)), mr.group(2).strip(), int(mr.group(3) == "*")
                act_dt = resolve_actual_date(current_dt, mr.group(4), int(mr.group(5)))
                vals = [float(mr.group(i)) for i in range(6, 15)]
                reaches.append([rep_iso, act_dt.isoformat(), rn, rname, est] + vals + [mr.group(15)])
                sid = REACH_STATIONS.get(rn)
                if sid:
                    hst.append(f"{sid}F{act_dt.year}{act_dt.timetuple().tm_yday:03d}{vals[0]:7.1f}")
                continue
            ms = res_re.match(line)
            if ms:
                rid, rvals = int(ms.group(1)), [float(ms.group(i)) for i in range(3, 9)]
                res.append([rep_iso, rid, ms.group(2).strip()] + rvals)
                if rid in RESERVOIR_STATIONS:
                    hst.append(f"{RESERVOIR_STATIONS[rid]}R{rep_jd}{rvals[1]:9.1f}")
                continue
            if div_line_re.match(line) and "REACH FLOWS" not in line and "RESERVOIR" not in line and "DIVERSION" not in line and "MISSING ON DAY" not in line:
                cd = re.sub(r"\s+\d{1,2}\s*$", "", re.sub(r"^\d{1,2}\s+(?=\d{1,3}\s+[A-Za-z0-9])", "", line))
                for md in div_re.finditer(cd):
                    dnum, dname = int(md.group(1)), md.group(2).strip()
                    divn, stor, used, rmng = int(md.group(3)), int(md.group(4)), int(md.group(5)), int(md.group(6))
                    divs.append([rep_iso, dnum, dname, divn, stor, used, rmng])
                    key = dname.upper()
                    sid = div_lookup.get(key) or div_lookup.get(re.sub(r"\s*\([^)]*\)\s*", "", key).strip()) or div_lookup.get(key[:16].strip())
                    if not sid and 1 <= dnum <= len(dpl_ordered):
                        sid = dpl_ordered[dnum - 1][0]
                    if sid:
                        hst.append(f"{sid}D{rep_jd}{float(divn):7.1f}")
    return pages, reaches, res, divs, hst

for acct_pdf in sorted(glob.glob(os.path.join(pdf_root, "*-bear-wr-accounting-report*.pdf"))):
    wy = int(os.path.basename(acct_pdf)[:4])
    yr_dir = os.path.join(output_root, str(wy))
    os.makedirs(yr_dir, exist_ok=True)
    pages, reaches, res, divs, hst = parse_accounting_pdf(acct_pdf)
    open(os.path.join(yr_dir, f"BARA{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(pages))
    hst_set = sorted(set(hst))
    open(os.path.join(yr_dir, "BARWRA.HST"), "w", encoding="utf-8").write("\n".join(hst_set) + ("\n" if hst_set else ""))
    for fn, hdr, rows in [
        (f"bear_{wy}_reaches.csv", ["ReportDate","ActualDate","ReachId","ReachName","IsEstimated","ActualFlowCfs","NaturalFlowCfs","RemainingNatFlowCfs","OpertnFlowCfs","StoredFlowCfs","ReservoirEvapCfs","NatFlowDivCfs","TotalReachDivCfs","ReachGainCfs","LastRight"], reaches),
        (f"bear_{wy}_reservoirs.csv", ["Date","ReservoirId","ReservoirName","PrevContentAf","CurrContentAf","ChangeContentCfs","AccruedStorageCfs","TotalStoredAf","TotalEvapAf"], res),
        (f"bear_{wy}_diversions.csv", ["Date","DiversionId","DiversionName","TotalDivnCfs","StoredDivnCfs","StorageUsedAf","StorageRemainingAf"], divs),
    ]:
        with open(os.path.join(yr_dir, fn), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(hdr); w.writerows(rows)
    if os.path.isdir(template_year):
        for fn_tpl in ["BARWRA.DPL", "BARWRA.IND", "BARCAN.IND", "BARSYS.IND", "BARWRA.RTS"]:
            src_f = os.path.join(template_year, fn_tpl)
            if os.path.exists(src_f):
                shutil.copy2(src_f, os.path.join(yr_dir, fn_tpl))
    print(f"WY {wy}: {len(pages)} pages | {len(reaches)} reach rows | {len(res)} res rows | {len(divs)} div rows | {len(hst_set)} .HST recs")
