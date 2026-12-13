import os, re, csv, glob, shutil
from datetime import date, timedelta
from pypdf import PdfReader

pdf_root      = r"C:\Users\gdnewton\Desktop\IDWR_WD01_Reports\BigLost"
output_root   = r"D:\Data\BigLostRiver"
template_dpl  = r"D:\Data\BigLostRiver\2001\BLA2001.DPL"
template_year = r"D:\Data\BigLostRiver\2008"

REACH_STATIONS = {
    10: "13120500", 8: "13126100", 7: "13127000", 6: "13130500",
    5: "13132100", 4: "13132350", 2: "13132390", 1: "13132500",
}
MONTHS = {"JAN":1,"FEB":2,"MAR":3,"APR":4,"MAY":5,"JUN":6,"JUL":7,"AUG":8,"SEP":9,"OCT":10,"NOV":11,"DEC":12}

div_lookup = {}
if os.path.exists(template_dpl):
    for line in open(template_dpl, encoding="utf-8", errors="ignore"):
        m = re.match(r"^\s*(\d{8})\s+\d+\s+(?:1\s+1\s+)?(.+?)\s*$", line)
        if m and m.group(1) != "13126000":
            sid, nm = m.group(1), m.group(2).strip().upper().replace("_", " ")
            div_lookup[nm] = sid
            div_lookup[nm.replace(" ", "")] = sid
            div_lookup.setdefault(nm[:14].strip(), sid)

def resolve_actual_date(rep_dt, mon_str, day_int):
    m = MONTHS[mon_str.upper()]
    for delta in range(-15, 3):
        cand = rep_dt + timedelta(days=delta)
        if cand.month == m and cand.day == day_int:
            return cand
    return date(rep_dt.year - 1 if (rep_dt.month == 1 and m == 12) else rep_dt.year, m, day_int)

hdr_re = re.compile(r"WATER DISTRICT 34 - BIG LOST RIVER FLOW ACCOUNTING.*-\s+([A-Za-z]{3})\s+(\d{1,2}),\s+(\d{4})", re.I)
rch_re = re.compile(r"^\s*(\d{1,2})\s+([A-Za-z0-9 /#-]+?)\s+(\*?)\s*([A-Za-z]{3})\s+(\d{1,2})\s+(-?\d+\.\d+)\s+(-?\d+\.\d+)\s+(-?\d+\.\d+)\s+(-?\d+\.\d+)\s+(-?\d+\.\d+)")
res_re = re.compile(r"Current Res Content\s+(-?\d+\.\d+)", re.I)
div_re = re.compile(r"(?:^|\s)(\d{1,2})\s+([A-Za-z0-9 ./#&'()-]+?)\s+(-?\d+\.\d+)\s+(-?\d+\.\d+)\s+(-?\d+\.\d+)(?=\s+\d{1,2}\s+[A-Za-z]|\s*$)")

def parse_pdf(pdf_path):
    reader = PdfReader(pdf_path)
    pages, reaches, divs, hst = [], [], [], []
    current_dt = None
    for p in reader.pages:
        txt = p.extract_text() or ""
        if not txt.strip():
            continue
        pages.append(txt)
        mh = hdr_re.search(txt)
        if mh:
            current_dt = date(int(mh.group(3)), MONTHS[mh.group(1).upper()], int(mh.group(2)))
        if current_dt is None:
            continue
        rep_iso, rep_jd = current_dt.isoformat(), f"{current_dt.year}{current_dt.timetuple().tm_yday:03d}"
        mres = res_re.search(txt)
        if mres:
            hst.append(f"13126000R{rep_jd}{float(mres.group(1)):9.1f}")
        in_div = "RCH DIVERSION" in txt
        for raw_line in txt.splitlines():
            line = raw_line.strip()
            if not line:
                continue
            if not in_div:
                mr = rch_re.match(line)
                if mr:
                    rn, rname, est = int(mr.group(1)), mr.group(2).strip(), int(mr.group(3) == "*")
                    act_dt = resolve_actual_date(current_dt, mr.group(4), int(mr.group(5)))
                    vals = [float(mr.group(i)) for i in range(6, 11)]
                    reaches.append([rep_iso, act_dt.isoformat(), rn, rname, est] + vals)
                    sid = REACH_STATIONS.get(rn)
                    if sid:
                        hst.append(f"{sid}F{act_dt.year}{act_dt.timetuple().tm_yday:03d}{vals[0]:7.1f}")
            else:
                for md in div_re.finditer(line):
                    rch, dname = int(md.group(1)), md.group(2).strip()
                    divn, stor, used = float(md.group(3)), float(md.group(4)), float(md.group(5))
                    divs.append([rep_iso, rch, dname, divn, stor, used])
                    key = dname.upper()
                    sid = div_lookup.get(key) or div_lookup.get(key.replace(" ", "")) or div_lookup.get(key[:14].strip())
                    if sid:
                        hst.append(f"{sid}D{rep_jd}{divn:7.1f}")
    return pages, reaches, divs, hst

for acct_pdf in sorted(glob.glob(os.path.join(pdf_root, "*-big-lost-wr-accounting-report*.pdf"))):
    wy = int(os.path.basename(acct_pdf)[:4])
    yr_dir = os.path.join(output_root, str(wy))
    os.makedirs(yr_dir, exist_ok=True)
    pages, reaches, divs, hst = parse_pdf(acct_pdf)
    open(os.path.join(yr_dir, f"BLA{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(pages))
    hst_set = sorted(set(hst))
    open(os.path.join(yr_dir, f"BLA{wy}.HST"), "w", encoding="utf-8").write("\n".join(hst_set) + ("\n" if hst_set else ""))
    for fn, hdr, rows in [
        (f"biglost_{wy}_reaches.csv", ["ReportDate","ActualDate","ReachId","ReachName","IsEstimated","ActualFlowCfs","TotalRchDivCfs","ExchangeFlowCfs","ReachGainCfs","ConveyLoss"], reaches),
        (f"biglost_{wy}_diversions.csv", ["Date","ReachId","DiversionName","DivnCfs","StorCfs","StorUsedAf"], divs),
    ]:
        with open(os.path.join(yr_dir, fn), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(hdr); w.writerows(rows)
    if os.path.exists(template_dpl):
        shutil.copy2(template_dpl, os.path.join(yr_dir, f"BLA{wy}.DPL"))
    if os.path.exists(os.path.join(template_year, "BLA2008.RTS")):
        shutil.copy2(os.path.join(template_year, "BLA2008.RTS"), os.path.join(yr_dir, f"BLA{wy}.RTS"))
    print(f"WY {wy}: {len(pages)} pages | {len(reaches)} reach rows | {len(divs)} div rows | {len(hst_set)} .HST recs")
