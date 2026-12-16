import os, re, sys, csv, glob, shutil
from datetime import date
from pypdf import PdfReader

pdf_root, output_root, template_year = sys.argv[1], sys.argv[2], sys.argv[3]

REACH_STATIONS = {
    1: ("13185000", "TWIN SPRINGS"), 2: ("13186000", "FEATHERVILLE"),
    3: ("13190000", "FTHRVL TO ANDERSN RANCH"), 4: ("13194000", "ANDSN RANCH TO ARROWROCK"),
    5: ("13200000", "MORES CREEK"), 6: ("13201500", "ARROWROCK TO LUCKY PEAK"),
    7: ("13202000", "LUCKY PEAK TO DIVSN DAM"), 8: ("13205500", "DIVSN DAM TO BOISE"),
    9: ("13206000", "BOISE TO GLENWOOD BR"), 10: ("13210050", "GLENWOOD BR TO MIDDLTN"),
    11: ("13211000", "MIDDLETON TO CALDWELL"), 12: ("13212500", "CALDWELL TO NOTUS"),
    13: ("13213000", "NOTUS TO PARMA"),
}
RESERVOIR_STATIONS = {1: "13190000", 2: "13194000", 3: "13201500", 4: "13201950"}
MONTHS = {"JAN":1,"FEB":2,"MAR":3,"APR":4,"MAY":5,"JUN":6,"JUL":7,"AUG":8,"SEP":9,"OCT":10,"NOV":11,"DEC":12}

hdr_re = re.compile(r"WATER DISTRICT 63 - BOISE RIVER FLOW ACCOUNTING.*-\s+([A-Za-z]{3})\s+(\d{1,3}),\s+(\d{4})", re.I)
rch_re = re.compile(
    r"^(?:\d{1,3}\s+)?(\d{1,3})\s+([A-Z0-9 /#-]+?)\s+(\*?)\s*([A-Za-z]{3})\s+(\d{1,3})\s+"
    r"(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+"
    r"(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(\d{8})(?:\s+\d{1,3})?\s*$"
)
res_re = re.compile(
    r"^(?:\d{1,3}\s+)?([1-4])\s+(ANDERSON RANCH|ARROWROCK|LUCKY PEAK|DIVERSION DAM)\s+"
    r"(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)\s+(-?\d+\.\d*)"
)
div_line_re = re.compile(r"^(?:\d{1,3}\s+)?\d{1,3}\s+[A-Za-z]")
div_re = re.compile(
    r"(\d{1,3})\s+([A-Za-z0-9 ./#()-]+?)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(?=\s+\d{1,3}\s+|\s*$)"
)

def parse_accounting_pdf(pdf_path):
    reader = PdfReader(pdf_path)
    pages, reaches, res, divs, hst = [], [], [], [], []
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
        dt_iso = current_dt.isoformat()
        jdate = f"{current_dt.year}{current_dt.timetuple().tm_yday:03d}"
        for raw_line in txt.splitlines():
            line = raw_line.strip()
            if not line:
                continue
            mr = rch_re.match(line)
            if mr:
                rn, rname, est = int(mr.group(1)), mr.group(2).strip(), int(mr.group(3) == "*")
                vals = [float(mr.group(i)) for i in range(6, 15)]
                reaches.append([dt_iso, rn, rname, est] + vals + [mr.group(15)])
                sid = REACH_STATIONS[rn][0]
                hst.append(f"{sid}F{jdate}{vals[0]:7.1f}")
                if vals[7] > 0:
                    hst.append(f"{sid}D{jdate}{vals[7]:7.1f}")
                continue
            ms = res_re.match(line)
            if ms:
                rid = int(ms.group(1))
                rvals = [float(ms.group(i)) for i in range(3, 9)]
                res.append([dt_iso, rid, ms.group(2).strip()] + rvals)
                hst.append(f"{RESERVOIR_STATIONS[rid]}R{jdate}{rvals[1]:7.1f}")
                continue
            if div_line_re.match(line) and "REACH FLOWS" not in line and "RESERVOIR" not in line and "DIVERSION NUMBER" not in line:
                clean_div = re.sub(r"^\d{1,3}\s+(?=\d{1,3}\s+[A-Za-z])", "", line)
                clean_div = re.sub(r"\s+\d{1,3}\s*$", "", clean_div)
                for md in div_re.finditer(clean_div):
                    divs.append([dt_iso, int(md.group(1)), md.group(2).strip(), int(md.group(3)), int(md.group(4)), int(md.group(5)), int(md.group(6))])
    return pages, reaches, res, divs, hst

