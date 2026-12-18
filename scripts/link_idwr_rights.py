"""Which model diversion holds each IDWR right (Snake WD01): the reviewable link table for the IDWR-first rights.

Evidence per right (rights_ledger/idwr_candidates.csv):
  - POD: the diversion node nearest each IDWR point of diversion (within 300 m)
  - workbook: the 2012 WD1 rights workbook site
  - name: the IDWR POD diversion name matched to the map node name or the Fortran .DPL name of diversions within NAME_RADIUS_M
A link is automatic when the evidence agrees (or only one kind exists and it is unambiguous); otherwise it is listed for review, with
every candidate. A reviewed answer goes in rights_ledger/diversion_links_reviewed.csv (WaterRight, Station, Notes) and always wins.
    python scripts/link_idwr_rights.py
  -> rights_ledger/diversion_links.csv (one row per right), rights_ledger/diversion_links_review.csv (rights to review, by diversion)"""
import collections, csv, math, os, re

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LED = os.path.join(REPO, "basins", "snake_wd01", "rights_ledger")
NAME_RADIUS_M = 5000.0
STOP = {"CANAL", "DITCH", "PUMP", "PUMPS", "MAIN", "COMPANY", "CO", "LATERAL", "THE", "IRRIGATION", "IRR", "DIST", "DISTRICT", "AND", "RIVER",
        "SNAKE", "CREEK", "HEADGATE", "DIVERSION", "FEEDER", "NORTH", "SOUTH", "EAST", "WEST", "UPPER", "LOWER", "SIDE", "POWER", "DAM", "NO"}

def words(s):
    return {w for w in re.findall(r"[A-Z]{3,}", (s or "").upper()) if w not in STOP}

