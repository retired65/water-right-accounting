import sys, traceback
def _log_err(exc_type, exc_val, exc_tb):
    with open(r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\gis_export\_live_chart_error.log", "w") as ef:
        traceback.print_exception(exc_type, exc_val, exc_tb, file=ef)
sys.excepthook = _log_err

import argparse, csv, datetime, json, os
from collections import deque
import tkinter as tk
from tkinter import filedialog, messagebox
from matplotlib.backends.backend_tkagg import FigureCanvasTkAgg
from matplotlib.figure import Figure
import matplotlib.dates as mdates

p = argparse.ArgumentParser()
p.add_argument("--csv", required=True)
p.add_argument("--stor-csv", default="")
p.add_argument("--edge-csv", default="")
p.add_argument("--nodes-json", required=True)
p.add_argument("--done-flag", required=True)
p.add_argument("--start-date", default="")   # the run's date range: the date axis is drawn in full at the start
p.add_argument("--end-date", default="")
p.add_argument("--pad-days", type=int, default=0)
args = p.parse_args()
x_range = None
if args.start_date and args.end_date:
    _pad = datetime.timedelta(days=args.pad_days)
    x_range = (datetime.date.fromisoformat(args.start_date) - _pad, datetime.date.fromisoformat(args.end_date) + _pad)

stor_csv = args.stor_csv or args.csv.replace("_station_timeseries.csv", "_storage_timeseries.csv")
edge_csv = args.edge_csv or args.csv.replace("_station_timeseries.csv", "_edge_timeseries.csv")
with open(args.nodes_json, "r", encoding="utf-8") as f:
    nodes_cfg = json.load(f)

n_plots = max(1, len(nodes_cfg))
root = tk.Tk()
root.title(f"IDWR Live Daily Chart ({n_plots} Node{'s' if n_plots > 1 else ''})")
root.geometry(f"1020x{min(920, max(440, 270 * n_plots + 60))}")

status_var = tk.StringVar(value=f"Waiting for daily accounting loop ({n_plots} selected node{'s' if n_plots > 1 else ''})...")
top_bar = tk.Frame(root, bg="#f1f3f4"); top_bar.pack(fill=tk.X)
tk.Label(top_bar, textvariable=status_var, font=("Segoe UI", 10, "bold"), anchor="w", padx=10, pady=4, bg="#f1f3f4").pack(side=tk.LEFT, fill=tk.X, expand=True)
def _save_png():
    fp = filedialog.asksaveasfilename(parent=root, title="Save Chart PNG", initialdir=os.path.dirname(os.path.abspath(args.csv)), initialfile=f"idwr_chart_{datetime.datetime.now():%Y%m%d_%H%M%S}.png", defaultextension=".png", filetypes=[("PNG", "*.png")])
    if fp: fig.savefig(fp, dpi=150, bbox_inches="tight"); status_var.set(f"Saved -> {os.path.basename(fp)}")
tk.Button(top_bar, text="Save PNG", command=_save_png, font=("Segoe UI", 9, "bold"), bg="#1a73e8", fg="white", relief=tk.FLAT, padx=10, pady=2).pack(side=tk.RIGHT, padx=10, pady=4)

fig = Figure(figsize=(9.8, max(3.8, 2.5 * n_plots)), dpi=105)
axes = fig.subplots(n_plots, 1, sharex=True) if n_plots > 1 else [fig.add_subplot(111)]

series = {}
if x_range:
    for _ax in axes: _ax.set_xlim(*x_range)        # whole run on the axis from the start
else:
    axes[-1].tick_params(axis="x", labelbottom=False)   # no dates until data arrives (an empty date axis shows 1970)
for ax, cfg in zip(axes, nodes_cfg):
    nid, title, sub = cfg["id"], cfg["title"], int(cfg.get("subtype", 3))
    ax.set_title(title, fontweight="bold", fontsize=10)
    ax.grid(True, linestyle=":", alpha=0.5)
    _loc = mdates.AutoDateLocator(); ax.xaxis.set_major_locator(_loc); ax.xaxis.set_major_formatter(mdates.ConciseDateFormatter(_loc))
    entry = {"sub": sub, "ax": ax, "ax2": None, "dates": [], "v1": [], "v2": [], "v3": [], "lines": {}}
    if sub == 2:
        ax.set_ylabel("Storage (AF)", fontsize=9, color="#1a73e8")
        ax2 = ax.twinx()
        ax2.set_ylabel("Flood Rel (AF/d)", fontsize=8, color="#d93025")
        entry["ax2"] = ax2
        (entry["lines"]["v1"],) = ax.plot([], [], color="#1a73e8", linewidth=1.4, label="Physical Storage (AF)")
        (entry["lines"]["v2"],) = ax2.plot([], [], color="#d93025", linestyle="--", linewidth=0.9, label="Flood Release (AF/d)")
        h1, l1 = ax.get_legend_handles_labels(); h2, l2 = ax2.get_legend_handles_labels()
        ax.legend(h1 + h2, l1 + l2, loc="upper right", fontsize=8)
    elif sub == 100:
        ax.set_ylabel("AF / day", fontsize=9)
        (entry["lines"]["v1"],) = ax.plot([], [], color="#1a73e8", linewidth=1.2, label="Routed Natural Flow (AF/d)")
        (entry["lines"]["v2"],) = ax.plot([], [], color="#d93025", linestyle="--", linewidth=0.9, label="Natural Flow Loss (AF/d)")
        (entry["lines"]["v3"],) = ax.plot([], [], color="#f9ab00", linestyle=":", linewidth=1.0, label="Stored Flow Loss (AF/d)")
        ax.legend(loc="upper right", fontsize=8)
    elif sub == 6:
        ax.set_ylabel("AF / day", fontsize=9)
        (entry["lines"]["v1"],) = ax.plot([], [], color="#1a73e8", linewidth=1.2, label="Streamflow (AF/day)")
        ax.legend(loc="upper right", fontsize=8)
    else:
        ax.set_ylabel("AF / day", fontsize=9)
        (entry["lines"]["v1"],) = ax.plot([], [], color="#f9ab00", linewidth=1.1, label="Natural Flow + Storage Draw (AF)")
        (entry["lines"]["v2"],) = ax.plot([], [], color="#1a73e8", linewidth=1.2, label="Natural Flow Alloc (AF)")
        (entry["lines"]["v3"],) = ax.plot([], [], color="#202124", linestyle="--", linewidth=0.9, label="Measured Diversion (AF)")
        ax.legend(loc="upper right", fontsize=8)
    series[nid] = entry

fig.tight_layout()
canvas = FigureCanvasTkAgg(fig, master=root)
canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True)

