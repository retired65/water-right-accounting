"""Review of Snake WD01 combined diversions (basin.json CombinedGroups) for network mode.
For each secondary member: whether the map has a node for it, where it sits relative to the group's A diversion, how many of the IDWR
rights linked to A have a POD at the member (a decreed alternate point of diversion = a real combined right), and which yearly .DPL files
tag it with the group. Output: basins/snake_wd01/combined_groups_review.csv"""
import json, csv, collections, re, os, glob
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
b = json.load(open(os.path.join(REPO, "basins/snake_wd01/basin.json"), encoding="utf-8-sig"))
G = collections.defaultdict(list)
for m in b["CombinedGroups"]: G[m["GroupNum"]].append(m)
N = {r["NodeId"]: r for r in csv.DictReader(open(os.path.join(REPO, "basins/gis_export/snake_wd01_nodes.csv"), encoding="utf-8"))}
node_of = {v["StationOrGageId"]: k for k, v in N.items() if v["SubtypeName"] == "Diversion" and v["StationOrGageId"]}
E = list(csv.DictReader(open(os.path.join(REPO, "basins/gis_export/snake_wd01_edges.csv"), encoding="utf-8")))
out = collections.defaultdict(list)
for e in E: out[e["FromNodeId"]].append(e)
canal = lambda e: e["ReachSubtype"] in ("3", "4")
def on_canal(a, z):
    seen, q = set(), [a]
    while q:
        x = q.pop(0)
        if x == z: return True
        if x in seen: continue
        seen.add(x); q += [e["ToNodeId"] for e in out[x] if canal(e)]
    return False
R = list(csv.DictReader(open(os.path.join(REPO, "basins/snake_wd01/rights_ledger/idwr_rights.csv"), encoding="utf-8")))
podst = lambda r: set(re.findall(r"\((\d+),", r["PodNodes"]))
dpl_tags = collections.defaultdict(list)   # station -> [(year, tag)]
for f in sorted(glob.glob(r"D:/Data/SnakeRiver/*/*.DPL")):
    y = os.path.basename(os.path.dirname(f))
    for line in open(f, encoding="latin-1"):
        m = re.match(r"\s*(\d{8})\s+\d+\s+\d+\s+(.*?)\s*$", line)
        if m:
            t = re.search(r"\((\d+[A-Z])\)", m.group(2))
            dpl_tags[m.group(1)].append((y, t.group(1) if t else "-"))
rows = []
for g, ms in sorted(G.items()):
    ms = sorted(ms, key=lambda m: m["Member"]); A = str(ms[0]["StationId"]); an = node_of.get(A)
    ar = [r for r in R if A in r["LinkedStation"].split(";")]
    for m in ms[1:]:
        s = str(m["StationId"]); bn = node_of.get(s)
        pod = [r["WaterRight"] for r in ar if s in podst(r)]
        where = "no map node" if not (an and bn) else "on A's canal (or the Dry Bed)" if on_canal(an, bn) else "A on member's canal" if on_canal(bn, an) else "separate headgate"
        tags = dpl_tags.get(s, [])
        tagged = sorted({y for y, t in tags if t.startswith(str(g))})
        if pod: verdict = "keep: A's rights name this POD (decreed combined right)"
        elif m["DirectRightsCnt"] > 0: verdict = "check: member has its own rights; pooling with A needs a decree basis"
        elif not ar: verdict = "check: A has no linked IDWR rights (storage/company account or link gap)"
        else: verdict = "check: no POD evidence; possibly a Fortran reach-order workaround or a company account"
        rows.append({"Group": g, "Tag": m["Tag"], "A_Station": A, "A_Name": ms[0]["CanalName"], "Member": s, "MemberName": m["CanalName"],
                     "MemberOwnRights": m["DirectRightsCnt"], "HasSpaceholder": m["HasSpaceholder"], "Topology": where,
                     "A_Rights": len(ar), "A_RightsWithPodAtMember": "; ".join(pod), "DplYearsTagged": ",".join(tagged),
                     "DplYearsListed": ",".join(sorted({y for y, _ in tags})), "Verdict": verdict})
p = os.path.join(REPO, "basins/snake_wd01/combined_groups_review.csv")
with open(p, "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
print(len(G), "groups,", len(rows), "members ->", p)
print(collections.Counter(r["Verdict"].split(":")[0] + ":" + r["Verdict"].split(":")[1][:40] for r in rows))
