# Session Handoff — IDWR Water Accounting & 5-Basin GIS Network Pipeline

## Current State (2026-12-08)
- **GitHub Repository:** `https://github.com/retired65/water-right-accounting` (`main`)
- **Canonical .NET 8 Solution:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting\IdwrWaterAccounting.slnx` (`src/Idwr.WaterAccounting.Core`, `src/Idwr.WaterAccounting.Cli`, `src/Idwr.WaterAccounting.Desktop`, `tests/Idwr.WaterAccounting.Tests`) — builds cleanly in `Release` with **0 warnings or errors**; **33/33 xUnit tests passing**.
- **Proportional Reach-Loss Sharing (`ReachLossAllocationMode`):**
  - Added `ReachLossAllocationMode` (`NaturalFlowWriteOff` vs. `Proportional`) and `ProportionalReachLossAllocator` (`src/Idwr.WaterAccounting.Core/Accounting/`).
  - In `Proportional` mode, physical reach losses ($p = \text{Loss} / \text{TotalInflow}$) are shared proportionally between natural flow and residual stored flow ($\text{Stored} = Q_{\text{total}} - Q_{\text{nat}}$), using closed-form cumulative survival factors $S = \prod (1 - p_i)$ so upstream natural-flow diversions reduce downstream natural-flow reach loss and shift it onto stored flow.
  - Persists daily `NaturalFlowLossAf` and `StoredFlowLossAf` per edge in `DailyLedgerEntry` and `basins/gis_export/{basin}_edge_timeseries.csv` (`EdgeDaily_{basin}`).
  - Toggleable across **CLI** (`--reach-loss-mode natural|proportional`), **Desktop** (`Loss Mode` dropdown), and **ArcGIS Pro Toolbox** (`IdwrWaterAccounting.pyt` Tool #1 `Reach Loss Allocation Mode` dropdown).
- **Unified Big Lost Historical Archive (`1993–2008`):**
  - Merged `2003–2008` split sub-models (`ABVRES` + `BLWRES`/`BLWRES2` + `CONNECT`) into unified `BLA2003`–`BLA2008` `.HST`, `.RTS`, and `.ALC` files at the root of `D:\Data\BigLostRiver\{year}\` (leaving original subfolders untouched), enabling all 16 years (`1993–2008`) to run in a single unified GIS model (`136` nodes, `138` edges).

---

## Statewide 5-Basin Geodatabase & Accounting Status (`D:\WRA\c4Basins\gis\`)

| Basin ID | Geodatabase | Nodes | Reaches | Current Status & Verification |
| :--- | :--- | :---: | :---: | :--- |
| **`payette_wd65`** | `Payette.gdb` | `156` active | `160` active | **Complete & Synced:** All 14 orphan diversions and 13 on-reservoir turnouts snapped; daily tables and relationship classes synced (`128,106.4 AF` WY 2011 closure). |
| **`boise_wd63`** | `Boise.gdb` | `153` active | `157` active | **Complete & Synced:** Built from `WRA_Nodes`/`WRA_Edges`; traced `WRA_E_TR_13201500_13201050`; converted 70 inline diversions to `JCT_*` + lateral stubs; synced daily tables (`510,708.1 AF` WY 2011 closure). |
| **`bear_wd11`** | `Bear.gdb` | `201+` active | `200+` active | **Complete & Synced:** Connected 4 reservoir/power orphans; enriched `Legacy_WRPODs` across ID/UT/WY; synced daily tables (`545,854.0 AF` closure). |
| **`snake_wd01`** | `UpperSnake.gdb` | `515` active | `534` active | **Topology Validated (`PASSED`, 0 orphans):** Cleaned duplicate/cross-reservoir traces and self-loop; ready for **Tool #1** (`D:\Data\UpperSnakeRiver`). |
| **`biglost_wd34`** | `BigLost.gdb` | `127+` active | `130+` active | **CLI Unified Run & Edge Loss Export Verified (`1993–2008`):** Verified `Proportional` reach-loss splitting across `GAGE_13127000->DIV_13126500`, `GAGE_13130500->JCT_DIV_13130525`, `GAGE_13132100->DIV_14700`, and `GAGE_13132390->DIV_14705` (`386,814` edge rows). **Remaining GIS step:** Patch `DIV_14860 -> DIV_14863` (*No Tellum 3*) Parsons Creek chain (`DIV_14861`, `DIV_13124195`, `DIV_13123060`, `DIV_14862`), `DIV_13120745` (*Anderson*) on `WRA_E_31`, and `WRA_E_101` in `BigLost.gdb` -> **Tool #4** (`0` errors) -> **Tool #1** (`Reach Loss Allocation Mode = Proportional`). |

---

## Next Session Checklist
1. **`BigLost.gdb` (`biglost_wd34`):** Run the `arcpy` network patch in ArcGIS Pro (using auto-detected `NHDFlowline` layer) -> **Tool #4** (`0` broken reaches, `0` orphans) -> **Tool #1** (`D:\Data\BigLostRiver`, `Reach Loss Allocation Mode = Proportional`, `Peak Storage Allocation Date`, `65%`).
2. **`UpperSnake.gdb` (`snake_wd01`):** Open Upper Snake map -> run **Tool #1** (`D:\Data\UpperSnakeRiver`, `Peak Storage Allocation Date`, `65%`).
3. **Final CLI Parity Check:** Run `--verify-storpt --use-gis-network` across `biglost_wd34` and `snake_wd01`.