res_ids = [c["id"] for c in nodes_cfg if int(c.get("subtype", 3)) == 2]
edge_ids = {c["id"] for c in nodes_cfg if int(c.get("subtype", 3)) == 100}
stn_lookup = {}
for c in nodes_cfg:
    if int(c.get("subtype", 3)) not in (2, 100):
        stn_lookup[c["id"]] = c["id"]
        if c["id"] == "WRA_10990":
            stn_lookup["GAGE_13077000"] = c["id"]
            stn_lookup["13077000"] = c["id"]
        if c.get("stn"):
            s = str(c["stn"]).strip()
            stn_lookup[s] = c["id"]
            stn_lookup[f"GAGE_{s}"] = c["id"]
            stn_lookup[f"DIV_{s}"] = c["id"]

state = {
    "stn_off": 0, "stn_hdr": None,
    "stor_off": 0, "stor_hdr": None, "last_stor_d": None, "edge_off": 0, "edge_hdr": None,
    "queues": {c["id"]: deque() for c in nodes_cfg},
    "finished": False
}

def read_chunk(path, off_key, hdr_key):
    if not os.path.exists(path):
        return None, []
    size = os.path.getsize(path)
    if size < state[off_key]:
        state[off_key] = 0; state[hdr_key] = None
    if size == state[off_key]:
        return state[hdr_key], []
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        f.seek(state[off_key])
        chunk = f.read()
        last_nl = chunk.rfind("\n")
        if last_nl == -1:
            return state[hdr_key], []
        complete = chunk[:last_nl + 1]
        state[off_key] += len(complete.encode("utf-8"))
    lines = complete.splitlines()
    if not lines:
        return state[hdr_key], []
    if state[hdr_key] is None:
        state[hdr_key] = {c.lower().strip(): i for i, c in enumerate(next(csv.reader([lines[0]])))}
        lines = lines[1:]
    return state[hdr_key], lines