def parse_storage_pdf(pdf_path):
    reader = PdfReader(pdf_path)
    pages, space, net = [], [], []
    t2 = re.compile(r"^(?:\d{1,3}\s+)?(\d{8})\s+([A-Z0-9 &/#.-]+?)\s+(\d+\.\d)\s+(\d+\.\d)\s+(\d+\.\d)\s+(\d+\.\d)\s+(\d+\.\d)\s+(\d+\.\d)(?:\s+\d{1,3})?\s*$")
    t4 = re.compile(r"^(?:\d{1,3}\s+)?(\d{8})\s+([A-Z0-9 &/#.-]+?)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)(?:\s+\d{1,3})?\s*$")
    tbl = 0
    for p in reader.pages:
        txt = p.extract_text() or ""
        if not txt.strip():
            continue
        pages.append(txt)
        for raw_line in txt.splitlines():
            line = raw_line.strip()
            m_tbl = re.search(r"TABLE\s+([2-6])\b", line); tbl = int(m_tbl.group(1)) if m_tbl else tbl
            if tbl == 2 and t2.match(line):
                m = t2.match(line)
                space.append([m.group(1), m.group(2).strip()] + [float(m.group(i)) for i in range(3, 9)])
            elif tbl == 4 and t4.match(line):
                m = t4.match(line)
                net.append([m.group(1), m.group(2).strip()] + [float(m.group(i)) for i in range(3, 11)])
    return pages, space, net

for acct_pdf in sorted(glob.glob(os.path.join(pdf_root, "*-boise-wr-accounting-report.pdf"))):
    wy = int(os.path.basename(acct_pdf)[:4])
    yr_dir = os.path.join(output_root, str(wy))
    os.makedirs(yr_dir, exist_ok=True)
    pages, reaches, res, divs, hst = parse_accounting_pdf(acct_pdf)
    open(os.path.join(yr_dir, f"BOIA{wy}.RPT"), "w", encoding="utf-8").write("\n\f\n".join(pages))
    open(os.path.join(yr_dir, f"BOIA{wy}.HST"), "w", encoding="utf-8").write("\n".join(sorted(hst)) + ("\n" if hst else ""))
    for fn, hdr, rows in [
        (f"boise_{wy}_reaches.csv", ["Date","ReachId","ReachName","IsEstimated","ActualFlowCfs","NaturalFlowCfs","RemainingNatFlowCfs","OperationFlowCfs","StoredFlowCfs","ReservoirEvapCfs","NatFlowDivCfs","TotalReachDivCfs","ReachGainCfs","LastRight"], reaches),
        (f"boise_{wy}_reservoirs.csv", ["Date","ReservoirId","ReservoirName","PrevContentAf","CurrContentAf","ChangeContentCfs","AccruedStorageCfs","TotalStoredAf","TotalEvapAf"], res),
        (f"boise_{wy}_diversions.csv", ["Date","DiversionId","DiversionName","TotalDivnCfs","StoredDivnCfs","StorageUsedAf","StorageRemainingAf"], divs),
    ]:
        with open(os.path.join(yr_dir, fn), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(hdr); w.writerows(rows)
    stor_pdf = os.path.join(pdf_root, f"{wy}-boise-storage-report.pdf")
    if os.path.exists(stor_pdf):
        spages, space, net = parse_storage_pdf(stor_pdf)
        open(os.path.join(yr_dir, f"BOIA{wy}.STORPT"), "w", encoding="utf-8").write("\n\f\n".join(spages))
        with open(os.path.join(yr_dir, f"boise_{wy}_storage_space.csv"), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(["UserId","UserName","ArrowrockAf","AndersonRanchAf","LuckyPeakAf","AndersonLastFillAf","LuckyPeakLastFillAf","TotalSpaceAf"]); w.writerows(space)
        with open(os.path.join(yr_dir, f"boise_{wy}_storage_net.csv"), "w", newline="", encoding="utf-8") as f:
            w = csv.writer(f); w.writerow(["UserId","UserName","ArrowrockAf","AndersonRanchAf","LuckyPeakAf","SubtotalAf","TransfersAf","RentalPoolAf","TotalBeforeLossAf","TotalAfterLossAf"]); w.writerows(net)
    if os.path.isdir(template_year):
        for ext in ("DPL", "RTS", "DIVTTL"):
            m = glob.glob(os.path.join(template_year, f"*.{ext}*"))
            if m: shutil.copy2(m[0], os.path.join(yr_dir, f"BOIA{wy}.{ext}"))
    print(f"WY {wy}: {len(pages)} pages | {len(reaches)} reach rows | {len(res)} res rows | {len(divs)} div rows")


