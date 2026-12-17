"""Fetch and parse IDWR water right reports (public: research.idwr.idaho.gov ... WaterRightReport?basin=&seq=&suffix=).
Usage: python scripts/fetch_idwr_reports.py <cache_dir> <right numbers file or comma list> [out_json]
Caches each page as <cache_dir>/<right>.html (one request per second, cached pages are not fetched again) and writes the parsed
reports to basins/snake_wd01/rights_ledger/idwr_reports.json: status, priority, source, points of diversion, uses (from, to, rate,
volume), total rate, conditions (code + text) and dates."""
import html, json, os, re, sys, time, urllib.request
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
URL = "https://research.idwr.idaho.gov/apps/shared/WrExtSearch/Reports/WaterRightReport?basin={b}&seq={s}&suffix={x}"

def split_number(wr):
    m = re.fullmatch(r"(\d+)-(\d+)([A-Z]*)", wr.strip().upper())
    return (m.group(1), m.group(2), m.group(3)) if m else None

def text_lines(page):
    x = re.sub(r"<script.*?</script>|<style.*?</style>", "", page, flags=re.S)
    x = re.sub(r"<(tr|br|p|div|h\d|li)[^>]*>", "\n", x); x = re.sub(r"<t[dh][^>]*>", "\t", x); x = re.sub(r"<[^>]+>", "", x)
    return [l.strip() for l in html.unescape(x).splitlines() if l.strip().strip("\t").strip()]

def section(lines, start, stops):
    out, on = [], False
    for l in lines:
        if not on and l.startswith(start): on = True; continue
        if on and any(l.startswith(s) for s in stops): break
        if on: out.append(l)
    return out

def parse(page, wr):
    L = text_lines(page)
    head = next((l for l in L if l.startswith("Water Right Report")), "")
    if not head: return {"WaterRight": wr, "Found": False}
    get = lambda k: next((l.split(":", 1)[1].strip() for l in L if l.replace(" ", "").startswith(k.replace(" ", "") + ":")), "")
    cells = lambda sec: [c.strip() for l in sec for c in l.split("\t") if c.strip()]
    uses = []
    u = cells(section(L, "Water Uses", ["Places of Use", "TOTAL"]))
    u = u[5:] if u[:1] == ["Beneficial Use"] else u
    i = 0
    while i + 3 < len(u):
        use, fr, to, rate = u[i], u[i + 1], u[i + 2], u[i + 3]
        vol = ""
        if i + 4 < len(u) and re.search(r"AFA|AF$", u[i + 4]): vol = u[i + 4]; i += 1
        if re.fullmatch(r"\d\d/\d\d", fr) and re.fullmatch(r"\d\d/\d\d", to):
            uses.append({"Use": use, "From": fr, "To": to, "Rate": rate, "Volume": vol}); i += 4
        else: i += 1
    total = next((L[k + 1].replace("\t", " ").strip() for k, l in enumerate(L) if l.startswith("TOTAL") and k + 1 < len(L)), "")
    cond, c = [], cells(section(L, "Conditions", ["Water Supply Bank", "Dates", "Other Information", "Close"]))
    c = c[2:] if c[:2] == ["Code", "Condtions"] or c[:2] == ["Code", "Conditions"] else c
    k = 0
    while k < len(c):
        if re.fullmatch(r"[A-Z]?\d{2,3}|[A-Z]\d\d", c[k]) and k + 1 < len(c): cond.append({"Code": c[k], "Text": c[k + 1]}); k += 2
        else: cond.append({"Code": "", "Text": c[k]}); k += 1
    pods = cells(section(L, "Points Of Diversion", ["Water Uses"]))
    m = re.search(r"\(\s*([^)]*)\)", head)
    return {"WaterRight": wr, "Found": True, "StatusText": m.group(1).strip() if m else "", "Priority": get("Priority Date"), "Basis": get("Basis"),
            "Status": get("Status"), "Owner": "; ".join(L[j + 1].strip("	 ") for j, l in enumerate(L[:-1]) if l.strip("	 ") == "Current Owner"),
            "PodCells": pods[10:] if pods[:1] == ["Source"] else pods, "Uses": uses, "Total": total, "Conditions": cond,
            "DecreedDate": get("Decreed Date"), "LicensedDate": get("Licensed Date"), "PermitApproved": get("Permit Approved Date")}

def main():
    cache = sys.argv[1]; os.makedirs(cache, exist_ok=True)
    src = sys.argv[2]
    nums = [x.strip() for x in (open(src, encoding="utf-8").read().split() if os.path.exists(src) else src.split(",")) if x.strip()]
    out_p = sys.argv[3] if len(sys.argv) > 3 else os.path.join(REPO, "basins", "snake_wd01", "rights_ledger", "idwr_reports.json")
    have = json.load(open(out_p, encoding="utf-8")) if os.path.exists(out_p) else {}
    fetched = 0
    for wr in dict.fromkeys(nums):
        parts = split_number(wr)
        if not parts: continue
        fp = os.path.join(cache, f"{wr}.html")
        if not os.path.exists(fp):
            req = urllib.request.Request(URL.format(b=parts[0], s=parts[1], x=parts[2]), headers={"User-Agent": "water-accounting-research-client"})
            try:
                with urllib.request.urlopen(req, timeout=60) as r: open(fp, "wb").write(r.read())
                fetched += 1; time.sleep(1.0)
            except Exception as ex:
                print("failed", wr, ex); continue
        have[wr] = parse(open(fp, encoding="utf-8", errors="replace").read(), wr)
    json.dump(have, open(out_p, "w", encoding="utf-8"), indent=1)
    print(f"{len(have)} reports parsed ({fetched} fetched now) -> {out_p}")

if __name__ == "__main__":
    main()
