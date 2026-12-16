import os, re

root = r"D:\Data\BoiseRiver"
row_re = re.compile(r"^\s*(\d{8})\s+([A-Z0-9 &/#.-]+?)\s+((?:-?\d+\.\d\s+)*-?\d+\.\d)\s*$")

for wy in range(2015, 2027):
    storpt = os.path.join(root, str(wy), f"BOIA{wy}.STORPT")
    if not os.path.exists(storpt):
        continue
    txt = open(storpt, encoding="utf-8").read()
    t31, t32, names = {}, {}, {}
    mode = None
    for line in txt.splitlines():
        if re.search(r"TABLE\s+3\.1\b", line): mode = "3.1"
        elif re.search(r"TABLE\s+3\.2\b", line): mode = "3.2"
        elif re.search(r"TABLE\s+3\b", line) and "CONTINUED" not in line and mode is None: mode = "3.1"
        elif re.search(r"TABLE\s+3\s*\(CONTINUED\)", line): mode = "3.2"
        elif re.search(r"TABLE\s+[456]\b", line): mode = None

        m = row_re.match(line)
        if not m or mode is None:
            continue
        stn, nm = int(m.group(1)), m.group(2).strip()
        if "TOTAL" in nm:
            continue
        nums = [float(x) for x in m.group(3).split()]
        names[stn] = nm
        if mode == "3.1" and len(nums) >= 7:
            t31[stn] = nums
        elif mode == "3.2" and len(nums) >= 9:
            t32[stn] = nums

    out_lines = []
    for stn in sorted(names):
        n1 = t31.get(stn, [0.0]*7)
        n2 = t32.get(stn, [0.0]*9)
        t2_ar = n1[1]
        t3_lp = n1[4]
        t4_arlf = n2[0]
        t5_lplf = n2[3]
        tot_cry = n2[6]
        t1_arr = max(0.0, round(tot_cry - (t2_ar + t3_lp + t4_arlf + t5_lplf), 1))
        out_lines.append(f"{stn:8d} {names[stn]:<21.21s}{t1_arr:8.1f}{t2_ar:8.1f}{t3_lp:8.1f}{t4_arlf:7.1f}{t5_lplf:7.1f}     0.0     0.0")

    stocry_path = os.path.join(root, str(wy), f"BOIA{wy}.STOCRY")
    with open(stocry_path, "w", encoding="utf-8") as f:
        f.write("\n".join(out_lines) + ("\n" if out_lines else ""))
    print(f"WY {wy}: wrote {len(out_lines)} spaceholder carryover rows -> {stocry_path}")
