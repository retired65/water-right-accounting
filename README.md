# IDWR Unified Water Right Accounting Suite (.NET 8 + ArcGIS Pro)

A unified, basin-agnostic water right and reservoir storage accounting engine in **.NET 8** with optional **ArcGIS Pro Python Toolbox (`.pyt`)** integration. Supports all five Idaho Department of Water Resources (IDWR) accounting basins (`boise_wd63`, `payette_wd65`, `snake_wd01`, `bear_wd11`, and `biglost_wd34`).

## Key Capabilities

* **Universal Demand-Driven Recursive Branch Routing (`WaterRightAllocator.cs`):** Routes natural flow across arbitrary nested river branches, tributaries, and offstream feeder canals using one unified priority-and-demand rule without basin-specific special cases.
* **Multi-Reservoir & Evaporation Accounting (`LegacyFortranParser.cs`, `StorageAllocator.cs`):** Parses fixed-width `F7.0 + F7.2` concatenated reservoir records, `E` evaporation records, Winter Water Savings pools, and multi-tier spaceholder accounts.
* **Polymorphic Rental Pool & Lease Manager (`RentalPoolManager.cs`, `RentalLeases.cs`):** Supports seasonal `IrrigationLease`, streamflow-protected `FlowAugmentationLease`, `AquiferRechargeLease`, and `PrivateBilateralLease` transfers via `--rental-leases`.
* **Standalone CLI + Optional ArcGIS Pro Toolbox (`basins/IdwrWaterAccounting.pyt`):** Runs 100% standalone from the .NET CLI with zero ArcGIS dependencies, or syncs `.gdb` network edits and imports `StorageDaily`, `StationDaily`, and `EdgeDaily` tables with Relationship Classes into `IdwrWaterAccounting.gdb` for charting in ArcGIS Pro.
* **Automated Watermaster Markdown Reports (`WatermasterReportWriter.cs`):** Generates annual reservoir summaries, ending spaceholder balances, and top diversion breakdowns (`basins/reports/*_watermaster_report.md`).

## Quick Start (CLI)

```powershell
# Run all unit tests
dotnet test tests/Idwr.WaterAccounting.Tests

# Run Boise River (WD 63) with directed branch routing, CSV time-series, and Markdown report
dotnet run --project src/Idwr.WaterAccounting.Cli -- --basin boise_wd63 --dir D:\Data\BoiseRiver --use-gis-network --export-timeseries --export-report

# Run Snake River (WD 01) and verify against legacy STORPT output
dotnet run --project src/Idwr.WaterAccounting.Cli -- --basin snake_wd01 --dir D:\Data\SnakeRiver --no-sliding-scale --use-gis-network --verify-storpt
```

### CLI Flags

| Flag | Description |
| :--- | :--- |
| `--basin <id>` | Basin configuration ID (`boise_wd63`, `payette_wd65`, `snake_wd01`, `bear_wd11`, `biglost_wd34`) |
| `--dir <path>` | Directory containing yearly historical `.RTS` and `.HST` files |
| `--use-gis-network` | Enable directed topological DAG routing across mainstem, tributaries, and nested branches |
| `--no-sliding-scale` | Disable Boise 60/15/25 Stewart & Bryan decree split (use for Snake, Payette, Bear, Big Lost) |
| `--iterative` | Enable iterative return-flow convergence solver |
| `--rental-leases <json>` | Apply seasonal water bank / bilateral storage leases from JSON |
| `--export-timeseries` | Export daily storage, station flow, and edge natural-flow CSVs to `basins/gis_export/` |
| `--export-report` | Generate a Watermaster Markdown summary report in `basins/reports/` |
| `--verify-storpt` | Compare ending storage balances against legacy FORTRAN `.STORPT` files |

## ArcGIS Pro Integration

1. Open **Catalog** in ArcGIS Pro -> **Toolboxes** -> **Add Toolbox** -> select `basins/IdwrWaterAccounting.pyt`.
2. Run **1. Sync GDB Edits to Accounting Engine** to export `AccountingNodes` and `AccountingReaches` from `IdwrWaterAccounting.gdb` into `basin.json` and `.graphml`.
3. Run **2. Run Accounting & Load GDB Time-Series** to execute the .NET engine and link `StorageDaily`, `StationDaily`, and `EdgeDaily` via Relationship Classes for one-click feature charting.
