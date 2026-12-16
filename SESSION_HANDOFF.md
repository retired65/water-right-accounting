# IDWR Water Accounting Engine — Session Handoff

## 1. Current Baseline & Pipeline Status
- **Repository:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting`
- **Legacy Archive Data:** `D:\Data` (`BoiseRiver`, `SnakeRiver`, `PayetteRiver`, `BearRiver`, `BigLostRiver`)
- **Mass-Balance Closure:** All 5 basins (`snake_wd01`, `boise_wd63`, `payette_wd65`, `bear_wd11`, `biglost_wd34`) solve with `0.00 AF` daily accounting residual and sync to `basins\IdwrWaterAccounting.gdb` (21,370,628 total rows).
- **System-Wide Storage Accuracy:** Ending physical storage matches legacy Fortran `.RPT` closely (within `-0.14%` in Boise WY 2005 and `-0.0003%` in WY 2025).

---

## 2. Key Legacy Fortran Findings (`BOIWRA.FOR`, `BOISTO.FOR`, `BOIA2005WRA.IND`, `BOIA2005.DPL`)
Auditing the legacy Fortran source code and data files in `D:\Data\BoiseRiver\2005\` resolved several structural mismatches:

1. **`.STOCRY` Fixed-Width Column Layout (`BOISTO.FOR` line 45):**
   - Uses `FORMAT(I8,1X,A18,F5.1,2F8.1,2F3.1,2F10.1)`.
   - Columns 48–53 (`2F3.1`, Anderson Ranch & Lucky Peak Last Fill carryover) print `0.00.0` with no whitespace, causing whitespace-delimited regexes to fail silently and skip Tier 2/3/5 carryover initialization.
2. **Transfers & Rental Pool (`STORPT` Table 4):**
   - Leased/transferred water (e.g., `RIDENBAUGH` `+44,156.0 AF`, `ENDANGERED SPECIES` `99999200` `+41,299.0 AF`, `BOISE R WATER BANK` `99999950` `+70.0 AF`) regularly exceeds base `ContractSpace` (or targets `0.0 AF` contract pool accounts) and is applied at peak irrigation season (`June 1`).
3. **Instream / Minimum Streamflow Rights & Releases (`BOIWRA.FOR`, `BOIA2005.DPL`):**
   - `13201990` (`F&G INSTREAM`, `80 cfs` target) and `13201991` (`USBR INSTREAM`, `160 cfs` target) have `JC = -2` in `BOIA2005.DPL;22` (and `JR = 0` in `.RTS`). They are **not physical canal diversions** and must never be recorded as diversions in `StationDaily_*`.
   - They draw from **natural flow first** (`WaterRightAllocator`), protecting natural flow upstream/at the instream reach (`r <= insReach`) while leaving it available to downstream reaches (`r > insReach`). Only the **unmet natural-flow shortfall** (`Math.Max(0, targetAf - instreamNatFlowSatisfiedAf)`) is deducted from their storage accounts (`1,269.4 AF` and `2,538.9 AF` in WY 2005; `0.0 AF` in wet years).
   - `99999200` (`ENDANGERED SPECIES`) and `99999950` (`BOISE R WATER BANK`) are non-diversion pool accounts that release their leased balance over summer (`0.0 AF` ending Oct 31).
4. **Lumped Reach Boundaries & Reservoirs (`BOIA2005WRA.IND`, `BOIA2005.DPL`):**
   - Legacy Fortran models are **lumped reach models** bounded only by measured `.HST` `F`-gages. Un-gaged intermediate nodes (`13203600`, `13205642`, `13210829`) and return drains (`13210810..13212890`) had previously been chained as mainstem reaches, creating phantom natural gain.
   - `13203000` (`NEW YORK`) and `13202995` (`PENITENTIARY`) divert **above** `13202000` (`Boise River near Boise`, Reach 3), and the 4th reservoir is `13203550` (`DIVERSION_DAM_HUBBARD`).
   - Reservoir storage right caps in `BOIWRA.FOR` are `DATA RST/260624.,11600.,413770.4,228169.0,36259.6,36201.0/` (`jr = 1..6`).
5. **Sliding-Scale Multi-Pass Resets (`BOIWRA.FOR` lines 1529–1536):**
   - Stewart (`1864–1906`) and Bryan (`1907–1929`) decrees run in 3 passes separated by priority date resets (`1864-06-01`, `1894-07-02`, `1911-01-13`). Because modelers occasionally entered non-standard ratios across years (e.g., `.65 / .15 / .25`), pass order must be preserved directly from `.RTS` file resets rather than assuming exact `60/15/25` sums.

---

## 3. Code Changes Completed in This Session
- **`src\Idwr.WaterAccounting.Core\StorageHistoryTracker.cs`:**
  - Removed `ContractSpace` cap on positive `StorageTransfer` deltas.
  - Auto-created `0.0 AF` contract pool accounts (`99999200`, `99999950`) on positive transfers and added seasonal release events so they draw down to `0.0 AF` by Oct 31.
  - Scheduled `STORPT` Table 4 transfers/rental pool events on `June 1` of each water year.
  - Regenerated `basins\boise_wd63\boise_wd63_storage_changes.json` (`2,284` events).
- **`src\Idwr.WaterAccounting.Core\LegacySpaceholderLoader.cs`:**
  - Implemented fixed-width `FORMAT(I8,1X,A18,F5.1,2F8.1,2F3.1,2F10.1)` parsing for `.STOCRY` plus `STORPT` Table 3 carryover fallback.
- **`src\Idwr.WaterAccounting.Core\FloodControlAndSpillEngine.cs`:**
  - Restricted reverse-tier flood evacuation to `Tier >= 98` (protecting Tier 1–5 contracted spaceholders during non-flood drawdown) and removed daily multiplicative `curPhysStorageAf / paperSum` scaling on contracted accounts.
- **`src\Idwr.WaterAccounting.Core\LegacyStorptValidator.cs` & `Program.cs`:**
  - Wired `--storage-changes`, `ReconciliationMode.StorageReport`, and per-year `ImportContractSpaceFromStorpt` into `--verify-storpt`.
- **`src\Idwr.WaterAccounting.Core\LegacyFortranParser.cs`, `StorageAllocator.cs`, `ReachGainCalculator.cs`, `WaterRightAllocator.cs`, `SlidingScaleWaterRightSplitter.cs`:**
  - Updated storage right caps to `RST = [260624.0, 11600.0, 413770.4, 228169.0, 36259.6, 36201.0]` (`jr = 1..6`).
  - Added `TributaryInflowStns` summation in `ParseHst` and signed reach gain accumulation (`Math.Max(0.0, cumNat + reachGains[r])`).
  - Separated `13201990` and `13201991` into `INSTREAM_{stn}` targets (excluded from canal `MeasuredDiversionsAf`), marked them `IsInstreamFlowRight = true`, protected upstream natural flow (`r <= insReach`), and deducted only unmet natural-flow shortfalls from storage.
  - Preserved `.RTS` pass resets (`GetPassAdjustedDate`) without double-splitting pre-split `.RTS` files.
- **`basins\boise_wd63\basin.json`:**
  - Imported real 5-tier contract space (`986,624.0 AF`), added `BOISTO.FOR` station rollups (`13210005 -> 13209480`, Eagle Island canals -> `99999100`), collapsed un-gaged reaches, moved `13203000`/`13202995` to Reach 3 (above `13202000`), and set `13203550` as the 4th reservoir.

---

## 4. Next Steps to Resume
1. **Run & Inspect WY 2005 Verification for Latest Instream Patch:**
   ```powershell
   dotnet run --project src\Idwr.WaterAccounting.Cli -c Release -- --basin boise_wd63 --dir D:\Data\BoiseRiver --verify-storpt --year 2005
   ```
   Confirm `13201990 F&G INSTREAM` (`~47,744.5 AF`) and `13201991 USBR INSTREAM` (`~93,995.8 AF`) draw natural flow first and deduct only their unmet seasonal shortfall.
2. **Close Remaining Boise WY 2005 Account Variances:**
   - Ensure `Tier 5` (`36,201.0 AF` Lucky Peak Last Fill for `13201991 USBR INSTREAM`) fills when `Tier 4` (Anderson Last Fill) does not fill.
   - Apply `BOISTO.FOR` operational conveyance/evap shrinkage (`0.96433` on non-instream/non-power irrigation accounts) and reconcile `NEW YORK` (`116,798.9 AF`) and `RIDENBAUGH` (`0.2 AF`) against `BOIA2005.RPT;1`.
3. **Audit Other 4 Basins (`SnakeRiver`, `PayetteRiver`, `BearRiver`, `BigLostRiver`):**
   - Cross-check legacy `.FOR` (`SNKWRA*.FOR`, `PAYWRA*.FOR`, `BARWRA4.FOR`, `BL*.FOR`) and `.WRA.IND`/`.DPL` files to ensure lumped gaged reach boundaries, fixed-width `.STOCRY`/`.RTS` formats, and `basin.json` contract spaces are aligned across all basins.
4. **Validate Individual Diversion Timeseries & Sync `.gdb`:**
   - Add a legacy `.RPT` diversion validator (`CFS DIVN / CFS NAT / CFS STOR / AF USED`) against `StationDaily_*` exports.
   - Export `--storage-changes` for all 5 basins, wire `--storage-changes` into `scripts\update_all_basins.ps1`, and re-run the full pipeline (ensure ArcGIS Pro is closed so `IdwrWaterAccounting.gdb` is unlocked).
