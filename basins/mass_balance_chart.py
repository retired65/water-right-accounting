import argparse, csv, datetime, os
import tkinter as tk
from tkinter import filedialog
from matplotlib.backends.backend_tkagg import FigureCanvasTkAgg
from matplotlib.figure import Figure
import matplotlib.dates as mdates

p = argparse.ArgumentParser()
p.add_argument("--basin", required=True)
p.add_argument("--gis-dir", required=True)
p.add_argument("--save-png", default="")
p.add_argument("--start-wy", type=int, default=0)
p.add_argument("--end-wy", type=int, default=0)
p.add_argument("--no-gui", action="store_true")
args = p.parse_args()

mb_csv = os.path.join(args.gis_dir, f"{args.basin}_mass_balance_timeseries.csv")
rows = []
if os.path.exists(mb_csv):
    with open(mb_csv, "r", encoding="utf-8-sig") as f:
        for r in csv.DictReader(f):
            ds = (r.get("SimDate") or "")[:10]
            if len(ds) < 10: continue
            d = datetime.date.fromisoformat(ds)
            wy_chk = d.year + 1 if d.month >= 10 else d.year
            if args.start_wy and wy_chk < args.start_wy: continue
            if args.end_wy and wy_chk > args.end_wy: continue
            hw = float(r.get("HeadwaterInflowAf") or 0)
            ng = float(r.get("NaturalGainAf") or 0)
            rf = float(r.get("ReturnFlowAf") or 0)
            md = float(r.get("MeasuredDiversionAf") or 0)
            ad = float(r.get("AllocatedDiversionAf") or 0)
            pt = float(r.get("OutletPassThroughAf") or 0)
            fl = float(r.get("FloodReleaseAf") or 0)
            cl = float(r.get("ConveyanceLossAf") or 0)
            ds_af = float(r.get("DeltaStorageAf") or 0)
            obs_err = float(r.get("ObservedResidualAf") or 0)
            acc_err = float(r.get("AccountingResidualAf") or 0)
            rg = float(r.get("ReachGainNetAf") or 0)                  # signed reach gains (+ gain / - loss)
            pp = float(r.get("PaperMinusPhysicalAf") or 0)            # storage accounts - measured reservoir content
            ry = int(r.get("WaterYear") or wy_chk)                    # the run's water year (network dates are in outlet time)
            rows.append((d, hw, ng, rf, md, ad, pt, fl, cl, ds_af, rg, pp, ry))

rows.sort(key=lambda x: x[0])
raw_rows = list(rows)
gapped = []
for idx, r in enumerate(rows):
    if idx > 0 and (r[0] - rows[idx - 1][0]).days > 30:
        nan_d = rows[idx - 1][0] + datetime.timedelta(days=1)
        gapped.append((nan_d,) + (float("nan"),) * 11 + (r[12],))
    gapped.append(r)
rows = gapped
dates = [r[0] for r in rows]
tot_in = [r[1] + r[2] + r[3] for r in rows]
md_l = [r[4] for r in rows]
pt_l = [r[6] for r in rows]
fl_l = [r[7] for r in rows]
cl_l = [r[8] for r in rows]
ds_l = [r[9] for r in rows]
rg_l = [r[10] for r in rows]
pp_kaf_l = [r[11] / 1000.0 for r in rows]
c1 = sum(v for v in rg_l if v == v) / 1000.0

wy_map = {}
for r in raw_rows:
    d = r[0]
    wy = r[12]
    rec = wy_map.setdefault(wy, [0.0]*7)  # in, md, pt, fl, cl, ds, net reach gain
    rec[0] += (r[1] + r[2] + r[3]) / 1000.0
    rec[1] += r[4] / 1000.0
    rec[2] += r[6] / 1000.0
    rec[3] += r[7] / 1000.0
    rec[4] += r[8] / 1000.0
    rec[5] += r[9] / 1000.0
    rec[6] += r[10] / 1000.0

wys = sorted(wy_map.keys())
fig = Figure(figsize=(11.4, 8.6), dpi=105)
ax1, ax2, ax3 = fig.subplots(3, 1)

if dates:
    ax1.stackplot(dates, md_l, pt_l, fl_l, cl_l, labels=["Diversions (AF/d)", "Outlet Pass-Thru (AF/d)", "Flood Release (AF/d)", "Conveyance Loss (AF/d)"], colors=["#1a73e8", "#34a853", "#d93025", "#9334e6"], alpha=0.78)
    ax1.plot(dates, tot_in, color="#202124", linewidth=1.1, label="Total Inflows (HW + Gain + Ret)")
    ax1.plot(dates, ds_l, color="#f9ab00", linewidth=0.9, alpha=0.85, label="Storage Change dS (AF/d)")
    ax1.set_ylabel("AF / day", fontsize=9)
    _l1 = mdates.AutoDateLocator(); ax1.xaxis.set_major_locator(_l1); ax1.xaxis.set_major_formatter(mdates.ConciseDateFormatter(_l1))
    ax1.legend(loc="upper right", fontsize=7.5, ncol=3)

    # the model's own budget closes by construction (gains are residuals); these are the real checks
    ax2.plot(dates, rg_l, color="#d93025", linewidth=0.8, alpha=0.85, label="Net Reach Gain (+) / Loss (-) (AF/d)")
    ax2.axhline(0.0, color="#202124", linewidth=0.9, linestyle="--")
    ax2.set_ylabel("Reach Gain/Loss (AF/d)", fontsize=9, color="#d93025")
    _l2 = mdates.AutoDateLocator(); ax2.xaxis.set_major_locator(_l2); ax2.xaxis.set_major_formatter(mdates.ConciseDateFormatter(_l2))
    ax2b = ax2.twinx()
    ax2b.plot(dates, pp_kaf_l, color="#1a73e8", linewidth=1.2, label="Fill Counted but Not Held: Paper - Physical (kAF)")
    ax2b.set_ylabel("Paper - Physical (kAF)", fontsize=9, color="#1a73e8")
    h1, l1 = ax2.get_legend_handles_labels(); h2, l2 = ax2b.get_legend_handles_labels()
    ax2.legend(h1 + h2, l1 + l2, loc="upper right", fontsize=7.5, ncol=3)

