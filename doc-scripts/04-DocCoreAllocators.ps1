# Run-CoreXmlDocs-v2.ps1
# Clean, here-string-free PowerShell 7 script to add C# XML documentation comments across
# WaterRightAllocator.cs, StorageAllocator.cs, FloodControlAndSpillEngine.cs, and ReturnFlowCalculator.cs,
# with timestamped backups and Release build + xUnit test verification.

$ErrorActionPreference = "Stop"
$repoRoot = "C:\Users\gdnewton\Downloads\IdwrWaterAccounting"
$coreDir = Join-Path $repoRoot "src\Idwr.WaterAccounting.Core"
$scriptsDir = Join-Path $repoRoot "doc-scripts"
$solutionFile = Join-Path $repoRoot "IdwrWaterAccounting.slnx"

New-Item -ItemType Directory -Path $scriptsDir -Force | Out-Null

function Update-FileDoc {
    param(
        [string]$FilePath,
        [array]$Replacements
    )
    if (-not (Test-Path $FilePath)) {
        Write-Warning "File not found: $FilePath"
        return
    }
    $content = Get-Content -Path $FilePath -Raw
    $changed = $false
    foreach ($rep in $Replacements) {
        $target = $rep[0]
        $docBlock = $rep[1]
        $marker = $rep[2]
        if ($content -notmatch [regex]::Escape($marker) -and $content.Contains($target)) {
            $content = $content.Replace($target, "$docBlock`r`n$target")
            $changed = $true
        }
    }
    if ($changed) {
        $bak = "$FilePath.bak_$(Get-Date -Format 'yyyyMMdd_HHmmss')"
        Copy-Item -Path $FilePath -Destination $bak -Force
        Set-Content -Path $FilePath -Value $content -Encoding UTF8 -NoNewline
        Write-Host "[OK] Documented $(Split-Path $FilePath -Leaf) (backup: $(Split-Path $bak -Leaf))" -ForegroundColor Green
    } else {
        Write-Host "[SKIP] $(Split-Path $FilePath -Leaf) already documented" -ForegroundColor DarkGray
    }
}

# 1. WaterRightAllocator.cs
$wraDocLines = @(
    '    /// <summary>Routes and allocates daily natural flow across water rights in ascending priority-date order.</summary>',
    '    /// <param name="rights">Decreed water rights eligible for allocation.</param>',
    '    /// <param name="obsList">Daily reach observations containing gage flows, reservoir storage changes, and measured diversions.</param>',
    '    /// <param name="reachGains">Net daily natural-flow gains (AF) indexed by reach.</param>',
    '    /// <param name="maxReach">Maximum reach index for legacy tabular routing.</param>',
    '    /// <param name="network">Optional directed GIS river network for node/edge routing and immediate canal/power loop returns.</param>',
    '    /// <param name="currentDate">Current simulation date used to filter seasonal water-right activation windows.</param>',
    '    /// <param name="cumulativeRightVolumeAf">Optional running seasonal volume tracker (AF) keyed by RightId.</param>',
    '    /// <param name="basin">Optional basin configuration providing station-to-reach mappings, combined groups, and reservoir metadata.</param>',
    '    /// <param name="reachLossMode">Conveyance-loss accounting mode (NaturalFlowWriteOff vs. Proportional).</param>',
    '    /// <returns>A <see cref="NaturalFlowAllocationResult"/> detailing station natural-flow awards, reservoir accruals, and edge losses.</returns>'
) -join "`r`n"

