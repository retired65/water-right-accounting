$r = "C:\Users\gdnewton\Downloads\IdwrWaterAccounting\README.md"
if (Test-Path $r) { Copy-Item $r "$r.bak_$(Get-Date -Format 'yyyyMMdd_HHmmss')" -Force }
$md = "# IDWR Water Accounting & 5-Basin GIS Network Pipeline`r`nModernized .NET 8 water-right and storage accounting engine coupled with ArcGIS Pro geodatabases (payette_wd65, boise_wd63, bear_wd11, biglost_wd34, snake_wd01)."
Set-Content $r $md -Encoding UTF8
Write-Host "[OK] Wrote README.md" -ForegroundColor Green
