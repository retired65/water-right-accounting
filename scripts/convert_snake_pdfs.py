import os, re, sys, csv, glob, shutil
from datetime import date, timedelta
from pypdf import PdfReader

pdf_root      = r"C:\Users\gdnewton\Desktop\IDWR_WD01_Reports\SnakeRIver"
output_root   = r"D:\Data\SnakeRiver"
template_year = r"D:\Data\SnakeRiver\2005"

REACH_STATIONS = {
    1: "13011000", 33: "13022500", 34: "13023000", 35: "13027500",
    2: "13032500",  3: "13037500",  4: "13038000", 32: "13038500",
    11: "13039500", 12: "13042500", 13: "13046023", 30: "13046310",
    14: "13046510", 15: "13046995", 16: "13047600", 17: "13049500",
    10: "13050500", 18: "13055000", 19: "13055250", 47: "13055340",
    20: "13056500", 21: "13057000",  5: "13057132", 36: "13057155",
    23: "13057940", 24: "13058000", 25: "13058520", 28: "13058530",
    31: "13060000",  6: "13062500", 22: "13064500", 38: "13065500",
    39: "13075500",  7: "13077000",  8: "13081500",  9: "13088000",
}
RESERVOIR_STATIONS = {1:"13010500",2:"13032450",3:"13039000",4:"13042000",5:"13046500",6:"13057950",7:"13076500",8:"13081000",9:"13087900"}
MONTHS = {"JAN":1,"FEB":2,"MAR":3,"APR":4,"MAY":5,"JUN":6,"JUL":7,"AUG":8,"SEP":9,"OCT":10,"NOV":11,"DEC":12}

stn_type, div_lookup = {}, {}
if os.path.exists(os.path.join(template_year, "SNKA05.HST")):
    for line in open(os.path.join(template_year, "SNKA05.HST"), encoding="utf-8", errors="ignore"):
        if len(line) >= 9 and line[:8].isdigit(): stn_type.setdefault(line[:8], line[8])
if os.path.exists(os.path.join(template_year, "SNKA05.DPL")):
    for line in open(os.path.join(template_year, "SNKA05.DPL"), encoding="utf-8", errors="ignore"):
        m = re.match(r"^\s*(\d{8})\s+\d+\s+-?\d+\s+[01 ]?(.+?)\s*$", line)
        if m and m.group(1) not in RESERVOIR_STATIONS.values():
            sid, nm = m.group(1), m.group(2).strip().upper()
            tc = stn_type.get(sid, "D")
            div_lookup[nm] = (sid, tc)
            np = re.sub(r"\s*\([^)]*\)\s*", "", nm).strip()
            div_lookup.setdefault(np, (sid, tc))
            div_lookup.setdefault(np[:16].strip(), (sid, tc))

def resolve_actual_date(rep_dt, mon_str, day_int):
    m = MONTHS[mon_str.upper()]
    for delta in range(-15, 3):
        cand = rep_dt + timedelta(days=delta)
        if cand.month == m and cand.day == day_int: return cand
    return date(rep_dt.year - 1 if (rep_dt.month == 1 and m == 12) else rep_dt.year, m, day_int)

