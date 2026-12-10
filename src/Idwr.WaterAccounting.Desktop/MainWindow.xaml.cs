using System.IO;
using System.Windows;
using Microsoft.Win32;
using Idwr.WaterAccounting.Core;
using Idwr.WaterAccounting.Core.Reporting;

namespace Idwr.WaterAccounting.Desktop;

public partial class MainWindow : Window
{
    private List<string> _csvLines = new();
    private string _defaultCsvName = "basin_accounting.csv";
    private List<YearlyRunSummary> _lastSummaries = new();

    private static readonly Dictionary<string, string> BasinFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["boise_wd63"] = @"D:\Data\BoiseRiver",
        ["payette_wd65"] = @"D:\Data\PayetteRiver",
        ["snake_wd01"] = @"D:\Data\SnakeRiver",
        ["bear_wd11"] = @"D:\Data\BearRiver",
        ["biglost_wd34"] = @"D:\Data\BigLostRiver"
    };

    public MainWindow()
    {
        InitializeComponent();
        RefreshBasinList();
        DirBox.ItemsSource = BasinFolders.Values.ToList();
    }

    private void OnBasinSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (BasinBox.SelectedItem is string b && BasinFolders.TryGetValue(b, out var folder))
            DirBox.Text = folder;
    }

    private void RefreshBasinList()
    {
        if (!Directory.Exists("basins")) return;
        BasinBox.ItemsSource = Directory.GetDirectories("basins").Select(Path.GetFileName).ToList();
    }

    private BasinConfiguration GetOrBuildBasin()
    {
        string id = BasinBox.Text.Trim().ToLowerInvariant().Replace(' ', '_');
        string path = Path.Combine("basins", id, "basin.json");
        if (File.Exists(path)) return BasinConfiguration.LoadFromFile(path);
        var built = LegacyBasinBuilder.BuildFromFolder(DirBox.Text, id);
        built.SaveToFile(path);
        RefreshBasinList();
        return built;
    }

    private ReconciliationMode SelectedMode =>
        Enum.Parse<ReconciliationMode>(((System.Windows.Controls.ComboBoxItem)ModeBox.SelectedItem).Content.ToString()!);

    private SolverMode SelectedSolver =>
        Enum.Parse<SolverMode>(((System.Windows.Controls.ComboBoxItem)SolverBox.SelectedItem).Content.ToString()!);

        private RiverNetwork? TryLoadGisNetwork(string basinId)
    {
        if (UseGisCheck.IsChecked != true) return null;
        string gisDir = Path.Combine("basins", "gis_export");
        var net = RiverNetwork.LoadFromGisCsvs(gisDir, basinId);
        if (net is null)
            throw new FileNotFoundException($"GIS network CSVs not found for '{basinId}' in '{Path.GetFullPath(gisDir)}'. Export from ArcGIS Pro Tool #1 first.");
        return net;
    }

    private void OnBuildModelClick(object sender, RoutedEventArgs e)
    {
        string id = BasinBox.Text.Trim().ToLowerInvariant().Replace(' ', '_');
        if (string.IsNullOrWhiteSpace(id)) id = Path.GetFileName(DirBox.Text.TrimEnd('\\', '/')).ToLowerInvariant();
        BasinBox.Text = id;
        var built = LegacyBasinBuilder.BuildFromFolder(DirBox.Text, id);
        string outPath = Path.Combine("basins", id, "basin.json");
        built.SaveToFile(outPath);
        RefreshBasinList();
        SummaryText.Text = $"Built '{id}' ({built.Reaches.Count} reaches, {built.Reservoirs.Count} reservoirs, {built.Spaceholders.Count} spaceholders) -> {outPath}";
        ResultsGrid.ItemsSource = built.Spaceholders.Select(s => new { s.StationId, s.Name, s.ReachIndex, TotalSpaceAF = s.TierCapacitiesAf.Values.Sum() }).ToList();
    }

    private void OnRunClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(YearBox.Text, out int yr)) { MessageBox.Show("Enter a valid year."); return; }
        var basin = GetOrBuildBasin();
        RiverNetwork? net; try { net = TryLoadGisNetwork(basin.BasinId); } catch (Exception ex) { MessageBox.Show(ex.Message); return; }
        var wrChanges = (!string.IsNullOrWhiteSpace(WrChangesBox.Text) && File.Exists(WrChangesBox.Text)) ? WaterRightChangeEngine.LoadFromFile(WrChangesBox.Text) : null;
        var stChanges = (!string.IsNullOrWhiteSpace(StorageChangesBox.Text) && File.Exists(StorageChangesBox.Text)) ? StorageHistoryTracker.LoadFromFile(StorageChangesBox.Text) : null;
        var res = UnifiedAccountingEngine.RunYear(basin, DirBox.Text, yr, SelectedMode, 5, UseLagsCheck.IsChecked == true, SlidingScaleConfig.BoiseDefault(SlidingScaleCheck.IsChecked == true), network: net, waterRightChanges: wrChanges, storageChanges: stChanges, solverMode: SelectedSolver);
        if (res is null) { SummaryText.Text = $"No data found for {yr} in {DirBox.Text}."; return; }
        _lastSummaries = new List<YearlyRunSummary> { res };
        double totSpillAf = Math.Round(res.TotalPassThroughAf, 1);
        double totFloodAf = Math.Round(res.Ledger.Sum(x => x.FloodReleaseAf), 1);
        string routeTag = net is not null ? $"GIS Network ({net.Nodes.Count} nodes, {net.Edges.Count} edges)" : "Legacy Fortran Reaches";
        SummaryText.Text = $"[{basin.BasinId}] {yr} | Routing: {routeTag} | {SelectedMode}/{SelectedSolver} | Peak: {res.DayOfAllocationPeak} ({res.PeakPhysStorageAf:N1} AF) | Spill: {totSpillAf:N1} AF | Flood Rel: {totFloodAf:N1} AF | End: {res.EndingPhysStorageAf:N1} AF";
        var rows = res.EndingUserBalances.OrderByDescending(kv => kv.Value).Select(kv => new
        {
            Spaceholder = kv.Key,
            EndingCarryoverAF = kv.Value,
            BasinSpillAF = totSpillAf,
            BasinFloodReleaseAF = totFloodAf
        }).ToList();
        ResultsGrid.ItemsSource = rows;
        _defaultCsvName = $"{basin.BasinId}_{yr}_carryover.csv";
        _csvLines = new List<string> { "Spaceholder,EndingCarryoverAF,BasinSpillAF,BasinFloodReleaseAF" };
        _csvLines.AddRange(rows.Select(r => $"{r.Spaceholder},{r.EndingCarryoverAF:F1},{r.BasinSpillAF:F1},{r.BasinFloodReleaseAF:F1}"));
    }

    private void OnBrowseWrChangesClick(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Filter = "JSON Files (*.json)|*.json" }; if (dlg.ShowDialog() == true) WrChangesBox.Text = dlg.FileName; }
    private void OnBrowseStorageChangesClick(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Filter = "JSON Files (*.json)|*.json" }; if (dlg.ShowDialog() == true) StorageChangesBox.Text = dlg.FileName; }
    private void OnBatchClick(object sender, RoutedEventArgs e)
    {
        var basin = GetOrBuildBasin();
        var mode = SelectedMode;
        _lastSummaries = new List<YearlyRunSummary>();
        var batchRows = new List<object>();
        var userCols = basin.Spaceholders.Select(u => u.Name).ToList();
        RiverNetwork? net; try { net = TryLoadGisNetwork(basin.BasinId); } catch (Exception ex) { MessageBox.Show(ex.Message); return; }
        _csvLines = new List<string> { "Year,Days,PeakDate,PeakStorageAF,SpillAF,FloodReleaseAF,EndStorageAF," + string.Join(",", userCols) };
        bool isContinuous = ContinuousCheck.IsChecked == true;
        Dictionary<(int StationId, int Tier), double>? carryForward = null; List<WaterRight>? continuousRights = null; List<SpaceholderAccount>? continuousAccounts = null; var wrChanges = (!string.IsNullOrWhiteSpace(WrChangesBox.Text) && File.Exists(WrChangesBox.Text)) ? WaterRightChangeEngine.LoadFromFile(WrChangesBox.Text) : null; var stChanges = (!string.IsNullOrWhiteSpace(StorageChangesBox.Text) && File.Exists(StorageChangesBox.Text)) ? StorageHistoryTracker.LoadFromFile(StorageChangesBox.Text) : null;
        for (int yr = 1986; yr <= 2025; yr++)
        {
            var res = UnifiedAccountingEngine.RunYear(basin, DirBox.Text, yr, mode, 5, UseLagsCheck.IsChecked == true, SlidingScaleConfig.BoiseDefault(SlidingScaleCheck.IsChecked == true), network: net, carryForwardFromPreviousYear: isContinuous ? carryForward : null, waterRightChanges: wrChanges, carryForwardRights: isContinuous ? continuousRights : null, endingRightsOut: isContinuous ? (continuousRights ??= new List<WaterRight>()) : null, storageChanges: stChanges, carryForwardAccounts: isContinuous ? continuousAccounts : null, endingAccountsOut: isContinuous ? (continuousAccounts ??= new List<SpaceholderAccount>()) : null, solverMode: SelectedSolver);
            if (res is null) continue;
            if (isContinuous) carryForward = UnifiedAccountingEngine.ExtractCarryoverMap(res);
            _lastSummaries.Add(res);
            double spillAf = Math.Round(res.TotalPassThroughAf, 1);
            double floodAf = Math.Round(res.Ledger.Sum(x => x.FloodReleaseAf), 1);
            batchRows.Add(new { res.Year, res.DaysSimulated, PeakDate = res.DayOfAllocationPeak.ToString(), PeakAF = res.PeakPhysStorageAf, SpillAF = spillAf, FloodReleaseAF = floodAf, Oct31EndAF = res.EndingPhysStorageAf });
            var vals = userCols.Select(u => res.EndingUserBalances.GetValueOrDefault(u, 0.0).ToString("F1"));
            _csvLines.Add($"{res.Year},{res.DaysSimulated},{res.DayOfAllocationPeak},{res.PeakPhysStorageAf:F1},{spillAf:F1},{floodAf:F1},{res.EndingPhysStorageAf:F1}," + string.Join(",", vals));
        }
        string batchRouteTag = net is not null ? $"GIS Network ({net.Nodes.Count} nodes, {net.Edges.Count} edges)" : "Legacy Fortran Reaches";
        SummaryText.Text = $"[{basin.BasinId}] Batch Complete | Routing: {batchRouteTag} | {mode}/{SelectedSolver}: {batchRows.Count} years simulated.";
        ResultsGrid.ItemsSource = batchRows;
        _defaultCsvName = $"{basin.BasinId}_batch_{mode}.csv";
    }

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (_csvLines.Count <= 1) { MessageBox.Show("Run or load data first."); return; }
        var dlg = new SaveFileDialog { FileName = _defaultCsvName, Filter = "CSV Files (*.csv)|*.csv" };
        if (dlg.ShowDialog() == true) { File.WriteAllLines(dlg.FileName, _csvLines); SummaryText.Text = $"Exported to {dlg.FileName}"; }
    }

    private void OnExportStoreRptClick(object sender, RoutedEventArgs e)
    {
        if (_lastSummaries.Count == 0) { MessageBox.Show("Run a year or batch first."); return; }
        var basin = GetOrBuildBasin();
        var dlg = new SaveFileDialog { FileName = $"{basin.BasinId}_STORE.RPT", Filter = "Report Files (*.RPT;*.txt)|*.RPT;*.txt|All Files (*.*)|*.*" };
        if (dlg.ShowDialog() == true)
        {
            LegacyStoreReportWriter.WriteStoreReport(basin, _lastSummaries, dlg.FileName);
            SummaryText.Text = $"Exported Legacy Storage Report -> {dlg.FileName}";
        }
    }

    private void OnExportWraRptClick(object sender, RoutedEventArgs e)
    {
        if (_lastSummaries.Count == 0) { MessageBox.Show("Run a year or batch first."); return; }
        var basin = GetOrBuildBasin();
        var dlg = new SaveFileDialog { FileName = $"{basin.BasinId}_WRA.RPT", Filter = "Report Files (*.RPT;*.txt)|*.RPT;*.txt|All Files (*.*)|*.*" };
        if (dlg.ShowDialog() == true)
        {
            LegacyWraReportWriter.WriteWraReport(basin, _lastSummaries, dlg.FileName, 7);
            SummaryText.Text = $"Exported Legacy Water Right Accounting Report -> {dlg.FileName}";
        }
    }

    private void OnSaveSqlClick(object sender, RoutedEventArgs e)
    {
        if (_lastSummaries.Count == 0) { MessageBox.Show("Run a year or batch first."); return; }
        try { SqlRepository.EnsureSchema(SqlBox.Text); foreach (var s in _lastSummaries) SqlRepository.SaveRun(SqlBox.Text, s, SelectedMode); SummaryText.Text = $"Saved {_lastSummaries.Count} run(s) to SQL Server!"; }
        catch (Exception ex) { MessageBox.Show($"SQL Error: {ex.Message}"); }
    }

    private void OnLoadSqlClick(object sender, RoutedEventArgs e)
    {
        try
        {
            int? yrFilter = int.TryParse(YearBox.Text, out int y) ? y : null;
            var rows = SqlRepository.QueryLatestRuns(SqlBox.Text, SelectedMode.ToString(), yrFilter);
            ResultsGrid.ItemsSource = rows;
            SummaryText.Text = $"Loaded {rows.Count} records from SQL Server.";
        }
        catch (Exception ex) { MessageBox.Show($"SQL Error: {ex.Message}"); }
    }

    private void OnCalibrateLagsClick(object sender, RoutedEventArgs e)
    {
        var basin = GetOrBuildBasin();
        var diags = TravelLagCalibrator.CalibrateFromArchive(basin, DirBox.Text, 7, true);
        basin.SaveToFile(Path.Combine("basins", basin.BasinId, "basin.json"));
        int lagged = diags.Count(d => d.OptimalLagDays > 0);
        SummaryText.Text = $"[{basin.BasinId}] Calibrated travel lags across {diags.Count} reaches ({lagged} reaches with >0 day lag). Saved to basin.json.";
        ResultsGrid.ItemsSource = diags;
    }

        private void ExportGraphMl_Click(object sender, RoutedEventArgs e)
    {
        string id = BasinBox.Text.Trim().ToLowerInvariant().Replace(' ', '_');
        if (string.IsNullOrWhiteSpace(id)) { SummaryText.Text = "Select or enter a Basin ID first."; return; }

        bool useGis = UseGisCheck.IsChecked == true;
        RiverNetwork? net;
        string sourceLabel;
        string defaultName;

        if (useGis)
        {
            net = RiverNetwork.LoadFromGisCsvs(Path.Combine("basins", "gis_export"), id);
            if (net is null) { SummaryText.Text = $"Missing GIS CSVs for '{id}' in basins\\gis_export."; return; }
            sourceLabel = "ArcGIS GIS Network";
            defaultName = $"{id}_gis_network.graphml";
        }
        else
        {
            var cfg = GetOrBuildBasin();
            net = RiverNetwork.FromBasinConfiguration(cfg);
            IdwrDbfVerifier.AttachUtmCoordinatesToNetwork(net, @"D:\Data\wrpod\wrpod.dbf", Path.Combine("basins", id, "unified_rights.json"));
            sourceLabel = "Fortran Reach Order";
            defaultName = $"{id}_fortran_order.graphml";
        }

        var dlg = new SaveFileDialog { FileName = defaultName, Filter = "GraphML Files (*.graphml)|*.graphml" };
        if (dlg.ShowDialog() == true)
        {
            net.ExportToGraphMl(dlg.FileName);
            SummaryText.Text = $"[{id}] Exported {sourceLabel} ({net.Nodes.Count} nodes, {net.Edges.Count} edges) -> {dlg.FileName}";
        }
    }

    private void OnForensicAuditClick(object sender, RoutedEventArgs e)
    {
        ForensicAuditLauncher.OpenAuditReport();
        SummaryText.Text = "Opened Forensic Audit report via ForensicAuditLauncher.";
    }
}





