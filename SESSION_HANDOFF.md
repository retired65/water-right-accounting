# Session Handoff — IDWR Water Accounting & 5-Basin GIS Network Pipeline

## Current State (2026-12-10 — Complete)
- **GitHub Repository:** `https://github.com` (`main`)
- **Canonical .NET 8 Solution:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting\IdwrWaterAccounting.slnx` (`src/Idwr.WaterAccounting.Core`, `src/Idwr.WaterAccounting.Cli`, `src/Idwr.WaterAccounting.Desktop`, `tests/Idwr.WaterAccounting.Tests`) — builds cleanly in `Release` with **0 warnings or errors**; **40/40 xUnit tests passing**.
- **Separated Combined Diversions vs. Combined Water Rights:**
  - **`CombinedDiversionManager.cs` (`src/Idwr.WaterAccounting.Core/Accounting/`):** Encapsulates physical delivery and storage rollups (`BuildStorageRollupMap`, `RollupDailyStorageDraws`), aggregating excess diversions (`Diversion - NaturalFlow`) across all member headgates/pumps (`A, B, C, ...`) into each group primary's (`Member == "A"`) spaceholder accounts.
  - **`CombinedWaterRightResolver.cs` (`src/Idwr.WaterAccounting.Core/Accounting/`):** Encapsulates decreed water-right pooling (`IsGroupPooledRight`, `ResolveAuthorizedStations`), pooling rights coded on `Member == "A"` across `A -> B -> C` while keeping individual direct rights coded on secondary members (`Member != "A"`, e.g., `9H R STURM #1` and `13B HARSHBARGER`) strictly on their owner station.
- **Snake River (`snake_wd01`) Canal/Power Loop & Tributary Diversion Parity:**
  - Verified that immediate loop-return routing (`GetImmediateLoopReturns` + `onPrimarySpine`) resolves power/spillback loop parity (`7,768,958.8 AF` GIS `NF_Div` vs. `7,746,151.1 AF` legacy station-mode in CY 2014; `0.29%` difference due to same-day Great Western spillback crediting) while preserving exact `EndStor` parity (`1,965,335.8 AF`) across all 15 historical years (`1998–2014`).
  - Added reach-start and `UpstreamGageStn` availability fallbacks in `WaterRightAllocator.cs` (`AllocateAlongDirectedNetwork` and `AllocateProportionalGisNetwork`) for diversions located on un-gaged tributary headwaters or upstream of their reach's gain injection gage, restoring exact parity for `13033010` (*Palisades Canal*, `11,651.2 AF`), `13047681` (*J HILL / Conant Creek*, `2,549.8 AF`), and `13054515` (*Canyon Creek Lateral pumps*, `1,519.9 AF`).
- **5-Basin Proportional Reach-Loss Conservation (`ReachLossAllocationMode`):**
  - Aligned `AllocateProportionalGisNetwork` reach-head physical flow propagation and storage target resolution across all 5 basins (`payette_wd65`, `boise_wd63`, `bear_wd11`, `biglost_wd34`, `snake_wd01`), conserving total conveyance loss (`NF_Loss + Stor_Loss`) to `0.1 AF` with identical `EndStor` across both `NaturalFlowWriteOff` and `Proportional` modes.
  - Toggleable across **CLI** (`--reach-loss-mode natural|proportional`), **Desktop** (`Loss Mode` dropdown), and **ArcGIS Pro Toolbox** (`IdwrWaterAccounting.pyt` Tool #1 `Reach Loss Allocation Mode` dropdown).
- **Legacy Reporting (`STORE.RPT` / `WRA.RPT`) & ArcGIS Pro Toolbox (`IdwrWaterAccounting.pyt`):**
  - Added legacy fixed-width `STORE.RPT` and `WRA.RPT` report generation (`src/Idwr.WaterAccounting.Core/Reporting/`) across **CLI**, **Desktop** (`MainWindow`), and **ArcGIS Pro Toolbox** (`IdwrWaterAccounting.pyt` Tool #1 `write_store_rpt` / `write_wra_rpt` parameters; fixed parameter indentation on `p_store_rpt`).
  - Updated `_sync_return_flow_toggle_layer` at the end of Tool #1 (`SyncAndRunWaterAccounting`) to automatically clear active map selections, invalidate `AccountingNodes`/`AccountingReaches` layer caches, run `ClearWorkspaceCache`, and refresh the active map view.
- **Unified Big Lost Historical Archive (`1993–2008`):**
  - Merged `2003–2008` split sub-models (`ABVRES` + `BLWRES`/`BLWRES2` + `CONNECT`) into unified `BLA2003`–`BLA2008` `.HST`, `.RTS`, and `.ALC` files at the root of `D:\Data\BigLostRiver\{year}\`.

---

## Statewide 5-Basin Geodatabase & Accounting Status (`D:\WRA\c4Basins\gis\`)

| Basin ID | Geodatabase | Nodes | Reaches | Current Status & Verification |
| :--- | :--- | :---: | :---: | :--- |
| **`payette_wd65`** | `Payette.gdb` | `156` active | `160` active | **Complete & Synced:** All 14 orphan diversions and 13 on-reservoir turnouts snapped; daily tables and relationship classes synced (`128,106.4 AF` WY 2011 closure). |
| **`boise_wd63`** | `Boise.gdb` | `153` active | `157` active | **Complete & Synced:** Built from `WRA_Nodes`/`WRA_Edges`; traced `WRA_E_TR_13201500_13201050`; converted 70 inline diversions to `JCT_*` + lateral stubs; synced daily tables (`510,708.1 AF` WY 2011 closure). |
| **`bear_wd11`** | `Bear.gdb` | `201+` active | `200+` active | **Complete & Synced:** Connected 4 reservoir/power orphans; enriched `Legacy_WRPODs` across ID/UT/WY; synced daily tables (`545,854.0 AF` closure). |
| **`biglost_wd34`** | `BigLost.gdb` | `137` active | `153` active | **Complete & Synced (`1993–2008`):** Patched Parsons Creek chain (`DIV_14860 -> DIV_14863` *No Tellum 3*), `DIV_13120745` (*Anderson*) junction `JCT_DIV_13120745` on `WRA_E_31`, and `WRA_E_101` (`DIV_14847 -> JCT_DIV_13123170`); validated (`0` errors); synced `StorageDaily_biglost_wd34` (`71,623` rows), `StationDaily_biglost_wd34` (`125,481` rows), `EdgeDaily_biglost_wd34` (`406,435` rows), and relationship classes (`4,546.0 AF` CY 2008 `EndStor` parity). |
| **`snake_wd01`** | `UpperSnake.gdb` | `515` active | `534` active | **Complete & Synced (`1998–2014`):** Validated (`0` orphans); updated un-gaged tributary / upstream-gage fallback and re-synced Tool #1 against `D:\Data\SnakeRiver`; synced `StorageDaily_snake_wd01` (`1,933,851` rows), `StationDaily_snake_wd01` (`741,305` rows), `EdgeDaily_snake_wd01` (`3,173,562` rows), and relationship classes (`1,965,335.8 AF` CY 2014 `EndStor` parity; `7,768,958.8 AF` `NF_Div`). |

---

## Optional Follow-Up Investigations
- **Re-sync `UpperSnake.gdb` with Secondary Direct-Right Isolation:** Run Tool #1 once more on `UpperSnake.gdb` if you want `StationDaily_snake_wd01` updated with the secondary-member direct water-right isolation (`9H`, `13B`).
