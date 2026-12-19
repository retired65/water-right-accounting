"""PDF report: American Falls reach gain and gain averaging in the Snake WD01 model (2026-12-18)."""
import io, os, sys, datetime
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from reportlab.lib.pagesizes import letter
from reportlab.lib.units import inch
from reportlab.lib import colors
from reportlab.lib.styles import getSampleStyleSheet, ParagraphStyle
from reportlab.platypus import (SimpleDocTemplate, Paragraph, Spacer, Table, TableStyle, Image, PageBreak, KeepTogether, ListFlowable, ListItem)
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont

# usage: python american_falls_gain_report.py <out.pdf> <folder with raw_2010.csv (IDWR_DBG_RAWGAIN=13077000 run output)>
# needs reportlab and matplotlib (not in the ArcGIS Pro environment; use a separate venv). Figures 1 and 3 and the tables use values from notes section 10.
OUT = sys.argv[1]
SP = sys.argv[2] if len(sys.argv) > 2 else os.path.dirname(os.path.abspath(__file__))
F = "C:/Windows/Fonts/"
pdfmetrics.registerFont(TTFont("Arial", F + "arial.ttf")); pdfmetrics.registerFont(TTFont("Arial-Bold", F + "arialbd.ttf"))
pdfmetrics.registerFont(TTFont("Arial-Italic", F + "ariali.ttf")); pdfmetrics.registerFont(TTFont("Arial-BoldItalic", F + "arialbi.ttf"))
from reportlab.pdfbase.pdfmetrics import registerFontFamily
registerFontFamily("Arial", normal="Arial", bold="Arial-Bold", italic="Arial-Italic", boldItalic="Arial-BoldItalic")
pdfmetrics.registerFont(TTFont("Consolas", F + "consola.ttf"))

INK, MUTED, RULE, HEAD = colors.HexColor("#1F2328"), colors.HexColor("#57606A"), colors.HexColor("#D0D7DE"), colors.HexColor("#F3F5F7")
ss = getSampleStyleSheet()
body = ParagraphStyle("body", parent=ss["Normal"], fontName="Arial", fontSize=10, leading=14, textColor=INK, spaceAfter=6)
small = ParagraphStyle("small", parent=body, fontSize=8.5, leading=11, textColor=MUTED)
cell = ParagraphStyle("cell", parent=body, fontSize=8.5, leading=10.5, spaceAfter=0)
cellb = ParagraphStyle("cellb", parent=cell, fontName="Arial-Bold")
h1 = ParagraphStyle("h1", parent=body, keepWithNext=1, fontName="Arial-Bold", fontSize=15, leading=19, spaceBefore=14, spaceAfter=8)
h2 = ParagraphStyle("h2", parent=body, keepWithNext=1, fontName="Arial-Bold", fontSize=11.5, leading=15, spaceBefore=10, spaceAfter=4)
title = ParagraphStyle("title", parent=body, fontName="Arial-Bold", fontSize=21, leading=26, spaceAfter=10)
sub = ParagraphStyle("sub", parent=body, fontSize=11.5, leading=15, textColor=MUTED)
callout = ParagraphStyle("callout", parent=body, backColor=colors.HexColor("#EEF4FB"), borderColor=colors.HexColor("#9CBDE8"), borderWidth=0.6, borderPadding=7, spaceBefore=6, spaceAfter=12)

def P(t, s=body): return Paragraph(t, s)
def bullets(items, s=body):
    return ListFlowable([ListItem(P(i, s), leftIndent=12, bulletColor=MUTED) for i in items], bulletType="bullet", start="•", leftIndent=12, bulletFontSize=8)
def table(rows, widths, num_cols=(), bold_rows=()):
    data = [[P(str(c), cellb if r == 0 or r in bold_rows else cell) for c in row] for r, row in enumerate(rows)]
    t = Table(data, colWidths=[w * inch for w in widths], repeatRows=1, hAlign="LEFT")
    st = [("BACKGROUND", (0, 0), (-1, 0), HEAD), ("LINEBELOW", (0, 0), (-1, 0), 0.8, MUTED), ("LINEBELOW", (0, 1), (-1, -1), 0.3, RULE),
          ("VALIGN", (0, 0), (-1, -1), "TOP"), ("TOPPADDING", (0, 0), (-1, -1), 3), ("BOTTOMPADDING", (0, 0), (-1, -1), 3)]
    t.setStyle(TableStyle(st))
    for c in num_cols:
        for r in range(len(rows)):
            data[r][c].style = ParagraphStyle("n", parent=data[r][c].style, alignment=2)
    return t
def fig(f, w=6.5):
    b = io.BytesIO(); f.savefig(b, format="png", dpi=170, bbox_inches="tight"); plt.close(f); b.seek(0)
    im = Image(b); r = im.imageHeight / im.imageWidth; im.drawWidth = w * inch; im.drawHeight = w * inch * r; return im
def caption(t): return P(t, small)

plt.rcParams.update({"font.family": "Arial", "font.size": 9, "axes.edgecolor": "#8C959F", "axes.labelcolor": "#1F2328",
                     "xtick.color": "#57606A", "ytick.color": "#57606A", "axes.spines.top": False, "axes.spines.right": False,
                     "axes.grid": True, "grid.color": "#E5E8EB", "grid.linewidth": 0.6})
BLUE, ORANGE, GRAY = "#2E6FD8", "#D9711C", "#B9BEC4"

# ---- figure 1: American Falls raw gain WY2010, trailing and centered 15-day
rows = [l.strip().split(",") for l in open(os.path.join(SP, "raw_2010.csv")) if l.startswith("RAWGAIN")]
ds = np.array([np.datetime64(r[1]) for r in rows]); x = np.array([float(r[3]) for r in rows])
def trail(x, n):
    c = np.cumsum(np.insert(x, 0, 0.0)); i = np.arange(len(x)); lo = np.maximum(0, i + 1 - n); return (c[i + 1] - c[lo]) / (i + 1 - lo)
