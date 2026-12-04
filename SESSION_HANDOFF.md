# IDWR Unified Water Right Accounting Suite — Session Handoff
**Date:** December 3, 2026  
**Repository:** `retired65/water-right-accounting` (`main`)  
**Runtime / Build:** .NET 8 Release (`Core`, `Cli`, `Desktop`, `Tests` — **29/29 xUnit tests passing**, **0 compiler warnings**)

## Completed Milestones
1. **5-Basin Forensic Audit & `SNKSTO` Verification (`ForensicAuditEngine.cs`, `LegacyStorptValidator.cs`):**
   - Multi-decade archive audit (`1985–2025`) comparing `.STOCRY`/`.CRY`, `.HST`, `.RTS`, and `.STORPT`/`SNKSTO` outputs across `boise_wd63`, `payette_wd65`, `snake_wd01`, `bear_wd11`, and `biglost_wd34`.
   - **Day-1 Bear Lake Startup Filter (`LegacyFortranParser.cs`):** Pre-seeds Day-1 reservoir contents from the first non-zero `R`-record when winter `R`-records are omitted, bringing `bear_wd11` and `biglost_wd34` to **0 flagged anomalies**.
   - **Forensic Audit Findings (`basins/reports/forensic_audit_all_basins_summary.md`):**
     - `bear_wd11` (7 yrs), `biglost_wd34` (16 yrs), and `snake_wd01` (15 yrs, `1998–2014`) achieved **0 `ENGINE_VS_STORPT_VARIANCE` flags** (all 124 flags in `snake_wd01` are raw historical `WY2010 -> WY2011` `.STOCRY` file resets where `1,131,864.5 AF` was dumped onto `13061610 Aberdeen-Springfield Canal` and `0.0 AF` on other accounts, which `--continuous` bypasses).
     - `boise_wd63` (23 yrs) and `payette_wd65` (21 yrs) show remaining `ENGINE_VS_STORPT_VARIANCE` concentrated in specific high-water/flood years (notably `2004`, `2010`, `2011`) and specific accounts (`13203000 NEW YORK` on Boise; `99999901 CASCADE UNCONTR` on Payette), alongside historical `.HST` Oct 31 `R`-record drops (`BASIN_RESERVOIRS`) on Payette.
2. **Basin-Specific `DefaultSlidingScale` Configuration (`BasinConfiguration.cs`, `LegacyBasinBuilder.cs`, `Program.cs`, `MainWindow.xaml.cs`, `IdwrWaterAccounting.pyt`):**
   - Added `DefaultSlidingScale` (`bool`, default `false`) to `BasinConfiguration` and auto-populated it in `LegacyBasinBuilder` (`true` for `boise*`, `false` for all other basins).
   - Updated `basins/*/basin.json` cleanly (`"DefaultSlidingScale": true` for `boise_wd63`; `"DefaultSlidingScale": false` for `snake_wd01`, `payette_wd65`, `bear_wd11`, `biglost_wd34`) while preserving `LateSeasonResetMonth = 11` and `LateSeasonResetDay = 1` on `snake_wd01` for the `1998–2014` archive.
   - Refactored CLI (`Program.cs`) to use tri-state `slidingScaleOverride` (`--sliding-scale` / `--no-sliding-scale`) falling back to `basin.DefaultSlidingScale`, and wired `basin.DefaultSlidingScale` into WPF Desktop (`MainWindow.xaml.cs`) and ArcGIS Pro (`basins/IdwrWaterAccounting.pyt`).
3. **Zero-Warning Release Build (`NhdMdbExtractor.cs`, `IdwrDbfVerifier.cs`):**
   - Guarded `OleDbConnection` calls in `NhdMdbExtractor.cs` with `OperatingSystem.IsWindows()` to clear all 6 `CA1416` platform-compatibility warnings.
   - Removed unused `enrichedStorage` variable assignments in `IdwrDbfVerifier.cs` to clear both `CS0219` warnings.
4. **True Multi-Year Continuous Simulation & Daily Ledgers (`UnifiedAccountingEngine.cs`, `WaterRightLedger.cs`, `StorageHistoryTracker.cs`, `StorageAllocator.cs`):**
   - `--continuous` chains Oct 31 ending accounts and active water rights directly into Nov 1 without annual `.STOCRY`/`.RTS` resets across CLI, WPF Desktop, and ArcGIS Pro.
   - Daily water-right (`--water-right-changes`) and storage account/transfer (`--storage-changes`) JSON ledgers extracted and wired for `boise_wd63`, `payette_wd65`, and `snake_wd01` (1,749 historical events).
   - Chapter 9 `ReconciliationMode.StorageReport` (`--storage-report-mode`) implemented with § 9.4 iterative pro-rata fill + 100% cap redistribution, § 9.5 easiest-to-fill usage deduction, and § 8.15 `LATE_SEASON_FILL__T98` holdback/reset.

## Key CLI Commands
```powershell
# Build & run full test suite (0 warnings, 29/29 passing)
dotnet build --configuration Release --nologo
dotnet test --configuration Release --no-build --nologo

# Continuous multi-year replay with historical change ledgers (sliding scale auto-resolved per basin)
.\src\Idwr.WaterAccounting.Cli\bin\Release\net8.0\Idwr.WaterAccounting.Cli.exe --basin boise_wd63 --dir D:\Data\BoiseRiver --continuous --water-right-changes basins\boise_wd63\boise_wd63_water_right_changes.json --storage-changes basins\boise_wd63\boise_wd63_storage_changes.json
.\src\Idwr.WaterAccounting.Cli\bin\Release\net8.0\Idwr.WaterAccounting.Cli.exe --basin snake_wd01 --dir D:\Data\SnakeRiver --continuous --storage-report-mode --water-right-changes basins\snake_wd01\snake_wd01_water_right_changes.json --storage-changes basins\snake_wd01\snake_wd01_storage_changes.json

# Run 5-basin forensic audit (single-year .STOCRY-seeded runs vs. historical STORPT)
.\src\Idwr.WaterAccounting.Cli\bin\Release\net8.0\Idwr.WaterAccounting.Cli.exe --forensic-audit --data-root D:\Data
```

## Suggested Next Steps
- **Investigate Remaining `ENGINE_VS_STORPT_VARIANCE` Outliers:**
  - **`payette_wd65` (`99999901 CASCADE UNCONTR`):** Inspect how uncontracted space (`99999901`) is allocated/evacuated during flood years (`2000`, `2001`, `2010`, `2011`) and handle missing Oct 31 `R`-records (`BASIN_RESERVOIRS`) gracefully.
  - **`boise_wd63` (`13203000 NEW YORK`):** Inspect WY2004 and flood-control surcharge years (`1986`) to reconcile New York Canal multi-tier carryover and flood-control evacuation against historical `STORPT`.
- **Add Unit Test for `DefaultSlidingScale`:** Add an xUnit test verifying `BasinConfiguration` deserialization and CLI/Desktop precedence for `DefaultSlidingScale`.