def poll_csvs():
    try:
        if stn_lookup:
            h, lines = read_chunk(args.csv, "stn_off", "stn_hdr")
            if h and lines:
                nid_i, stn_i = h.get("nodeid"), h.get("stationorgageid")
                dt_i = next((h[k] for k in ("simdate", "date", "chartdate") if k in h), None)
                sf_i, md_i, nf_i, sd_i = h.get("streamflowaf"), h.get("measureddiversionaf"), h.get("naturalflowallocaf"), h.get("storagedrawaf")
                for r in csv.reader(lines):
                    if len(r) <= max(nid_i, dt_i) or len(r[dt_i].strip()) < 10: continue
                    raw_nid = r[nid_i].strip()
                    raw_stn = r[stn_i].strip() if (stn_i is not None and len(r) > stn_i) else ""
                    nid = stn_lookup.get(raw_nid) or stn_lookup.get(raw_stn)
                    if not nid: continue
                    try:
                        d = datetime.date.fromisoformat(r[dt_i].strip()[:10])
                    except Exception:
                        continue
                    if series[nid]["sub"] == 6:
                        sf = float(r[sf_i]) if (sf_i is not None and len(r) > sf_i and r[sf_i]) else 0.0
                        state["queues"][nid].append((d, sf, 0.0, 0.0))
                    else:
                        md = float(r[md_i]) if (md_i is not None and len(r) > md_i and r[md_i]) else 0.0
                        nf = float(r[nf_i]) if (nf_i is not None and len(r) > nf_i and r[nf_i]) else 0.0
                        sd = float(r[sd_i]) if (sd_i is not None and len(r) > sd_i and r[sd_i]) else 0.0
                        state["queues"][nid].append((d, nf + sd, nf, md))
        if res_ids:
            h, lines = read_chunk(stor_csv, "stor_off", "stor_hdr")
            if h and lines:
                dt_i = next((h[k] for k in ("simdate", "date", "chartdate") if k in h), None)
                ps_i, fl_i = h.get("physstorageaf"), h.get("floodreleaseaf")
                for r in csv.reader(lines):
                    if len(r) <= dt_i or len(r[dt_i].strip()) < 10: continue
                    try:
                        d = datetime.date.fromisoformat(r[dt_i].strip()[:10])
                    except Exception:
                        continue
                    if d == state["last_stor_d"]: continue
                    state["last_stor_d"] = d
                    ps = float(r[ps_i]) if (ps_i is not None and len(r) > ps_i and r[ps_i]) else 0.0
                    fl = float(r[fl_i]) if (fl_i is not None and len(r) > fl_i and r[fl_i]) else 0.0
                    for rid in res_ids:
                        state["queues"][rid].append((d, ps, fl, 0.0))
        if edge_ids:
            h, lines = read_chunk(edge_csv, "edge_off", "edge_hdr")
            if h and lines:
                ei, di, nfi, nli, sli = h.get("edgeid"), next((h[k] for k in ("simdate","date","chartdate") if k in h), None), h.get("naturalflowroutedaf"), h.get("naturalflowlossaf"), h.get("storedflowlossaf")
                for r in csv.reader(lines):
                    if len(r) <= max(ei, di) or r[ei].strip() not in edge_ids: continue
                    try: d = datetime.date.fromisoformat(r[di].strip()[:10])
                    except Exception: continue
                    state["queues"][r[ei].strip()].append((d, float(r[nfi] or 0), float(r[nli] or 0), float(r[sli] or 0)))
    except Exception:
        pass

def tick():
    poll_csvs()
    is_done = os.path.exists(args.done_flag)
    non_empty = [q for q in state["queues"].values() if q]
    if non_empty:
        min_head = min(q[0][0] for q in non_empty)
        max_q = max(len(q) for q in non_empty)
        step_days = 999999 if is_done else (1 if max_q <= 1500 else max(2, max_q // 500))
        cutoff_date = min_head + datetime.timedelta(days=step_days - 1)
        latest_d = min_head
        for nid, q in state["queues"].items():
            e = series[nid]
            moved = False
            while q and q[0][0] <= cutoff_date:
                d, v1, v2, v3 = q.popleft()
                if e["dates"] and e["dates"][-1] == d:
                    e["v1"][-1] = max(e["v1"][-1], v1); e["v2"][-1] = max(e["v2"][-1], v2); e["v3"][-1] = max(e["v3"][-1], v3)
                else:
                    e["dates"].append(d); e["v1"].append(v1); e["v2"].append(v2); e["v3"].append(v3)
                moved = True
                if d > latest_d: latest_d = d
            if moved:
                e["lines"]["v1"].set_data(e["dates"], e["v1"])
                if "v2" in e["lines"]: e["lines"]["v2"].set_data(e["dates"], e["v2"])
                if "v3" in e["lines"]: e["lines"]["v3"].set_data(e["dates"], e["v3"])
                e["ax"].relim(); e["ax"].autoscale_view(scalex=x_range is None)
                if e["ax2"]: e["ax2"].relim(); e["ax2"].autoscale_view(scalex=x_range is None)
        if any(e["dates"] for e in series.values()): axes[-1].tick_params(axis="x", labelbottom=True)
        canvas.draw_idle()
        plotted = max((len(e["dates"]) for e in series.values()), default=0)
        status_var.set(f"Day: {latest_d:%Y-%m-%d}  |  Plotted: {plotted:,} days  |  Queued: {max_q:,} days")
    elif is_done and not state["finished"]:
        state["finished"] = True
        any_dates = next((e["dates"] for e in series.values() if e["dates"]), [])
        status_var.set(f"Complete - {any_dates[0]:%Y-%m-%d} to {any_dates[-1]:%Y-%m-%d} ({len(any_dates):,} days)" if any_dates else "Complete - no daily values for the selected node(s): a gage must end an accounting reach (see the run messages)")
    if not state["finished"]:
        root.after(16, tick)

root.after(20, tick)
root.mainloop()