hdr_re = re.compile(r"WATER DISTRICT 01 - SNAKE RIVER FLOW ACCOUNTING.*-\s+([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
div_hdr_re = re.compile(r"DIVERSION DATA\s*-\s*([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
rch_re = re.compile(r"^(?:\d{1,2}\s+)?(\d{1,2})\s+([A-Z0-9 /#.-]+?)\s+(\*?)\s*([A-Za-z]{3})\s+(\d{1,2})\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(\d{8})(?:\s+\d{1,2})?\s*$")
res_re = re.compile(r"^(?:\d{1,2}\s+)?([1-9])\s+(JACKSON LAKE|PALISADES|HENRYS LAKE|ISLAND PARK|GRASSY LAKE|RIRIE|AMERICAN FALLS|LAKE WALCOTT|LAKE MILNER)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)")
div_line_re = re.compile(r"^(?:\d{1,2}\s+)?\d{1,3}\s+[A-Za-z0-9]")
div_re = re.compile(r"(\d{1,3})\s+([A-Za-z0-9 ./#&'()-]+?)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(?=\s+\d{1,3}\s+|\s*$)")

def parse_accounting_pdf(pdf_path):
    reader = PdfReader(pdf_path)
    pages, reaches, res, divs, hst = [], [], [], [], []
    current_dt = None
    for p in reader.pages:
        txt = p.extract_text() or ""
        if not txt.strip(): continue
        pages.append(txt)
        mh = hdr_re.search(txt) or div_hdr_re.search(txt)
        if mh: current_dt = date(int(mh.group(3)), MONTHS[mh.group(1).upper()], int(mh.group(2)))
        if current_dt is None: continue
        rep_iso, rep_jd = current_dt.isoformat(), f"{current_dt.year}{current_dt.timetuple().tm_yday:03d}"
        for raw_line in txt.splitlines():
            line = raw_line.strip()
            if not line: continue
            mr = rch_re.match(line)
            if mr:
                rn, rname, est = int(mr.group(1)), mr.group(2).strip(), int(mr.group(3) == "*")
                act_dt = resolve_actual_date(current_dt, mr.group(4), int(mr.group(5)))
                vals = [float(mr.group(i)) for i in range(6, 15)]
                reaches.append([rep_iso, act_dt.isoformat(), rn, rname, est] + vals + [mr.group(15)])
                sid = REACH_STATIONS.get(rn)
                if sid: hst.append(f"{sid}F{act_dt.year}{act_dt.timetuple().tm_yday:03d}{vals[0]:7.1f}")
                continue
            ms = res_re.match(line)
            if ms:
                rid, rvals = int(ms.group(1)), [float(ms.group(i)) for i in range(3, 9)]
                res.append([rep_iso, rid, ms.group(2).strip()] + rvals)
                hst.append(f"{RESERVOIR_STATIONS[rid]}R{rep_jd}{rvals[1]:9.1f}")
                continue
            if div_line_re.match(line) and "REACH FLOWS" not in line and "RESERVOIR" not in line and "DIVERSION NUMBER" not in line:
                cd = re.sub(r"\s+\d{1,2}\s*$", "", re.sub(r"^\d{1,2}\s+(?=\d{1,3}\s+[A-Za-z0-9])", "", line))
                for md in div_re.finditer(cd):
                    dnum, dname = int(md.group(1)), md.group(2).strip()
                    divn, stor, used, rmng = int(md.group(3)), int(md.group(4)), int(md.group(5)), int(md.group(6))
                    divs.append([rep_iso, dnum, dname, divn, stor, used, rmng])
                    key = dname.upper()
                    hit = div_lookup.get(key) or div_lookup.get(re.sub(r"\s*\([^)]*\)\s*", "", key).strip()) or div_lookup.get(key[:16].strip())
                    if hit: hst.append(f"{hit[0]}{hit[1]}{rep_jd}{float(divn):7.1f}")
    return pages, reaches, res, divs, hst

for wy in range(2015, 2027):
    acct_pdf = os.path.join(pdf_root, f"{wy}-snake-wr-accounting-report.pdf")
    if not os.path.exists(acct_pdf): acct_pdf = os.path.join(pdf_root, f"{wy}-snake-wr-accounting-report (1).pdf")
    if not os.path.exists(acct_pdf): continue
    yr_dir = os.path.join(output_root, str(wy))
    os.makedirs(yr_dir, exist_ok=True)
    pages, reaches, res, divs, hst = parse_accounting_pdf(acct_pdf)
    open(os.path.join(yr_dir, f"SNKA{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(pages))
    hst_set = sorted(set(hst))
    open(os.path.join(yr_dir, f"SNKA{wy}.HST"), "w", encoding="utf-8").write("\n".join(hst_set) + ("\n" if hst_set else ""))
    for fn, hdr, rows in [
        (f"snake_{wy}_reaches.csv", ["ReportDate","ActualDate","ReachId","ReachName","IsEstimated","ActualFlowCfs","NaturalFlowCfs","RemainingNatFlowCfs","PowerExchFlowCfs","StoredFlowCfs","ReservoirEvapCfs","NatFlowDivCfs","TotalReachDivCfs","ReachGainCfs","LastRight"], reaches),
        (f"snake_{wy}_reservoirs.csv", ["Date","ReservoirId","ReservoirName","PrevContentAf","CurrContentAf","ChangeContentCfs","AccruedStorageCfs","TotalStoredAf","TotalEvapAf"], res),
        (f"snake_{wy}_diversions.csv", ["Date","DiversionId","DiversionName","TotalDivnCfs","StoredDivnCfs","StorageUsedAf","StorageRemainingAf"], divs),
    ]:
        with open(os.path.join(yr_dir, fn), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(hdr); w.writerows(rows)
    stor_pdf = os.path.join(pdf_root, f"{wy}-snake-storage-report.pdf")
    if not os.path.exists(stor_pdf): stor_pdf = os.path.join(pdf_root, f"{wy}-snake-storage-report (1).pdf")
    if os.path.exists(stor_pdf):
        spages = [p.extract_text() or "" for p in PdfReader(stor_pdf).pages if (p.extract_text() or "").strip()]
        open(os.path.join(yr_dir, f"SNKSTO{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(spages))
    if os.path.isdir(template_year):
        for fn_tpl, fn_out in [("SNKA05.DPL", f"SNKA{wy}.DPL"), ("SNKA05.RTS", f"SNKA{wy}.RTS"), ("SNKSTO05.CRY", f"SNKSTO{wy}.CRY")]:
            src_f = os.path.join(template_year, fn_tpl)
            if os.path.exists(src_f): shutil.copy2(src_f, os.path.join(yr_dir, fn_out))
    print(f"WY {wy}: {len(pages)} pages | {len(reaches)} reach rows | {len(res)} res rows | {len(divs)} div rows | {len(hst_set)} .HST recs")

