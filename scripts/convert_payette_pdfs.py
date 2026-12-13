import os, re, sys, csv, glob, shutil
from datetime import date, timedelta
from pypdf import PdfReader

pdf_root      = r"C:\Users\gdnewton\Desktop\IDWR_WD01_Reports\PayetteRiver"
output_root   = r"D:\Data\PayetteRiver"
template_year = r"D:\Data\PayetteRiver\2011"

REACH_STATIONS = {
    1: "13235000", 2: "13236500", 3: "13238400", 11: "13238500", 4: "13239000",
    5: "13245000", 17: "13245400", 6: "13246000", 7: "13247500", 8: "13249500",
    9: "13249750", 13: "13250000", 12: "13250150", 10: "13251000",
}
RESERVOIR_STATIONS = {
    1: "13236000", 2: "13238300", 3: "13238500", 4: "13244500", 5: "13249450",
}
MONTHS = {"JAN":1,"FEB":2,"MAR":3,"APR":4,"MAY":5,"JUN":6,"JUL":7,"AUG":8,"SEP":9,"OCT":10,"NOV":11,"DEC":12}

stn_type, div_lookup, dpl_ordered = {}, {"BLUE WATER": ("13237050", "D")}, []
if os.path.exists(os.path.join(template_year, "PAYWRA.HST")):
    for line in open(os.path.join(template_year, "PAYWRA.HST"), encoding="utf-8", errors="ignore"):
        if len(line) >= 9 and line[:8].isdigit():
            stn_type.setdefault(line[:8], line[8])
if os.path.exists(os.path.join(template_year, "PAYWRA.DPL")):
    for line in open(os.path.join(template_year, "PAYWRA.DPL"), encoding="utf-8", errors="ignore"):
        m = re.match(r"^\s*(\d{8})\s+\d+\s+(?:[01]\s+1)?(.+?)\s*$", line)
        if m and m.group(1) not in RESERVOIR_STATIONS.values():
            sid, nm = m.group(1), m.group(2).strip().upper()
            tc = stn_type.get(sid, "D")
            dpl_ordered.append((sid, tc, nm))
            div_lookup[nm] = (sid, tc)
            div_lookup.setdefault(nm[:16].strip(), (sid, tc))

def resolve_actual_date(rep_dt, mon_str, day_int):
    m = MONTHS[mon_str.upper()]
    for delta in range(-15, 3):
        cand = rep_dt + timedelta(days=delta)
        if cand.month == m and cand.day == day_int:
            return cand
    return date(rep_dt.year - 1 if (rep_dt.month == 1 and m == 12) else rep_dt.year, m, day_int)

hdr_re = re.compile(r"WATER DISTRICT 65 - PAYETTE RIVER FLOW ACCOUNTING.*-\s+([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
div_hdr_re = re.compile(r"DIVERSION DATA\s*-\s*([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
rch_re = re.compile(r"^(?:\d{1,2}\s+)?(\d{1,2})\s+([A-Z0-9 /#.-]+?)\s+(\*?)\s*([A-Za-z]{3})\s+(\d{1,2})\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(\d{8})(?:\s+\d{1,2})?\s*$")
res_re = re.compile(r"^(?:\d{1,2}\s+)?([1-6])\s+(DEADWOOD|UPPER LAKES|PAYETTE|CASCADE|BLACK CANYON|L PAYETTE)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)")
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
                if sid and act_dt <= date(wy, 10, 31):
                    hst.append(f"{sid}F{act_dt.year}{act_dt.timetuple().tm_yday:03d}{vals[0]:7.1f}")
                continue
            ms = res_re.match(line)
            if ms:
                rid, rvals = int(ms.group(1)), [float(ms.group(i)) for i in range(3, 9)]
                res.append([rep_iso, rid, ms.group(2).strip()] + rvals)
                if rid in RESERVOIR_STATIONS:
                    hst.append(f"{RESERVOIR_STATIONS[rid]}R{rep_jd}{rvals[1]:9.1f}")
                continue
            if div_line_re.match(line) and "REACH FLOWS" not in line and "RESERVOIR" not in line and "DIVERSION" not in line:
                cd = re.sub(r"\s+\d{1,2}\s*$", "", re.sub(r"^\d{1,2}\s+(?=\d{1,3}\s+[A-Za-z0-9])", "", line))
                for md in div_re.finditer(cd):
                    dnum, dname = int(md.group(1)), md.group(2).strip()
                    divn, stor, used, rmng = int(md.group(3)), int(md.group(4)), int(md.group(5)), int(md.group(6))
                    divs.append([rep_iso, dnum, dname, divn, stor, used, rmng])
                    key = dname.upper()
                    hit = div_lookup.get(key) or div_lookup.get(key[:16].strip())
                    if not hit and 2 <= dnum <= len(dpl_ordered) + 1:
                        hit = (dpl_ordered[dnum - 2][0], dpl_ordered[dnum - 2][1])
                    if hit:
                        hst.append(f"{hit[0]}{hit[1]}{rep_jd}{float(divn):7.1f}")
    return pages, reaches, res, divs, hst

for wy in range(2017, 2027):
    acct_pdf = os.path.join(pdf_root, f"{wy}-payette-wr-accounting-report.pdf")
    if not os.path.exists(acct_pdf):
        continue
    yr_dir = os.path.join(output_root, str(wy))
    os.makedirs(yr_dir, exist_ok=True)
    pages, reaches, res, divs, hst = parse_accounting_pdf(acct_pdf)
    open(os.path.join(yr_dir, f"PAYA{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(pages))
    hst_set = sorted(set(hst))
    open(os.path.join(yr_dir, "PAYWRA.HST"), "w", encoding="utf-8").write("\n".join(hst_set) + ("\n" if hst_set else ""))
    for fn, hdr, rows in [
        (f"payette_{wy}_reaches.csv", ["ReportDate","ActualDate","ReachId","ReachName","IsEstimated","ActualFlowCfs","NaturalFlowCfs","RemainingNatFlowCfs","PowerFlowCfs","StoredFlowCfs","ReservoirEvapCfs","NatFlowDivCfs","TotalReachDivCfs","ReachGainCfs","LastRight"], reaches),
        (f"payette_{wy}_reservoirs.csv", ["Date","ReservoirId","ReservoirName","PrevContentAf","CurrContentAf","ChangeContentCfs","AccruedStorageCfs","TotalStoredAf","TotalEvapAf"], res),
        (f"payette_{wy}_diversions.csv", ["Date","DiversionId","DiversionName","TotalDivnCfs","StoredDivnCfs","StorageUsedAf","StorageRemainingAf"], divs),
    ]:
        with open(os.path.join(yr_dir, fn), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(hdr); w.writerows(rows)
    stor_pdf = os.path.join(pdf_root, f"{wy}-payette-storage-report.pdf")
    if os.path.exists(stor_pdf):
        spages = [p.extract_text() or "" for p in PdfReader(stor_pdf).pages if (p.extract_text() or "").strip()]
        open(os.path.join(yr_dir, f"PAYSTO{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(spages))
    if os.path.isdir(template_year):
        for fn_tpl in ["PAYWRA.DPL", "PAYWRA.IND", "PAYCAN.IND", "PAYSYS.IND"]:
            src_f = os.path.join(template_year, fn_tpl)
            if os.path.exists(src_f):
                shutil.copy2(src_f, os.path.join(yr_dir, fn_tpl))
    print(f"WY {wy}: {len(pages)} pages | {len(reaches)} reach rows | {len(res)} res rows | {len(divs)} div rows | {len(hst_set)} .HST recs")



