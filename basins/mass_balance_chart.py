import argparse, csv, datetime, os
import tkinter as tk
from tkinter import filedialog, messagebox
from matplotlib.backends.backend_tkagg import FigureCanvasTkAgg
from matplotlib.figure import Figure
import matplotlib.dates as mdates

p = argparse.ArgumentParser()
p.add_argument("--basin", required=True)
p.add_argument("--gis-dir", required=True)
p.add_argument("--save-png", default="")
args = p.parse_args()

stor_csv = os.path.join(args.gis_dir, f"{args.basin}_storage_timeseries.csv")
stn_csv = os.path.join(args.gis_dir, f"{args.basin}_station_timeseries.csv")

daily = {}  # date -> [phys, pass_thru, flood, nf_div, st_div]
if os.path.exists(stor_csv):
    with open(stor_csv, "r", encoding="utf-8-sig") as f:
        for r in csv.DictReader(f):
            ds = (r.get("SimDate") or r.get("ChartDate") or "")[:10]
            if len(ds) < 10: continue
            d = datetime.date.fromisoformat(ds)
            if d not in daily:
                daily[d] = [float(r.get("PhysStorageAf") or 0), float(r.get("PassThroughAf") or 0), float(r.get("FloodReleaseAf") or 0), 0.0, 0.0]

if os.path.exists(stn_csv):
    with open(stn_csv, "r", encoding="utf-8-sig") as f:
        for r in csv.DictReader(f):
            ds = (r.get("SimDate") or r.get("ChartDate") or "")[:10]
            if len(ds) < 10: continue
            d = datetime.date.fromisoformat(ds)
            rec = daily.setdefault(d, [0.0, 0.0, 0.0, 0.0, 0.0])
            rec[3] += float(r.get("NaturalFlowAllocAf") or 0)
            rec[4] += float(r.get("StorageDrawAf") or 0)

dates = sorted(daily.keys())
phys = [daily[d][0] for d in dates]
passthru = [daily[d][1] for d in dates]
flood = [daily[d][2] for d in dates]
nf_div = [daily[d][3] for d in dates]
st_div = [daily[d][4] for d in dates]

# Aggregate by Idaho Water Year (Oct 1 - Sep 30: month >= 10 -> year + 1)
wy_totals = {}
for d in dates:
    wy = d.year + 1 if d.month >= 10 else d.year
    rec = wy_totals.setdefault(wy, {"nf": 0.0, "st": 0.0, "pt": 0.0, "fl": 0.0, "s_first": daily[d][0], "s_last": daily[d][0]})
    rec["nf"] += daily[d][3]; rec["st"] += daily[d][4]; rec["pt"] += daily[d][1]; rec["fl"] += daily[d][2]
    rec["s_last"] = daily[d][0]

wys = sorted(wy_totals.keys())
wy_nf = [wy_totals[y]["nf"] / 1000.0 for y in wys]
wy_st = [wy_totals[y]["st"] / 1000.0 for y in wys]
wy_pt = [wy_totals[y]["pt"] / 1000.0 for y in wys]
wy_fl = [wy_totals[y]["fl"] / 1000.0 for y in wys]
wy_ds = [(wy_totals[y]["s_last"] - wy_totals[y]["s_first"]) / 1000.0 for y in wys]

fig = Figure(figsize=(11.0, 7.2), dpi=110)
ax1, ax2 = fig.subplots(2, 1)

if dates:
    ax1.stackplot(dates, nf_div, st_div, passthru, labels=["Natural Flow Div (AF/d)", "Storage Draw Div (AF/d)", "Outlet Pass-Through (AF/d)"], colors=["#1a73e8", "#f9ab00", "#34a853"], alpha=0.8)
    ax1.plot(dates, flood, color="#d93025", linestyle="--", linewidth=0.9, label="Flood Release (AF/d)")
    ax1.set_ylabel("Daily Flow / Allocation (AF/d)", fontsize=9)
    ax1.xaxis.set_major_formatter(mdates.AutoDateFormatter(mdates.AutoDateLocator()))
    ax1b = ax1.twinx()
    ax1b.plot(dates, phys, color="#202124", linewidth=1.2, alpha=0.85, label="Physical Storage (AF)")
    ax1b.set_ylabel("Physical Storage (AF)", fontsize=9, color="#202124")
    h1, l1 = ax1.get_legend_handles_labels(); h2, l2 = ax1b.get_legend_handles_labels()
    ax1.legend(h1 + h2, l1 + l2, loc="upper right", fontsize=8, ncol=2)
ax1.set_title(f"{args.basin} — Daily Basin Mass Balance Components", fontweight="bold", fontsize=11)
ax1.grid(True, linestyle=":", alpha=0.5)

if wys:
    x = list(range(len(wys)))
    ax2.bar(x, wy_nf, label="Natural Flow Div (kAF)", color="#1a73e8")
    ax2.bar(x, wy_st, bottom=wy_nf, label="Storage Draw Div (kAF)", color="#f9ab00")
    b2 = [a + b for a, b in zip(wy_nf, wy_st)]
    ax2.bar(x, wy_pt, bottom=b2, label="Outlet Pass-Through (kAF)", color="#34a853")
    b3 = [a + b for a, b in zip(b2, wy_pt)]
    ax2.bar(x, wy_fl, bottom=b3, label="Flood Release (kAF)", color="#d93025")
    ax2.plot(x, wy_ds, color="#202124", marker="o", markersize=4, linewidth=1.3, label="Net Storage Change dS (kAF)")
    ax2.axhline(0, color="#5f6368", linewidth=0.8)
    ax2.set_xticks(x)
    ax2.set_xticklabels([str(y) for y in wys], rotation=45, ha="right", fontsize=8)
    ax2.set_ylabel("Annual Volume (Thousand AF)", fontsize=9)
    ax2.legend(loc="upper right", fontsize=8, ncol=3)
ax2.set_title(f"{args.basin} — Water-Year Mass Balance Summary (kAF)", fontweight="bold", fontsize=11)
ax2.grid(True, linestyle=":", alpha=0.5)
fig.tight_layout()

if args.save_png:
    fig.savefig(args.save_png, dpi=150, bbox_inches="tight")

root = tk.Tk()
root.title(f"IDWR Basin Mass Balance — {args.basin}")
root.geometry("1120x760")
bar = tk.Frame(root, bg="#f1f3f4"); bar.pack(fill=tk.X)
tk.Label(bar, text=f"Basin Mass Balance: {args.basin} ({len(dates):,} days, {len(wys)} water years)", font=("Segoe UI", 10, "bold"), bg="#f1f3f4", padx=10, pady=4).pack(side=tk.LEFT)
def _save():
    fp = filedialog.asksaveasfilename(parent=root, title="Save Mass Balance PNG", initialdir=args.gis_dir, initialfile=f"{args.basin}_mass_balance.png", defaultextension=".png", filetypes=[("PNG", "*.png")])
    if fp: fig.savefig(fp, dpi=150, bbox_inches="tight")
tk.Button(bar, text="Save PNG", command=_save, font=("Segoe UI", 9, "bold"), bg="#1a73e8", fg="white", relief=tk.FLAT, padx=10, pady=2).pack(side=tk.RIGHT, padx=10, pady=4)
canvas = FigureCanvasTkAgg(fig, master=root)
canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True)
root.mainloop()
