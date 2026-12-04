# IDWR Historical Output vs. Clean .NET 8 Model ? Variance Attribution Report

This report categorizes why historical Fortran `STORPT` / `SNKSTO` outputs diverge from the clean, conservation-enforcing `.NET 8` accounting engine across 1985?2025.

| Basin | Attribution Category | Flagged Events | Cumulative Abs Delta (AF) | Largest Single Variance |
| :--- | :--- | :---: | :---: | :--- |
| `bear_wd11` | Cat 3: Legacy Fixed-Width .HST R-Record Formatting / Gage Spikes | 2 | 860,764.0 | WY2007 BASIN_RESERVOIRS (+582,664.0 AF) |
| `boise_wd63` | Cat 1: Manual Inter-Year Carryover Adjustments (.STOCRY Jumps) | 12 | 183,452.6 | WY2001 USER_13201991 (-54,120.0 AF) |
| `boise_wd63` | Cat 2: Legacy Negative Carryover / Excess-Use Debt | 5 | 52,347.7 | WY2001 UNITED STATES OF AMERICA ACTING THROUGH (T4) (-49,210.7 AF) |
| `boise_wd63` | Cat 3: Legacy Fixed-Width .HST R-Record Formatting / Gage Spikes | 1 | 1,086,721.0 | WY1986 BASIN_RESERVOIRS (+1,086,721.0 AF) |
| `boise_wd63` | Cat 4: Flood-Control / Uncontracted Surcharge Above Contract Cap | 28 | 1,825,278.0 | WY1986 BASIN_RESERVOIRS (+100,097.0 AF) |
| `boise_wd63` | Cat 5: Storage Report Methodology (Day-of-Allocation Pro-Rata, Late Fill Reset, Off-Line Rental Trades) | 426 | 2,933,854.5 | WY2004 13203000 NEW YORK (+107,694.6 AF) |
| `payette_wd65` | Cat 1: Manual Inter-Year Carryover Adjustments (.STOCRY Jumps) | 163 | 1,011,509.2 | WY2006 CASCADE UNCONTR (+249,453.8 AF) |
| `payette_wd65` | Cat 2: Legacy Negative Carryover / Excess-Use Debt | 94 | 208,366.3 | WY1993 CASCADE UNCONTR (T5) (-79,780.9 AF) |
| `payette_wd65` | Cat 3: Legacy Fixed-Width .HST R-Record Formatting / Gage Spikes | 4 | 1,757,894.9 | WY1985 BASIN_RESERVOIRS (+485,133.0 AF) |
| `payette_wd65` | Cat 5: Storage Report Methodology (Day-of-Allocation Pro-Rata, Late Fill Reset, Off-Line Rental Trades) | 469 | 2,689,477.4 | WY2010 99999901 CASCADE UNCONTR (-206,805.8 AF) |
| `snake_wd01` | Cat 1: Manual Inter-Year Carryover Adjustments (.STOCRY Jumps) | 124 | 2,952,311.8 | WY2011 Aberdeen-Springfield Canal (+1,045,195.5 AF) |