def main():
    nodes = {}
    for r in csv.DictReader(open(os.path.join(REPO, "basins", "gis_export", "snake_wd01_nodes.csv"), encoding="utf-8")):
        if r["SubtypeName"] == "Diversion" and r["StationOrGageId"]:
            try: nodes[r["StationOrGageId"]] = (r["NodeId"], r["NodeName"], float(r["LonX"]), float(r["LatY"]))
            except ValueError: pass
    dpl = {}
    for r in csv.DictReader(open(os.path.join(REPO, "basins", "snake_wd01", "station_registry.csv"), encoding="utf-8")):
        if r["DplName"] and r["Year"] <= "2011": dpl[r["Station"]] = r["DplName"]
    # map head nodes: a diversion node with a map number (not a USGS-style station) whose off-river edge leads to exactly one measured
    # canal node with a USGS-style number (e.g. DIV_14284 Aberdeen Springfield head -> DIV_13061610). Rights go to the measured canal.
    usgs = lambda s_: s_.isdigit() and int(s_) >= 10000000
    by_node = {n[0]: s_ for s_, n in nodes.items()}
    down = collections.defaultdict(set)
    for e in csv.DictReader(open(os.path.join(REPO, "basins", "gis_export", "snake_wd01_edges.csv"), encoding="utf-8")):
        a_, b_ = e["FromNodeId"], e["ToNodeId"]
        if e["SubtypeName"] != "MainstemReach" and a_ in by_node and b_ in by_node and not usgs(by_node[a_]) and usgs(by_node[b_]):
            down[by_node[a_]].add(by_node[b_])
    HEAD = {h: next(iter(d)) for h, d in down.items() if len(d) == 1}
    alias = lambda xs: [HEAD.get(x, x) for x in xs]
    fort = collections.defaultdict(float)     # Fortran rate by (station, priority), largest over the files
    for r in csv.DictReader(open(os.path.join(LED, "legacy_groups.csv"), encoding="utf-8")):
        k = (r["Station"], r["Priority"]); fort[k] = max(fort[k], float(r["LegacyRateCfs"] or 0))
    reviewed = {}
    rp = os.path.join(LED, "diversion_links_reviewed.csv")
    if os.path.exists(rp):
        for r in csv.DictReader(open(rp, encoding="utf-8")): reviewed[r["WaterRight"]] = r
    pods_xy = collections.defaultdict(list)   # POD coordinates are not in the candidates file: nearest node position stands in
    out, review = [], []
    for c in csv.DictReader(open(os.path.join(LED, "idwr_candidates.csv"), encoding="utf-8")):
        if c["Link"] == "unlinked": continue
        pod = [p.split(":") for p in c["PodStations"].split(";") if p]
        pod_st = list(dict.fromkeys(alias([s for s, _ in sorted(pod, key=lambda p: float(p[1].rstrip("m")))])))
        wb = list(dict.fromkeys(alias([s for s in c["WorkbookSites"].split(";") if s])))
        # name evidence: diversions near the POD (or near the workbook site) whose map or Fortran name shares a word with the POD name
        pw = words(c["PodNames"])
        anchor = [nodes[s] for s in pod_st + wb if s in nodes]
        name_st = []
        if pw and anchor:
            ax, ay = anchor[0][2], anchor[0][3]
            for s, n in nodes.items():
                if math.dist((ax, ay), (n[2], n[3])) <= NAME_RADIUS_M and pw & (words(n[1]) | words(dpl.get(s, ""))): name_st.append(HEAD.get(s, s))
        ev = collections.Counter()
        for s in set(pod_st): ev[s] += 1
        for s in set(wb): ev[s] += 1
        for s in set(name_st): ev[s] += 1
        best = ev.most_common()
        top = [s for s, k in best if k == best[0][1]] if best else []
        cand = set(pod_st) | set(wb)
        if c["WaterRight"] in reviewed:
            st, how = reviewed[c["WaterRight"]]["Station"], "reviewed"
        elif len(cand) > 1:
            # several PODs or sites: one right usable at any of them (shared, water-user stage 4). Placed at the candidate where the
            # Fortran carried this priority (the watermaster's lead), otherwise left for review
            lead = sorted((fort.get((s, c["Priority"]), 0.0), s) for s in cand)
            if lead[-1][0] > 0: st, how = lead[-1][1], "auto: multi-POD, Fortran lead"
            else: st, how = (top[0] if top else ""), "REVIEW"
        elif len(top) == 1 and best[0][1] >= 2:
            st, how = top[0], "auto: " + "+".join(k for k, v in (("POD", pod_st), ("workbook", wb), ("name", name_st)) if top[0] in v)
        elif len(set(pod_st + wb + name_st)) == 1:
            st, how = (pod_st + wb + name_st)[0], "auto: single candidate (" + ("POD" if pod_st else "workbook" if wb else "name") + ")"
        else:
            st, how = (top[0] if top else ""), "REVIEW"
        row = {"WaterRight": c["WaterRight"], "Priority": c["Priority"], "RateCfs": c["RateCfs"], "Uses": c["Uses"][:40], "Owner": c["Owner"][:50],
               "PodNames": c["PodNames"][:80], "PodStations": ";".join(pod_st), "WorkbookSites": ";".join(wb), "NameMatches": ";".join(sorted(set(name_st))),
               "Station": st, "Diversion": (nodes.get(st, ("", ""))[1] or dpl.get(st, "")), "Link": how, "Report": c["Report"]}
        out.append(row)
        if how == "REVIEW": review.append(row)
    cols = list(out[0].keys())
    with open(os.path.join(LED, "diversion_links.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=cols); w.writeheader(); w.writerows(out)
    # review list grouped by candidate diversion, biggest water first
    by = collections.defaultdict(list)
    for r in review: by[r["PodStations"] + "|" + r["WorkbookSites"]].append(r)
    with open(os.path.join(LED, "diversion_links_review.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["GroupCfs"] + cols + ["ReviewedStation", "Notes"]); w.writeheader()
        for k, rs in sorted(by.items(), key=lambda kv: -sum(float(r["RateCfs"] or 0) for r in kv[1])):
            g = round(sum(float(r["RateCfs"] or 0) for r in rs), 2)
            for r in sorted(rs, key=lambda r: r["Priority"]): w.writerow({"GroupCfs": g, **r, "ReviewedStation": "", "Notes": ""})
    ct = collections.Counter(r["Link"].split(" (")[0] for r in out)
    print(f"map head nodes mapped to their measured canal: {len(HEAD)} ({', '.join(f'{h}->{c_}' for h, c_ in sorted(HEAD.items())[:12])} ...)")
    print(f"{len(out)} rights: " + ", ".join(f"{k} {v}" for k, v in ct.most_common()))
    print(f"to review: {len(review)} rights ({sum(float(r['RateCfs'] or 0) for r in review):,.0f} cfs) in {len(by)} groups")

if __name__ == "__main__":
    main()
