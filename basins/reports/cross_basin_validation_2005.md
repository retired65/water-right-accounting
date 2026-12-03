# IDWR Water Right Accounting — Cross-Basin Validation & Legacy Storage Audit (WY 2005)

## 1. Cross-Basin Routing Parity (`LegacyReach` vs. `UnifiedGisNetwork`, WY 2005)
All five Idaho water districts achieve **exact `0.0 AF` variance** between the legacy reach-by-reach solver (`LegacyReach`) and the directed GIS graph solver (`UnifiedGisNetwork`) after fixing fixed-width Fortran `R`-record concatenation in `LegacyFortranParser.cs` (e.g., `3710365551.73` -> `371,036 AF` at Palisades) and aligning `payette_wd65_edges.csv` return fractions (`0.0000`) with `basin.json`.

| Basin ID | Water District | Peak Physical Storage (AF) | Ending Storage Oct 31 (AF) | Legacy vs. GIS Delta (AF) | Status |
| :--- | :--- | ---: | ---: | ---: | :--- |
| **`boise_wd63`** | WD 63 — Boise River | 810,342.0 | 295,824.0 | **0.0** | Exact Parity |
| **`payette_wd65`** | WD 65 — Payette River | 858,430.0 | 463,274.0 | **0.0** | Exact Parity |
| **`snake_wd01`** | WD 01 — Upper Snake River | 3,449,005.3 | 1,300,134.2 | **0.0** | Exact Parity |
| **`bear_wd11`** | WD 11 — Bear River | 509,953.0 | 14,666.0 | **0.0** | Exact Parity |
| **`biglost_wd34`** | WD 34 — Big Lost River | 45,720.0 | 6,057.0 | **0.0** | Exact Parity |

---

## 2. Legacy Fortran Storage Report (`STORPT` / `SNKSTO`) vs. Engine Spaceholder Carryover
Contracted spaceholder allocations (`TierCapacitiesAf`) were imported directly from legacy `.STORPT` Table 2 (`boise_wd63`, `payette_wd65`) and `SNKSTO05.RPT` Part 1 (`snake_wd01`), and storage accounts were updated to fill sequentially by priority tier (`Tier 1 -> Tier 2 -> ...`) without debiting river reach transit losses against reservoir accounts.

| Basin ID | Report Year | Matched Spaceholders | Legacy Report Carryover (AF) | Engine Carryover (AF) | Net Variance (AF) | Primary Attribution of Variance |
| :--- | ---: | ---: | ---: | ---: | ---: | :--- |
| **`boise_wd63`** | 2005 | 29 | 308,160.8 | 295,823.9 | -12,336.9 (-4.0%) | Unrecorded Watermaster transfers (`New York -> Ridenbaugh` 44,156 AF), Rental Pool leases (`USBR -> ESA` 40,932 AF), and late-season fill (`22,379.6 AF`). |
| **`payette_wd65`** | 2004 | 32 | 153,038.9 | 243,655.7 | +90,616.8 | Uncontracted Cascade/Deadwood pool allocations (`99999901` / `99999902`) and manual Watermaster rental adjustments. |
| **`snake_wd01`** | 2005 | 186 | 959,603.8 | 849,393.9 | -110,209.9 (-11.5%) | WD 01 Rental Pool (`207,872 AF` initial supply), combined-group rollups (`CANIND`), and year-end footnotes (`a`–`ax`) exchange/mitigation credits. |
| **`bear_wd11`** | 2005 | 0 | — | — | — | Uses `.ALC` time-series files only; no separate `.STORPT` / `SNKSTO` report file. |
| **`biglost_wd34`** | 2005 | 0 | — | — | — | Uses `.ALC` time-series files only; no separate `.STORPT` / `SNKSTO` report file. |

---

## 3. Physical Contents vs. Legacy Storage Fill Mechanics (1985–2014 Audit)
Across all audited years (`basins/reports/annual_start_vs_fill_all_basins.csv`):
1. **Cumulative Fill Definition:** Legacy `StorptFill_AF` represents cumulative paper storage allocation (`Prior-Year Carryover + New Accrual`) at the Day of Allocation, tracking within 1–4% of `PeakPhys_AF` from `.HST`.
2. **Water-Year Boundary Offsets:** Because physical gauge contents are recorded on October 1 while storage reports close on October 31 after manual Watermaster adjustments, prior-year `Oct31Carry_AF` and next-year `StartPhys_AF` reflect both October storage accrual/releases and unrecorded year-end ledger reconciliations.
3. **Reach Loss Attribution:** Legacy IDWR Fortran models (`BOISTO`, `PAYSTO`, `SNKSTO`) reconcile unmeasured river reach gains/losses solely in the natural-flow pass (`WaterRightAllocator`) and deduct only surface evaporation from reservoir accounts (`ReconciliationMode.NestedDownstream` remains available as an opt-in physical seepage mode).

---

## 4. Supporting Artifacts
- `basins/reports/cross_basin_2005_summary.csv` — WY 2005 `LegacyReach` vs. `UnifiedGis` peak and ending storage parity table.
- `basins/reports/legacy_vs_engine_carryover_summary.csv` & `legacy_vs_engine_carryover_all_basins.csv` — Spaceholder-level comparison against `BOIA2005.STORPT`, `PAYA2004.STORPT`, and `SNKSTO05.RPT`.
- `basins/reports/annual_start_vs_fill_all_basins.csv` — Multi-decade (1985–2014) Day-1 physical contents vs. legacy report fill and October 31 carryover across all 5 basins.
