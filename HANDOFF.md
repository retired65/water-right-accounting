> **Latest handoffs: [HANDOFF_2026-12-18b.md](HANDOFF_2026-12-18b.md)** (American Falls reach gain and averaging), [HANDOFF_2026-12-18.md](HANDOFF_2026-12-18.md) (Sand Creek branch, Reservation Canal at the Drop, Fort Hall rights), [HANDOFF_2026-12-17b.md](HANDOFF_2026-12-17b.md) (IDWR-first rights, power, Milner, physical flow estimate), [HANDOFF_2026-12-17.md](HANDOFF_2026-12-17.md) and [HANDOFF_2026-12-16.md](HANDOFF_2026-12-16.md). The notes below are older.

# IDWR Water Accounting — Session Handoff (Dec 2026)

## 1. Current State (All 5 Basins Parsed, Solved & Synced)
All five IDWR water accounting basins have been parsed from historical archives + modern PDF reports (through WY 2026), solved with `UnifiedAccountingEngine` (`--continuous --use-gis-network`), exported to `basins\gis_export\*.csv`, and loaded into `basins\IdwrWaterAccounting.gdb` (21,370,628 total rows across 15 daily tables, all with `ChartDate` populated).

| Basin | `BasinId` | Data Dir | Active Nodes / Reaches | `StorageDaily_*` | `StationDaily_*` | `EdgeDaily_*` |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: |
| **Snake River** | `snake_wd01` | `D:\Data\SnakeRiver` | 591 / 548 | 3,233,100 | 1,181,804 | 5,312,232 |
| **Boise River** | `boise_wd63` | `D:\Data\BoiseRiver` | 118 / 117 | 587,025 | 888,472 | 2,035,020 |
| **Payette River** | `payette_wd65` | `D:\Data\PayetteRiver` | 145 / 144 | 609,392 | 1,326,110 | 1,741,120 |
| **Bear River** | `bear_wd11` | `D:\Data\BearRiver` | 227 / 226 | 1,434,816 | 717,288 | 1,584,276 |
| **Big Lost River** | `biglost_wd34` | `D:\Data\BigLostRiver` | 38 / 37 | 80,000 | 135,009 | 483,200 |

## 2. Scripts & Code Updated
* **PDF-to-`.HST`/CSV Converters (`scripts\`):**
  * `convert_snake_pdfs.py` (2015–2026)
  * `convert_boise_pdfs.py` (2015–2026; requires 3 args: `<pdf_root> <output_root> <template_year>`)
  * `convert_payette_pdfs.py` (2017–2026; clamps reach actual dates `<= Oct 31` of each WY)
  * `convert_biglost_pdfs.py` (2019, 2025, 2026)
  * `convert_bear_pdfs.py` (2017–2026)
* **Master Pipeline & GDB Sync (`scripts\`):**
  * `update_all_basins.ps1` — runs all 5 PDF converters, builds Release CLI, runs `--end-year 2026 --continuous --use-gis-network --export-timeseries` across all 5 basins, and syncs `IdwrWaterAccounting.gdb`. *(Close ArcGIS Pro before running so `.gdb` is unlocked.)*
  * `sync_all_basins_gdb.py` — truncates & reloads `StorageDaily_*`, `StationDaily_*`, and `EdgeDaily_*` in `IdwrWaterAccounting.gdb` via `arcgispro-py3\python.exe`.
* **C# Engine & Validator (`src\Idwr.WaterAccounting.Core\`):**
  * `UnifiedAccountingEngine.cs` — lowered minimum season threshold from `150` to `30` days (`if (dates.Count < 30) return null;`) so partial-season reports (Bear 2017–2026, Big Lost 2019/2026, Payette 2026) solve in `--continuous` mode.
  * `LegacyStorptValidator.cs` — updated `TABLE 5` / carryover matching for modern PDF storage reports; imported 34 Payette spaceholders into `basins\payette_wd65\basin.json` (`ContractCapacityAf` for Cascade `13244500` set to `653200`).

## 3. Validation & Remaining Next Steps
* **Mass-Balance Closure:** All 5 basins achieve `0.00 AF` maximum daily accounting residual across 44,548 simulated basin-days. Boise system ending storage matches Fortran `.RPT` within `-411.0 AF` (-0.14%) in WY 2005 (`295,824.0` vs `296,235.0 AF`) and `-1.2 AF` (-0.0003%) in WY 2025 (`381,883.0` vs `381,884.2 AF`).
* **Next Task — Individual Spaceholder Account Matching (`StorageHistoryTracker.cs`):**
  * Historical comparison (`basins\reports\historical_storpt_comparison_1995_2011.csv`) showed system totals match closely, while individual accounts like `USBR INSTREAM` (`13201991`), `F&G INSTREAM` (`13201990`), and `NEW YORK` (`13203000`) in Boise diverge because `StorageHistoryTracker.BuildContinuousStorageEvents` (lines 135–185) currently emits `AddUserSpace` / `ModifyUserSpace` with `Balance = 0` and misses `TABLE 4` (`TRANSFERS & RNT POOL`) `StorageTransfer` deltas.
  * **To resume:** Inspect `src\Idwr.WaterAccounting.Core\StorageHistoryTracker.cs` (lines 135–185) and `D:\Data\BoiseRiver\2005\BOIA2005.STORPT;96` (`TABLE 4`) to parse `StorageTransfer` events and pass `--storage-changes` in both `--verify-storpt` and `update_all_basins.ps1`.