def cent(x, n):
    c = np.cumsum(np.insert(x, 0, 0.0)); i = np.arange(len(x)); lo = np.maximum(0, i - (n - 1) // 2); hi = np.minimum(len(x), i + n // 2 + 1)
    return (c[hi] - c[lo]) / (hi - lo)
m = (ds >= np.datetime64("2009-11-01")) & (ds <= np.datetime64("2010-09-30"))
f1, ax = plt.subplots(figsize=(7.5, 3.3))
ax.plot(ds[m], x[m], color=GRAY, lw=0.8, label="Raw daily water-budget gain")
ax.plot(ds[m], trail(x, 15)[m], color=BLUE, lw=2, label="Trailing 15-day average (Fortran window, in season)")
ax.plot(ds[m], cent(x, 15)[m], color=ORANGE, lw=2, label="Centered 15-day average (year-end check)")
ax.set_ylabel("Reach gain (cfs)"); ax.legend(frameon=False, loc="upper left", fontsize=8)
ax.set_title("American Falls reach (Blackfoot to Neeley 13077000), WY2010", loc="left", fontsize=10, fontweight="bold")

# ---- figure 2: total error by window, American Falls
N = [1, 3, 5, 7, 10, 15, 20, 30]; tot = [883, 549, 451, 396, 345, 309, 301, 305]; lag = [0, 40, 59, 77, 93, 138, 180, 231]
noise = [np.sqrt(t * t - l * l) for t, l in zip(tot, lag)]
f2, ax = plt.subplots(figsize=(7.5, 3.1))
ax.plot(N, noise, color=BLUE, lw=2, marker="o", ms=4, label="Noise left after averaging")
ax.plot(N, lag, color=ORANGE, lw=2, marker="o", ms=4, label="Lag cost (trailing the real change)")
ax.plot(N, tot, color="#1F2328", lw=2, marker="o", ms=4, label="Total error")
ax.axvspan(10, 15, color="#2E6FD8", alpha=0.08, lw=0)
ax.text(12.5, 760, "10–15 days", ha="center", fontsize=8, color="#57606A")
ax.set_xlabel("Trailing averaging window (days)"); ax.set_ylabel("Error in the daily gain (cfs)"); ax.set_xticks(N)
ax.legend(frameon=False, fontsize=8); ax.set_ylim(0, 950)
ax.set_title("American Falls reach: error of a trailing N-day average (WY2005–2011)", loc="left", fontsize=10, fontweight="bold")

# ---- figure 3: monthly change, centered minus trailing, WY2010
mo = ["Apr", "May", "Jun", "Jul", "Aug", "Sep"]; dv = [1.5, 11.9, 5.7, -25.8, -3.9, 2.9]
f3, ax = plt.subplots(figsize=(7.5, 2.8))
b = ax.bar(mo, dv, color=[BLUE if v > 0 else ORANGE for v in dv], width=0.6, edgecolor="white", linewidth=1.5)
for r, v in zip(b, dv): ax.text(r.get_x() + r.get_width() / 2, v + (0.8 if v > 0 else -0.8), f"{v:+.1f}", ha="center", va="bottom" if v > 0 else "top", fontsize=8, color="#1F2328")
ax.axhline(0, color="#57606A", lw=0.8); ax.set_ylabel("kAF"); ax.set_ylim(-31, 17); ax.grid(axis="x", visible=False)
ax.set_title("Natural flow allocated, centered minus trailing averaging, WY2010 (basin total)", loc="left", fontsize=10, fontweight="bold")

# ---- figure 4: American Falls window sweep, deviation from the centered reference (diversions, gross kAF)
W = [5, 7, 10, 15]; s10 = [134.0, 132.0, 136.0, 144.7]; s11 = [32.1, 37.0, 37.8, 43.0]
j10 = [79.7, 82.6, 85.4, 90.3]; j11 = [31.9, 36.9, 37.7, 42.8]
f4, ax = plt.subplots(figsize=(7.5, 2.9))
ax.plot(W, j10, color=BLUE, lw=2, marker="o", ms=4, label="WY2010, Jul–Sep")
ax.plot(W, j11, color=ORANGE, lw=2, marker="o", ms=4, label="WY2011, Jul–Sep")
for xs, ys, c in ((W, j10, BLUE), (W, j11, ORANGE)):
    for a_, b_ in zip(xs, ys): ax.text(a_, b_ + 2.2, f"{b_:.0f}", ha="center", fontsize=7.5, color="#1F2328")
ax.set_xticks(W); ax.set_xlabel("American Falls trailing window (days)"); ax.set_ylabel("kAF (gross)"); ax.set_ylim(0, 105)
ax.legend(frameon=False, fontsize=8, loc="lower right")
ax.set_title("Diversion natural flow off the year-end centered reference, irrigation season", loc="left", fontsize=10, fontweight="bold")

# ---- figure 5: seasonal gross error, diversions vs reservoir accrual (7-yr)
f5, ax = plt.subplots(figsize=(7.5, 2.7))
cats = ["Oct–Mar", "Apr–Jun", "Jul–Sep"]; dvs = [0.0, 192.5, 432.4]; res = [781.7, 1061.4, 19.6]
xx = np.arange(3); wdt = 0.36
b1 = ax.bar(xx - wdt / 2 - 0.01, dvs, wdt, color=BLUE, edgecolor="white", linewidth=1.5, label="Diversions (natural flow allocated)")
b2 = ax.bar(xx + wdt / 2 + 0.01, res, wdt, color=ORANGE, edgecolor="white", linewidth=1.5, label="Reservoir natural-flow accrual")
for bb in list(b1) + list(b2):
    v = bb.get_height(); ax.text(bb.get_x() + bb.get_width() / 2, v + 8, f"{v:.0f}", ha="center", fontsize=7.5, color="#1F2328")
ax.set_xticks(xx); ax.set_xticklabels(cats); ax.set_ylabel("kAF, 7-year gross"); ax.set_ylim(0, 1200); ax.grid(axis="x", visible=False)
ax.legend(frameon=False, fontsize=8, loc="upper left")
ax.set_title("How much the trailing lag moves, by season (WY2005–2011)", loc="left", fontsize=10, fontweight="bold")

# ================= document
story = []
story += [Spacer(1, 0.6 * inch), P("American Falls Reach Gain and Gain Averaging", title),
          P("Snake River Water District 01 water accounting model — findings and decisions", sub), Spacer(1, 6),
          P("December 18–19, 2026 · IDWR Water Accounting Engine, branch <i>boise-legacy-validation</i>", small), Spacer(1, 16)]
story.append(P("Summary", h1))
story.append(bullets([
    "<b>The Spring Creek (Kjelstrom) estimate of the American Falls reach gain has been turned off.</b> The model now uses the normal measured reach gain (the same water budget as every other reach), first with the Fortran's 15-day trailing average then 10 days, and finally, after the lag-damage tests (section 9), a 7-day average. Storage use against the Fortran model is now WY2010 −95,334 AF and WY2011 −23,166 AF (−99,507 / −24,420 AF with Spring Creek; −91,308 / −22,918 AF at 15 days; −93,330 / −22,664 AF at 10 days).",
    "<b>The Spring Creek method fits poorly on current data</b>: daily RMSE 425–462 cfs, R² 0.10–0.31, and a steady bias of +230 to +270 cfs that its drift correction has to remove (160–190 kAF a year). WD01's equation (970 + 5.2 × Spring Creek) is an undocumented recalibration of Kjelstrom's (415 + 6.90 × Spring Creek).",
    "<b>Removing it changes little</b>: natural flow allocated changes by 1.5–8 kAF a year, all below American Falls.",
    "<b>Raw daily reach gains are very noisy</b> (about 800–1,200 cfs at American Falls). The gain is a small difference of large measured flows, each with errors of several percent that may drift with stage; reservoir reaches add storage-change error.",
    "<b>Averaging removes daily noise but adds lag.</b> At American Falls the total error is lowest at about 10–20 days, and nothing is gained beyond about 15–20 days. A 30-day window is not justified anywhere in the basin. Most river reaches gain little from any averaging. <b>American Falls is now set to 7 days</b>, which cuts the lag from about 7 days (Fortran 15-day window) to 3, for a modest increase in daily noise; for allocation the lag matters more (section 9).",
    "<b>Alternatives tested and not adopted</b>: a seasonal curve, a Kalman filter or smoother, choosing windows against a year-end reference, and a seasonal lag correction. None improves real-time allocation enough to justify the added complexity.",
    "<b>Where the lag does its damage (WY2005–2011):</b> to diverters, mostly on the falling end in the irrigation season (Jul–Sep 432 kAF gross over seven years, against 193 kAF in Apr–Jun); to reservoirs, on the rising end and in winter, where it shifts fill timing (about 1,060 kAF gross in Apr–Jun and 780 kAF in Oct–Mar, mostly cancelling). Net, about 13 kAF a year of storage ends up in the wrong accounts, mostly at the expense of storage spaceholders (Twin Falls Southside the largest) and in favour of the uncontracted system space. Shorter windows reduce it: at American Falls, 5–7 days beats 10 and 15.",
    "<b>A year-end centered average is a useful check</b> of what the lag did to each user. In WY2010 it shifted about 18 kAF of natural flow into May–June and out of July; Twin Falls Southside would have received 4.4 kAF (WY2010) and 10.3 kAF (WY2011) more natural flow.",
]))

story.append(P("1. The American Falls reach gain", h1))
story.append(P("The reach runs from the Snake River near Blackfoot (13069500, with the inflow gage 13075500) to Neeley (13077000), through American Falls Reservoir. Its gain is computed each day as a water budget:", body))
story.append(P("<b>gain = Neeley outflow − Blackfoot inflows (previous day) + diversions + reservoir storage change + evaporation</b>", callout))
story.append(P("Most of the gain is groundwater: springs and seepage from the Eastern Snake Plain aquifer, averaging about 2,690 cfs (1912–83) in Kjelstrom's study. In the accounting the gain is natural flow, so its size on a given day decides how much natural flow the junior rights below American Falls (Minidoka, Milner, Twin Falls, North Side, A&amp;B and others) receive, and how much of their diversion is charged to storage.", body))

story.append(P("2. The Spring Creek method (SNKWRAPC section 25-2)", h1))
story.append(P("Because the daily water budget is noisy, the WD01 Fortran replaces it with an index estimate from Spring Creek at Sheepskin Road (13075983):", body))
story.append(bullets([
    "Estimated gain AMFG = 5.2 × Spring Creek + 970 cfs − phreatophyte ET.",
    "Each day the difference between the measured gain and AMFG is added to a running total CAFGD.",
    "A drift correction pulls the estimate back toward the measured total: AMFG is increased by 0.0001 × |CAFGD| × CAFGD and CAFGD is reduced by the same amount (a pull-back that grows with the square of the accumulated difference).",
]))
story.append(P("The result is a smooth daily gain whose seasonal total matches the measured budget. Its daily shape comes from the equation, not from the measurements.", body))
story.append(P("Source: Kjelstrom (1988), USGS WRI 87-4063", h2))
story.append(P("<i>Estimates of Gains and Losses for Reservoirs on the Snake River from Blackfoot to Milner, Idaho, for Selected Periods, 1912 to 1983</i>, prepared in cooperation with Idaho Water District 01. Points relevant here:", body))
story.append(bullets([
    "Daily water budgets are unreliable: 0.01 ft of reservoir stage changes the computed inflow by 250–500 cfs (wind and waves). Monthly budgets or an index are recommended.",
    "Regression errors (RMSE): well 5S-31E-27ABA1, 290 cfs over 346 months (1952–82); Spring Creek monthly, 332 cfs (Aug 1980–Sep 1982); the same well over that period, 294 cfs; Danielson Creek, 322 cfs; Danielson + Spring Creek, 264 cfs.",
    "Gage records were reanalyzed for the 12 of 26 months with large residuals; shifts were changed in 6 of them (5 at Neeley, 1 at Blackfoot), by 1–3%.",
    "Equation (3), after that reanalysis: Q = 415 + 6.90 × Spring Creek. WD01's 970 + 5.2 × Spring Creek is a later recalibration not documented in the report.",
    "Spring Creek at Sheepskin Road carries only about 15% of the ungaged inflow (about 20% at the old 1926–78 site).",
]))
story.append(P("IDWR modified the regression several times after 1988 without the supporting analysis behind Kjelstrom's work. That, and the poor fit below, is the main reason for turning it off.", body))
story.append(P("Fit on current data", h2))
story.append(table([["", "WY2010", "WY2011"],
                    ["Daily RMSE, measured gain vs Spring Creek estimate", "425 cfs", "462 cfs"],
                    ["R² (Spring Creek vs measured gain)", "0.10", "0.31"],
                    ["Monthly-mean RMSE", "385 cfs", "357 cfs"],
                    ["Bias (the equation runs high)", "+268 cfs", "+228 cfs"],
                    ["Removed by the drift correction", "192 kAF", "162 kAF"],
                    ["Allocated gain vs measured, annual", "within 2.3 kAF", "within 3.6 kAF"]], [3.9, 1.3, 1.3], num_cols=(1, 2)))
story.append(Spacer(1, 6))
story.append(P("The worst misses were June 2010 (measured about 3,000 cfs against an estimate near 2,000 cfs, during runoff and high return flows) and early August 2011 (measured 800–1,250 cfs against 2,000–2,400 cfs, likely stage noise).", body))

story.append(P("3. Turning the Spring Creek method off", h1))
story.append(P("Three variants were run for WY2010 and WY2011 and compared with the Fortran model's storage use:", body))
story.append(table([["Variant", "WY2010", "WY2011"],
                    ["A. Spring Creek model with drift correction (previous)", "−99,507 AF", "−24,420 AF"],
                    ["B. Normal reach gain, 15-day trailing average (adopted; later shortened to 7 days, sections 6 and 9)", "−91,308 AF", "−22,918 AF"],
                    ["C. Normal reach gain, 30-day trailing average", "−101,930 AF", "−19,718 AF"]], [3.9, 1.3, 1.3], num_cols=(1, 2), bold_rows=(2,)))
story.append(Spacer(1, 6))
story.append(bullets([
    "B against A: natural flow allocated changes by −8.1 kAF (WY2010) and −1.5 kAF (WY2011), about 0.3% and 0.2% of total storage use. Only canals below American Falls are affected; in WY2010 the largest were Twin Falls Southside −2.5, North Side −2.2 and Milner-Gooding −1.6 kAF.",
    "C (30 days) moves more water among the Milner canals than B and is no better overall; a longer window smears real changes.",
    "<b>Decision:</b> B. Both methods estimate a fuzzy quantity, but the normal reach gain uses the same measured budget as every other reach, has no regression to go out of date, and uses the Fortran's own 15-day averaging. The Spring Creek model is kept in the configuration, switched off (<font face='Consolas'>ReachGainModels</font> for 13077000, <font face='Consolas'>\"Enabled\": false</font>), for comparison runs.",
]))

story.append(P("4. Why reach gains are noisy", h1))
story.append(P("A reach gain is a small difference of large measured flows. At American Falls a gain of about 1,500–2,000 cfs comes from inflows and outflows of 5,000–15,000 cfs plus a reservoir storage change. Every term carries its own error, and for independent errors the uncertainties add in quadrature (the square root of the sum of the squares), so the largest flows dominate:", body))
story.append(bullets([
    "Gage records on the Snake are probably good to about ±10%, and the error can drift with river stage (rating shifts). A few percent on a 10,000 cfs gage is several hundred cfs of gain.",
    "Reservoir contents: a small stage error on a large reservoir is a large volume. Kjelstrom's 250–500 cfs per 0.01 ft is the scale.",
    "The more measured terms, and the larger they are, the noisier the gain. An index such as Spring Creek does not remove any of these errors: the drift correction pulls the total back to the measured budget, errors included, and adds the regression's own error.",
]))
story.append(P("Tests on the American Falls noise (WY2005–2011)", h2))
story.append(bullets([
    "<b>Travel time.</b> The model uses a 1-day lag from Blackfoot to Neeley. Shifting the inflows by 0–4 days gave noise of 900, 832, 992, 1,229 and 1,448 cfs; 1 day is best, so timing is not the noise source.",
    "<b>Flow dependence.</b> The daily noise is about 650–1,050 cfs at every flow level (58% of the flow below 2,000 cfs, 5% above 15,000 cfs), so it is not simply proportional to river flow.",
    "<b>Structure.</b> Fitted from how the day-to-day changes are correlated: a contents-type error (differenced from day to day) of about 360 cfs, a short 1-day correlated error of about 590 cfs, and independent daily error of about 420 cfs. All are short-lived, which is why averaging works here.",
    "<b>What averaging cannot remove.</b> A gage error that drifts slowly with stage looks exactly like a real change in the gain. Only gage-record review (as Kjelstrom did) can find it.",
]))

story.append(P("5. Smoothing methods compared (American Falls)", h1))
story.append(P("Four ways of turning the raw daily gain into an allocation gain were compared over WY2005–2011. Each was judged by how closely its monthly means follow the measured monthly means (where stage noise mostly averages out), how rough it is day to day, and whether it keeps the annual total.", body))
story.append(table([["Method", "Monthly-mean error", "Day-to-day roughness", "Annual total off", "Usable in season?"],
                    ["Trailing 15-day average (Fortran window)", "133 cfs", "94.5 cfs", "10.3 kAF/yr", "yes"],
                    ["Seasonal curve fit on other years, shifted to the year's total", "264 cfs", "2.3 cfs", "0.0", "yes"],
                    ["Kalman filter, one-sided", "158 cfs", "53.5 cfs", "13.9 kAF/yr", "yes"],
                    ["Kalman smoother, two-sided", "122 cfs", "7.8 cfs", "0.1 kAF/yr", "year-end only"]], [2.5, 1.0, 1.05, 0.95, 1.0], num_cols=(1, 2, 3)))
story.append(Spacer(1, 6))
story.append(bullets([
    "<b>Seasonal curve (or any regression):</b> worst at following real changes. Each year's runoff timing, return flows and aquifer level differ too much from the average pattern.",
    "<b>Kalman filter:</b> for a slowly changing level with noisy readings it settles to a fixed weight, which makes it an exponentially weighted moving average. Tuned from the data it smooths heavily (like a 35-day window) and lags more than the 15-day average. The shift in the curve seen in past use is that lag.",
    "<b>Two-sided smoother:</b> the best, but it needs future days and revises past days, so it can only be used after the fact.",
    "<b>Conclusion:</b> the plain trailing average is the best real-time method; it is also the simplest to explain and audit.",
]))

story.append(P("6. Choosing the averaging window", h1))
story.append(P("A trailing N-day average describes the gain about (N − 1)/2 days ago: about 1.5 days behind for a 4-day window, 4.5 days for 10 days, and 7 days for 15 days. The error of the averaged gain therefore has two parts: the noise left after averaging, which falls as the window grows, and the lag cost of trailing real changes, which rises with it.", body))
story.append(KeepTogether([fig(f2), caption("Figure 1. Error of a trailing N-day average of the American Falls reach gain. Noise falls quickly up to about 10 days; past about 15–20 days the lag cost cancels further gains.")]))
story.append(Spacer(1, 6))
story.append(P("For American Falls the total error is 883 cfs with no averaging, 396 at 7 days, 345 at 10, 309 at 15, 301 at 20 and 305 at 30. Any window from about 10 to 15 days is reasonable; longer windows are not justified. This supports the view that repeatedly lengthening the averaging period was a mistake.", body))
story.append(P("All reaches (WY2005–2011)", h2))
reach_rows = [["Reach", "End gage", "Fortran window (days)", "Mean gain (cfs)", "Daily noise (cfs)", "Total error at 1 / 3 / 7 / 15 / 30 days (cfs)", "Shortest window within 10% of best"],
    ["3 Jackson", "13011000", "4", "1,372", "1,081", "1,081 / 1,034 / 986 / 980 / 1,160", "2"],
    ["4 Henrys Fork", "13046995", "1", "885", "378", "378 / 370 / 364 / 371 / 431", "1"],
    ["5", "13039500", "4", "58", "64", "64 / 39 / 28 / 23 / 27", "10"],
    ["6 Alpine", "13022500", "1", "2,959", "1,190", "1,190 / 1,168 / 1,166 / 1,270 / 1,672", "1"],
    ["8", "13042500", "4", "540", "142", "142 / 107 / 87 / 89 / 131", "7"],
    ["9 Palisades (Irwin)", "13032500", "4", "1,900", "811", "811 / 759 / 703 / 684 / 835", "5"],
    ["10", "13037500", "1", "739", "247", "247 / 224 / 202 / 192 / 235", "7"],
    ["11", "13049500", "1", "127", "147", "147 / 134 / 122 / 124 / 170", "5"],
    ["12", "13038500", "4", "−325", "213", "213 / 199 / 184 / 175 / 200", "5"],
    ["13", "13050500", "4", "771", "164", "164 / 150 / 136 / 132 / 169", "5"],
    ["14 St Anthony", "13055000", "1", "804", "411", "411 / 403 / 396 / 408 / 482", "1"],
    ["15 Willow Cr floodway", "13058520", "1", "196", "179", "179 / 176 / 172 / 176 / 203", "1"],
    ["16", "13055250", "1", "−96", "93", "93 / 83 / 73 / 67 / 80", "7"],
    ["17", "13056500", "1", "93", "217", "217 / 189 / 159 / 133 / 134", "10"],
    ["18 Idaho Falls", "13057000", "4", "−322", "764", "764 / 732 / 696 / 679 / 771", "3"],
    ["19", "13057155", "4", "585", "496", "496 / 444 / 398 / 420 / 614", "5"],
    ["20 Shelley", "13060000", "4", "−79", "452", "452 / 412 / 365 / 312 / 282", "20"],
    ["21 Blackfoot", "13062500", "4", "−261", "488", "488 / 467 / 439 / 403 / 378", "15"],
    ["22 near Blackfoot", "13069500", "4", "190", "466", "466 / 339 / 251 / 207 / 225", "10"],
    ["23 American Falls", "13077000", "15 (model now 10)", "1,536", "785", "785 / 483 / 347 / 270 / 268", "15"],
    ["24 Lake Walcott", "13081500", "7", "428", "410", "410 / 358 / 334 / 313 / 295", "10"],
    ["25 Milner", "13088000", "7", "235", "224", "224 / 165 / 124 / 104 / 118", "10"]]
story.append(table(reach_rows, [1.2, 0.72, 0.68, 0.62, 0.6, 1.83, 0.75], num_cols=(2, 3, 4, 6)))
story.append(caption("Reaches 1, 2 and 7 (very small gains) are omitted. Errors combine the fitted daily noise with the lag cost; real change is defined from a 31-day smooth, which understates lag cost slightly and favours longer windows (reaches 20 and 21)."))
story.append(Spacer(1, 6))
story.append(bullets([
    "Most reaches gain little from averaging: many are within 10% of their best at 1–5 days.",
    "Where averaging barely helps, the error is persistent gage or reservoir error rather than daily noise: Jackson about 1,080 cfs, Alpine about 1,190, Palisades/Irwin about 810, Idaho Falls about 760. That needs gage-record review, not a different window.",
    "Reservoir reaches with real daily noise benefit up to about 10–15 days: American Falls, Lake Walcott and Milner. No reach needs 30 days.",
    "<b>Decision:</b> American Falls was set first to 10 days (from the Fortran 15), to reduce the lag at about the same total error, and then to 7 days after the lag-damage tests in section 9. Storage use against the Fortran at 7 days: WY2010 −95,334 AF and WY2011 −23,166 AF (10 days −93,330 / −22,664; 15 days −91,308 / −22,918). The other windows are kept; optional changes not made: Lake Walcott, Milner and near-Blackfoot to 10 days.",
]))

story.append(P("7. Year-end check with centered averaging", h1))
story.append(P("For the final accounting the whole year is known, so each day's gain can be averaged over days before <i>and</i> after it. A centered window removes the lag with the same smoothing. Each reach kept its own window (American Falls 15 days, as tested before the change to 10); only the timing changed.", body))
story.append(KeepTogether([fig(f1), caption("Figure 2. American Falls reach gain, WY2010. The trailing average (blue) runs behind the centered average (orange): low while the gain rises in spring, high after it falls in summer.")]))
story.append(Spacer(1, 6))
story.append(table([["", "WY2010", "WY2011"],
                    ["Storage vs Fortran, trailing (15 days at American Falls)", "−91,308 AF", "−22,918 AF"],
                    ["Storage vs Fortran, centered", "−87,388 AF", "−34,113 AF"],
                    ["Natural flow allocated, centered minus trailing", "−3.8 kAF", "+11.6 kAF"]], [3.9, 1.3, 1.3], num_cols=(1, 2)))
story.append(Spacer(1, 8))
story.append(KeepTogether([fig(f3), caption("Figure 3. Monthly change in natural flow allocated, WY2010. While the gain was rising (May–June) the trailing average showed too little natural flow; after it fell (July), too much. WY2011 changes were smaller and later (+4 to +5 kAF in August).")]))
story.append(Spacer(1, 6))
story.append(table([["Canal", "WY2010", "WY2011"],
                    ["Twin Falls Southside 13087500", "+4,352 AF", "+10,318 AF"],
                    ["South Side Minidoka 13080500", "+3,630 AF", "—"],
                    ["Aberdeen-Springfield 13061610", "+3,250 AF", "—"],
                    ["North Side Minidoka 13080000", "+2,370 AF", "+423 AF"],
                    ["A&amp;B 13085500", "—", "+1,136 AF"],
                    ["North Side Main 13087000", "−2,285 AF", "−1,092 AF"],
                    ["Reservation 13060501", "−2,455 AF", "—"],
                    ["North Side Crosscut 13086520", "−2,825 AF", "—"],
                    ["Milner-Gooding 13086530", "−3,646 AF", "—"]], [3.9, 1.3, 1.3], num_cols=(1, 2)))
story.append(caption("Natural flow allocated, centered minus trailing averaging. Positive: the user would have received more natural flow (less storage charge) without the lag. — : under 250 AF."))
story.append(Spacer(1, 6))
story.append(bullets([
    "The effect falls mostly on the junior canals below American Falls, where the windows are longest and the timing of natural flow decides who gets it. Twin Falls Southside was short-changed by the lag in both years.",
    "The amounts are modest (about 1% of a canal's natural allocation). The seven-year test below finds the average seasonal bias at American Falls, Walcott and Milner under 10 cfs, so the WY2010–2011 shifts are mostly those years' timing rather than a fixed pattern.",
    "<b>Use:</b> as evidence of what the averaging lag did to each user in a given year, not as the accounting method. It is after the fact, and IDWR may not want results that show some users consistently helped or hurt; but it is the most direct measure available if allocation is ever disputed.",
]))

story.append(P("8. Can the year-end result improve real-time allocation?", h1))
story.append(P("Four ways were considered: (1) choose each reach's trailing window by how closely it tracks the centered gain over past years; (2) add a seasonal lag correction learned from past years; (3) settle each day about half a window later, moving storage charges between accounts; (4) settle storage accounts once at year end. Options 1 and 2 were tested on WY2005–2011, each year judged with settings taken from the other years only.", body))
story.append(table([["Error against the centered gain (basin root-sum-square)", "Current windows", "Option 1: window chosen", "Option 2: seasonal correction"],
                    ["Reference: centered 15-day", "1,086 cfs", "973 cfs", "1,090 cfs"],
                    ["Reference: centered 7-day", "790 cfs", "733 cfs", "790 cfs"]], [2.9, 1.1, 1.25, 1.25], num_cols=(1, 2, 3)))
story.append(Spacer(1, 6))
story.append(bullets([
    "<b>Option 1 is circular.</b> It improves the error by 7–10%, but the window it picks follows whatever smoothing is called the truth (about 5–10 days against a 15-day reference, 3–4 days against a 7-day one), so it cannot settle the window on its own.",
    "<b>Option 2</b> removes the seasonal bias but not the error, because the bias is small next to the day-to-day error: about ±50 cfs at Jackson and Palisades, under 10 cfs at American Falls, Walcott and Milner.",
    "<b>Options 3 and 4</b> are administrative choices: deliveries do not change, only the natural/storage split. Option 3 corrects within about a week; option 4 is simplest but the most after-the-fact.",
    "<b>Conclusion:</b> neither tested option is worth adopting. The current trailing windows stay, and the centered year-end run remains the way to measure what the lag did in a given year.",
]))

story.append(P("9. When and where the lag does damage (WY2005–2011)", h1))
story.append(P("The year-end centered check was rerun for all seven years with the current settings (American Falls 7 days) and with the control-file fix of December 19 (see the note below), keeping the reservoir accrual and the storage account balances. The difference, centered minus trailing, shows what the lag did. <b>Under-allocation</b> (the trailing gain reads low, while the gain is rising) charges diverters storage for water that was natural flow and lets reservoirs accrue too little. <b>Over-allocation</b> (the gain reads high, after it falls) hands out natural flow that is not there; the water really came from storage that no diverter is charged for.", body))
story.append(P("Note: an earlier version of this section used runs in which the model had not found the year's WRA control file for WY2005–2007 and 2009 (it has older names in those years: SNKA05.WRAIND, SNKA06.WRAIND, SNKWRAasof0820.IND), so those years ran with no reach lags or averaging and, in WY2005–2006, with the partial Menan gage record counted as zero flow. That is fixed (storage vs Fortran WY2005 +635 → +86 kAF, WY2006 +775 → +66 kAF, WY2007 +41 → +6 kAF) and these results are rerun. WY2009 has no control file at all and is still +240 kAF off the Fortran; its results here are the least reliable. The comparisons are of one setting against another, which is less sensitive to that.", small))
story.append(KeepTogether([fig(f5), caption("Figure 4. Gross natural flow moved by the trailing lag, by season: the sum of daily differences regardless of sign. Diversions are hit hardest in the irrigation season; reservoir accrual on the rising end and in winter, when the reservoirs fill.")]))
story.append(Spacer(1, 6))
story.append(table([["Season", "Diversions: under / over (kAF)", "Reservoir accrual: under / over (kAF)"],
                    ["Oct–Mar", "0 / 0", "+370.7 / −411.0"],
                    ["Apr–Jun (rising)", "+105.4 / −87.1", "+576.4 / −485.0"],
                    ["Jul–Sep (falling)", "+181.9 / −250.5", "+4.7 / −14.9"]], [1.6, 2.4, 2.5], num_cols=(1, 2)))
story.append(caption("Seven-year sums of daily differences, centered minus trailing. Under (+): natural flow the lag withheld. Over (−): phantom natural flow it handed out."))
story.append(Spacer(1, 6))
story.append(bullets([
    "<b>Diverters: the falling end does more than twice the damage.</b> 432 kAF gross over seven years in Jul–Sep against 193 kAF in Apr–Jun, about 62 kAF a year. It comes when natural flow is shortest and juniors are being cut, so each phantom or withheld cfs lands directly on the marginal rights. In the irrigation season the lag over-allocated more than it withheld (251 against 182 kAF): phantom natural flow is the larger error. The monthly net was largest in July 2010 (−26 kAF), July 2005 (−15 kAF) and July–August 2008 (−11 to −12 kAF).",
    "<b>Reservoirs: the rising end and winter.</b> Accrual timing shifts by about 130 kAF a year each way, but it mostly cancels: over seven years Walcott (13081000) is +23.4 kAF, Island Park (13042000) +11.3, American Falls (13076500) +5.2, Henrys Lake (13039000) −3.8 and Palisades (13032450) −3.1 kAF. The biggest years were WY2006 and WY2008 (about 300–370 kAF gross in Apr–Jun).",
    "<b>Canals most affected</b> (seven-year net, centered minus trailing natural flow): Reservation 13060501 −5.7 kAF, North Side Crosscut −4.5, Great Western −4.0, Milner-Gooding −3.7, Peoples −3.4, Idaho Canal (Idaho diversion dam 13057145) +3.4, Porter −2.9, Butte Market Lake −2.8, North Side Main −1.6 (+8.4 in spring, −9.9 in the irrigation season). Most canals gain on one end and lose on the other; Twin Falls Southside's natural flow nets to almost nothing (−0.3 kAF), but see its storage accounts below.",
]))
story.append(P("Year-end storage accounts", h2))
story.append(P("Over seven years the lag moved about 93 kAF of year-end storage between accounts (about 13 kAF a year). With centered gains:", body))
story.append(table([["Account", "Seven-year net (AF)", "Note"],
                    ["Uncontracted system space (T99)", "−48,621", "holds the storage nobody was charged for; net gain from the lag (4 years one way, 3 the other)"],
                    ["Mitigation Inc., Ririe space (T8)", "+31,582", "one year (fill timing)"],
                    ["Twin Falls Southside, American Falls WWS (T9) + Jackson (T1)", "+18,983", "through reservoir fill timing, not its canal's natural flow"],
                    ["Aberdeen-Springfield, American Falls (T10)", "+5,323", ""],
                    ["North Side Minidoka, American Falls (T10)", "+4,160", ""],
                    ["Idaho Canal (13057145), Palisades WWS (T4)", "+3,479", ""],
                    ["Great Western, Palisades WWS (T4)", "−2,708", ""],
                    ["South Side Minidoka, Walcott (T11)", "−1,955", ""]], [2.9, 1.2, 2.4], num_cols=(1,)))
story.append(caption("Positive: the account would end the year with more storage under centered gains, i.e. the trailing lag cost it that much."))
story.append(Spacer(1, 6))
story.append(P("In short, the lag mostly takes storage from spaceholders and leaves it in the uncontracted system space, and Twin Falls Southside is the largest single loser (about 2.7 kAF a year). Its loss comes through the timing of reservoir fill (its American Falls and Jackson space), which the lag shifts on the rising end, rather than through its own canal's natural flow.", body))
story.append(P("Window size at American Falls", h2))
story.append(P("WY2010 and WY2011 were rerun with the American Falls window at 5, 7, 10 and 15 days and compared with the same centered reference (diversion natural flow, gross daily differences):", body))
story.append(KeepTogether([fig(f4), caption("Figure 5. Irrigation-season deviation from the year-end reference falls steadily as the window shortens.")]))
story.append(Spacer(1, 6))
story.append(table([["Window (days)", "WY2010 Apr–Jun", "WY2010 Jul–Sep", "WY2010 total", "WY2011 Jul–Sep", "WY2011 total"],
                    ["5", "54.2", "79.7", "134.0", "31.9", "32.1"],
                    ["7 (now set)", "49.4", "82.6", "132.0", "36.9", "37.0"],
                    ["10", "50.7", "85.4", "136.0", "37.7", "37.8"],
                    ["15 (Fortran)", "54.5", "90.3", "144.7", "42.8", "43.0"]], [1.1, 1.08, 1.08, 1.08, 1.08, 1.08], num_cols=(1, 2, 3, 4, 5)))
story.append(caption("kAF, gross. WY2011 Apr–Jun is 0.2 kAF at every window (natural flow was ample)."))
story.append(Spacer(1, 6))
story.append(bullets([
    "Shorter is better in the irrigation season in both years: from 15 to 5 days the deviation drops 12% (WY2010) and 25% (WY2011).",
    "In spring the window matters less; 7 days was best in WY2010.",
    "Overall, 5–7 days does best. That supports keeping the window as small as the noise allows: the gain-error analysis (section 6) gives 396 cfs at 7 days against 345 at 10, a modest increase in daily noise for less lag, and for allocation the lag matters more than the noise.",
    "<b>Decision (user, 2026-12-19):</b> American Falls is set to 7 days, the smallest window with acceptable daily noise, to limit the curve shift. Storage use against the Fortran: WY2010 −95,334 AF, WY2011 −23,166 AF.",
]))

story.append(P("10. Decisions and recommendations", h1))
story.append(table([["Item", "Status"],
                    ["American Falls gain from Spring Creek (SNKWRAPC 25-2)", "Turned off; kept in configuration for comparison"],
                    ["American Falls gain", "Normal measured reach gain, 7-day trailing average (Fortran: 15)"],
                    ["Other reach windows (1, 4, 7 or 15 days)", "Unchanged"],
                    ["Seasonal curve, Kalman filter, seasonal lag correction", "Tested; not adopted"],
                    ["Optional: Walcott, Milner, near-Blackfoot to 10 days", "Not made; small effect"],
                    ["Centered year-end check", "Available as a test setting; not part of the accounting"],
                    ["American Falls window 7 days", "Set 2026-12-19 (user): smallest window with acceptable noise"],
                    ["Persistent gage/reservoir error (Jackson, Alpine, Palisades, Idaho Falls)", "Needs gage-record review; no window fixes it"]], [3.6, 2.9]))

story.append(Spacer(1, 8))
story.append(P("Transparency", h2))
story.append(P("Changes to the accounting affect water users unevenly, and users who cannot see how their natural flow and storage charges were computed have little reason to trust a change, or to accept the status quo once they find they were short-changed. Each step examined here can be inspected: the raw daily gains, the averaging applied to them, the year-end centered check, and the effect on each canal. Publishing those alongside the accounting would make the model less of a black box and changes like these easier to discuss on the evidence.", body))
story.append(P("Appendix: reproducing these results", h1))
code = ParagraphStyle("code", parent=small, fontName="Consolas", fontSize=8, leading=10.5, textColor=INK)
story.append(bullets([
    "Model run (network mode): <font face='Consolas'>dotnet run -c Release --project src/Idwr.WaterAccounting.Cli -- --dir D:/Data/SnakeRiver --basin snake_wd01 --verify-rpt --year 2010 --use-gis-network</font>",
    "<font face='Consolas'>IDWR_DBG_RAWGAIN=13077000</font> (or <font face='Consolas'>all</font>): prints each day's raw, unaveraged reach gain (RAWGAIN lines).",
    "<font face='Consolas'>IDWR_DBG_GAINMODEL=1</font>: prints the Spring Creek model's daily values when it is enabled.",
    "<font face='Consolas'>IDWR_GAIN_OVERRIDE=&lt;csv&gt;</font>: test-only replacement of the averaged gains (Date, Reach, GainCfs), used for the centered check; built by <font face='Consolas'>scripts/make_centered_gains.py</font>.",
    "Analyses: <font face='Consolas'>scripts/gain_smoothing_test.py</font> (section 5), <font face='Consolas'>scripts/reach_gain_window_test.py</font> (section 6), <font face='Consolas'>scripts/realtime_gain_options_test.py</font> (section 8), and the runs behind section 9 (station, reservoir and storage-account exports, trailing vs centered).",
    "Settings in <font face='Consolas'>basins/snake_wd01/basin.json</font>: <font face='Consolas'>ReachGainModels</font> (Spring Creek, off) and <font face='Consolas'>GainAveragingDaysByGage</font> (per-gage window override; 13077000: 7). The other windows come from the Fortran input.",
    "Detailed notes: <font face='Consolas'>basins/snake_wd01/NOTES_loss_sharing_and_fortran_patches.md</font>, section 10. Commits 470cbe2, 941b7db, 7117a0f, c284465, e2c0736, bcfae7e, b4c7149, e4eeb0e, cb88f0c, 13992c6.",
]))

def on_page(c, d):
    c.saveState(); c.setFont("Arial", 8); c.setFillColor(MUTED)
    c.drawString(0.9 * inch, 0.55 * inch, "American Falls reach gain and gain averaging — Snake WD01 model")
    c.drawRightString(letter[0] - 0.9 * inch, 0.55 * inch, f"{d.page}"); c.restoreState()
doc = SimpleDocTemplate(OUT, pagesize=letter, leftMargin=0.9 * inch, rightMargin=0.9 * inch, topMargin=0.8 * inch, bottomMargin=0.85 * inch,
                        title="American Falls Reach Gain and Gain Averaging", subject="Snake River WD01 water accounting model")
doc.build(story, onFirstPage=on_page, onLaterPages=on_page)
print("wrote", OUT)
