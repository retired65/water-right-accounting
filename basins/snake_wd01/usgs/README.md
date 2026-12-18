# USGS daily flows (downloaded 2026-12-17)

`milner_daily_cfs.csv`: daily mean discharge (cfs, parameter 00060, statistic 00003), WY1996-2011, from
`https://waterservices.usgs.gov/nwis/dv/?format=rdb&sites=13087505,13087995,13088000&parameterCd=00060&statCd=00003&startDT=1995-10-01&endDT=2011-09-30`

| Station | What it measures |
|---|---|
| 13087505 | Lower Milner Power Plant (the Milner hydro diversion, right 1-7011; returns about a mile below the dam) |
| 13087995 | Snake River at Milner: river flow past the dam (spill/bypass) |
| 13088000 | Snake River at Milner Total Flow, 0.4 mi below the dam = 13087995 + 13087505 |

Checks:
- Plant plus river equals the total on every day but one (`SumMinusTotal`).
- The HST `13088000F` record (the Fortran's Milner reach end) is the USGS total: WY2010 391 of 396 days within 1%, WY2011 361 of 365.
- The power plant carries most of the outflow: WY2010 857 of 1,037 kAF, WY2011 2,438 of 4,111 kAF.