if wys:
    wys = list(range(min(wys), max(wys) + 1))
    for y in wys: wy_map.setdefault(y, [0.0]*7)
    x = list(range(len(wys)))
    y_in = [wy_map[y][0] for y in wys]
    y_md = [wy_map[y][1] for y in wys]
    y_pt = [wy_map[y][2] for y in wys]
    y_fl = [wy_map[y][3] for y in wys]
    y_cl = [wy_map[y][4] for y in wys]
    y_ds = [wy_map[y][5] for y in wys]
    y_er = [wy_map[y][6] for y in wys]
    ax3.bar(x, y_md, label="Diversions (kAF)", color="#1a73e8")
    ax3.bar(x, y_pt, bottom=y_md, label="Pass-Thru (kAF)", color="#34a853")
    b2 = [a + b for a, b in zip(y_md, y_pt)]
    ax3.bar(x, y_fl, bottom=b2, label="Flood Rel (kAF)", color="#d93025")
    b3 = [a + b for a, b in zip(b2, y_fl)]
    ax3.bar(x, y_cl, bottom=b3, label="Conv Loss (kAF)", color="#9334e6")
    ax3.plot(x, y_in, color="#202124", marker="s", markersize=3.5, linewidth=1.2, label="Total Inflow (kAF)")
    ax3.plot(x, y_ds, color="#f9ab00", marker="^", markersize=3.5, linewidth=1.1, label="Net dS (kAF)")
    ax3.plot(x, y_er, color="#d93025", marker="o", markersize=4, linestyle="--", linewidth=1.2, label="Net Reach Gain/Loss (kAF)")
    ax3.axhline(0, color="#5f6368", linewidth=0.8)
    ax3.set_xticks(x)
    ax3.set_xticklabels([str(y) for y in wys], rotation=45, ha="right", fontsize=8)
    ax3.set_ylabel("Thousand AF / yr", fontsize=9)
    ax3.legend(loc="upper right", fontsize=7.5, ncol=4)

ax1.set_title(f"{args.basin} — Daily Basin Inflows, Outputs & Storage Change (AF/day)", fontweight="bold", fontsize=10)
ax2.set_title(f"{args.basin} — Unmeasured Reach Gain/Loss and Fill Counted in Priority but Not Held (Paper - Physical)", fontweight="bold", fontsize=10)
ax3.set_title(f"{args.basin} — Water-Year Mass Balance Summary (kAF)", fontweight="bold", fontsize=10)
for ax in (ax1, ax2, ax3): ax.grid(True, linestyle=":", alpha=0.5)
fig.tight_layout()

if args.save_png: fig.savefig(args.save_png, dpi=150, bbox_inches="tight")

if not args.no_gui:
    root = tk.Tk()
    root.title(f"IDWR Basin Mass Balance & Closure Error — {args.basin}")
    root.geometry("1150x860")
    bar = tk.Frame(root, bg="#f1f3f4"); bar.pack(fill=tk.X)
    valid_pp = [abs(e) for e in pp_kaf_l if e == e]; mean_err = (sum(valid_pp) / len(valid_pp)) if valid_pp else 0.0
    tk.Label(bar, text=f"{args.basin} ({f'WY {args.start_wy or min(wys, default=0)}-{args.end_wy or max(wys, default=0)}' if wys else 'No Data'}) Mass Balance ({len(dates):,} days) | Net Reach Gain/Loss: {c1:,.1f} kAF | Mean |Paper - Physical|: {mean_err:,.1f} kAF", font=("Segoe UI", 10, "bold"), bg="#f1f3f4", padx=10, pady=4).pack(side=tk.LEFT)
    def _save():
        fp = filedialog.asksaveasfilename(parent=root, title="Save Mass Balance PNG", initialdir=args.gis_dir, initialfile=f"{args.basin}_mass_balance_closure.png", defaultextension=".png", filetypes=[("PNG", "*.png")])
        if fp: fig.savefig(fp, dpi=150, bbox_inches="tight")
    tk.Button(bar, text="Save PNG", command=_save, font=("Segoe UI", 9, "bold"), bg="#1a73e8", fg="white", relief=tk.FLAT, padx=10, pady=2).pack(side=tk.RIGHT, padx=10, pady=4)
    canvas = FigureCanvasTkAgg(fig, master=root)
    canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True)
    root.mainloop()
