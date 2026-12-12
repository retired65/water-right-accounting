$p = "C:\Users\gdnewton\Downloads\IdwrWaterAccounting\src\Idwr.WaterAccounting.Core\Idwr.WaterAccounting.Core.csproj"
[xml]$x = Get-Content $p -Raw
$pg = $x.Project.PropertyGroup | Select-Object -First 1
if (-not $pg.GenerateDocumentationFile) {
    Copy-Item $p "$p.bak_$(Get-Date -Format 'yyyyMMdd_HHmmss')" -Force
    $e = $x.CreateElement("GenerateDocumentationFile"); $e.InnerText = "true"; $pg.AppendChild($e) | Out-Null
    $w = $x.CreateElement("NoWarn"); $w.InnerText = '$(NoWarn);1591'; $pg.AppendChild($w) | Out-Null
    $x.Save($p)
    Write-Host "[OK] Enabled XML doc generation in Core.csproj" -ForegroundColor Green
}
