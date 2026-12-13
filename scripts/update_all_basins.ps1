$ErrorActionPreference = "Stop"
$RepoRoot = "C:\Users\gdnewton\Downloads\IdwrWaterAccounting"
$ArcPy    = "C:\Program Files\ArcGIS\Pro\bin\Python\envs\arcgispro-py3\python.exe"
Set-Location $RepoRoot

Write-Host "=== 1. CONVERTING PDF REPORTS TO .HST & CSV ===" -ForegroundColor Cyan
python scripts\convert_snake_pdfs.py
python scripts\convert_boise_pdfs.py "C:\Users\gdnewton\Desktop\IDWR_WD01_Reports\BoiseRiver" "D:\Data\BoiseRiver" "D:\Data\BoiseRiver\2005"
python scripts\convert_payette_pdfs.py
python scripts\convert_biglost_pdfs.py
python scripts\convert_bear_pdfs.py

Write-Host "`n=== 2. BUILDING & RUNNING C# UNIFIED ACCOUNTING ENGINE ===" -ForegroundColor Cyan
dotnet build src\Idwr.WaterAccounting.Cli -c Release

$Basins = @(
    @{ Id = "snake_wd01";   Dir = "D:\Data\SnakeRiver";   Rts = "basins\snake_wd01\clean_unified.rts";   Extra = @() },
    @{ Id = "boise_wd63";   Dir = "D:\Data\BoiseRiver";   Rts = "basins\boise_wd63\clean_unified.rts";   Extra = @("--sliding-scale") },
    @{ Id = "payette_wd65"; Dir = "D:\Data\PayetteRiver"; Rts = "basins\payette_wd65\clean_unified.rts"; Extra = @() },
    @{ Id = "biglost_wd34"; Dir = "D:\Data\BigLostRiver"; Rts = "basins\biglost_wd34\clean_unified.rts"; Extra = @() },
    @{ Id = "bear_wd11";    Dir = "D:\Data\BearRiver";    Rts = "basins\bear_wd11\clean_unified.rts";    Extra = @() }
)

foreach ($b in $Basins) {
    Write-Host "`n-> Solving $($b.Id)..." -ForegroundColor Yellow
    $cliArgs = @(
        "run", "--no-build", "--project", "src\Idwr.WaterAccounting.Cli", "-c", "Release", "--",
        "--dir", $b.Dir,
        "--basin", $b.Id,
        "--rts-file", $b.Rts,
        "--end-year", "2026",
        "--continuous",
        "--use-gis-network",
        "--export-timeseries"
    ) + $b.Extra
    & dotnet @cliArgs
}

Remove-Item "basins\gis_export\boiseriver_*.csv" -Force -ErrorAction SilentlyContinue

Write-Host "`n=== 3. SYNCING ALL 5 BASINS TO IDWRWATERACCOUNTING.GDB ===" -ForegroundColor Cyan
& $ArcPy "scripts\sync_all_basins_gdb.py"
