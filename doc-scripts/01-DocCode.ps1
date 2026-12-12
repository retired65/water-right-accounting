$f = "C:\Users\gdnewton\Downloads\IdwrWaterAccounting\src\Idwr.WaterAccounting.Core\AccountingEngine.cs"
Copy-Item $f "$f.bak_$(Get-Date -Format 'yyyyMMdd_HHmmss')" -Force
$c = Get-Content $f -Raw
if ($c -notmatch '<summary>') {
    $c = $c.Replace('public static class AccountingEngine', "/// <summary>Core daily hydrologic and water-right accounting engine for legacy basin archives.</summary>`r`npublic static class AccountingEngine")
    $c = $c.Replace('public static YearlyRunSummary? RunYear(', "/// <summary>Runs a single-year daily priority allocation, combined-station storage rollup, and reach-loss reconciliation.</summary>`r`n    public static YearlyRunSummary? RunYear(")
    Set-Content $f $c -Encoding UTF8
    Write-Host "[OK] Documented AccountingEngine.cs" -ForegroundColor Green
}