$wraReplacements = @(
    @(
        'public record NaturalFlowAllocationResult(',
        '/// <summary>Captures daily natural-flow allocations by diversion station, reservoir accrual, outlet pass-through, instream flow satisfaction, and reach conveyance losses.</summary>',
        'Captures daily natural-flow allocations'
    ),
    @(
        'public static class WaterRightAllocator',
        '/// <summary>Allocates daily natural flow in priority-date order across legacy reach models and directed GIS river networks, supporting both NaturalFlowWriteOff and Proportional reach-loss modes.</summary>',
        'Allocates daily natural flow in priority-date order'
    ),
    @(
        '    public static NaturalFlowAllocationResult AllocateDailyNaturalFlow(',
        $wraDocLines,
        'Routes and allocates daily natural flow across water rights'
    ),
    @(
        '    private static NaturalFlowAllocationResult AllocateAlongDirectedNetwork(',
        '    /// <summary>Allocates natural flow along the directed GIS river spine with immediate loop-return crediting (GetImmediateLoopReturns) and reach-start / UpstreamGageStn fallbacks for un-gaged tributary headwaters.</summary>',
        'Allocates natural flow along the directed GIS river spine'
    ),
    @(
        '    private static NaturalFlowAllocationResult AllocateProportionalGisNetwork(',
        '    /// <summary>Allocates natural flow along the GIS spine while partitioning reach conveyance losses proportionally between natural flow and stored water.</summary>',
        'Allocates natural flow along the GIS spine while partitioning'
    ),
    @(
        '    private static NaturalFlowAllocationResult AllocateProportionalReachLoss(',
        '    /// <summary>Allocates natural flow across legacy numbered reaches while partitioning conveyance losses proportionally between natural and stored water.</summary>',
        'Allocates natural flow across legacy numbered reaches while partitioning'
    ),
    @(
        '    public static NaturalFlowAllocationResult AllocateIterative(',
        '    /// <summary>Iteratively solves daily natural-flow allocation and lagged return-flow feedback until station allocations converge within <paramref name="toleranceAf"/>.</summary>',
        'Iteratively solves daily natural-flow allocation and lagged return-flow'
    )
)
Update-FileDoc -FilePath (Join-Path $coreDir "WaterRightAllocator.cs") -Replacements $wraReplacements

# 2. StorageAllocator.cs
$storReplacements = @(
    @(
        'public static class StorageAllocator',
        '/// <summary>Initializes spaceholder reservoir accounts (including Palisades WWS Tier 2 and UNCONTRACTED_SYSTEM__T99) and executes daily storage draws, tiered reservoir fill, and flood/spill reconciliation.</summary>',
        'Initializes spaceholder reservoir accounts'
    ),
    @(
        '    public static List<SpaceholderAccount> InitializeAccounts(',
        '    /// <summary>Builds Day-1 spaceholder accounts from basin contract capacities or carryover balances and reconciles remaining physical contents into UNCONTRACTED_SYSTEM__T99.</summary>',
        'Builds Day-1 spaceholder accounts from basin contract capacities'
    ),
    @(
        '    public static double StepDailyStorage(',
        '    /// <summary>Advances daily reservoir accounts by accruing winter water savings, deducting combined-station excess diversions, filling contracted tiers on positive delta-S, and reconciling flood releases.</summary>',
        'Advances daily reservoir accounts by accruing winter water savings'
    )
)
Update-FileDoc -FilePath (Join-Path $coreDir "StorageAllocator.cs") -Replacements $storReplacements

# 3. FloodControlAndSpillEngine.cs
$floodReplacements = @(
    @(
        'public record DailyFloodAndSpillResult(',
        '/// <summary>Summarizes daily outlet spill, flood-control releases, and evacuated uncontracted vs. contracted storage volumes (AF).</summary>',
        'Summarizes daily outlet spill'
    )
)
Update-FileDoc -FilePath (Join-Path $coreDir "FloodControlAndSpillEngine.cs") -Replacements $floodReplacements

# 4. ReturnFlowCalculator.cs
$retReplacements = @(
    @(
        'public record ReturnFlowRule(',
        '/// <summary>Defines a lagged or same-day return-flow fraction from a source diversion station back to a target reach.</summary>',
        'Defines a lagged or same-day return-flow fraction'
    ),
    @(
        'public class ReturnFlowCalculator',
        '/// <summary>Computes daily reach-level return flows by applying configured fractional and lagged return rules to measured station diversions.</summary>',
        'Computes daily reach-level return flows'
    ),
    @(
        '    public Dictionary<int, double> ComputeDailyReturnFlows(',
        '    /// <summary>Aggregates observed reach return flows with newly routed and lagged return flows from daily station diversions.</summary>',
        'Aggregates observed reach return flows'
    )
)
Update-FileDoc -FilePath (Join-Path $coreDir "ReturnFlowCalculator.cs") -Replacements $retReplacements

# Save a reusable copy into doc-scripts\04-DocCoreAllocators.ps1
Copy-Item -Path $PSCommandPath -Destination (Join-Path $scriptsDir "04-DocCoreAllocators.ps1") -Force -ErrorAction SilentlyContinue

Write-Host "`nVerifying Release build and xUnit tests..." -ForegroundColor Cyan
dotnet build $solutionFile -c Release
dotnet test $solutionFile -c Release --no-build
