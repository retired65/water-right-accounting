using System.IO;
using System.Windows;
using Microsoft.Win32;
using Idwr.WaterAccounting.Core;

namespace Idwr.WaterAccounting.Desktop;

public partial class MainWindow : Window
{
    private List<string> _csvLines = new();
    private string _defaultCsvName = "basin_accounting.csv";
    private List<YearlyRunSummary> _lastSummaries = new();

    public MainWindow() { InitializeComponent(); RefreshBasinList(); }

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
        var wrChanges = (!string.IsNullOrWhiteSpace(WrChangesBox.Text) && File.Exists(WrChangesBox.Text)) ? WaterRightChangeEngine.LoadFromFile(WrChangesBox.Text) : null; var stChanges = (!string.IsNullOrWhiteSpace(StorageChangesBox.Text) && File.Exists(StorageChangesBox.Text)) ? StorageHistoryTracker.LoadFromFile(StorageChangesBox.Text) : null; var res = UnifiedAccountingEngine.RunYear(basin, DirBox.Text, yr, SelectedMode, 5, UseLagsCheck.IsChecked == true, SlidingScaleConfig.BoiseDefault(SlidingScaleCheck.IsChecked == true), waterRightChanges: wrChanges, storageChanges: stChanges);
        if (res is null) { SummaryText.Text = $"No data found for {yr} in {DirBox.Text}."; return; }
        _lastSummaries = new List<YearlyRunSummary> { res };
        SummaryText.Text = $"[{basin.BasinId}] {yr} ({SelectedMode}) | Peak: {res.DayOfAllocationPeak} ({res.PeakPhysStorageAf:N1} AF) | End: {res.EndingPhysStorageAf:N1} AF";
        var rows = res.EndingUserBalances.OrderByDescending(kv => kv.Value).Select(kv => new { Spaceholder = kv.Key, EndingCarryoverAF = kv.Value }).ToList();
        ResultsGrid.ItemsSource = rows;
        _defaultCsvName = $"{basin.BasinId}_{yr}_carryover.csv";
        _csvLines = new List<string> { "Spaceholder,EndingCarryoverAF" };
        _csvLines.AddRange(rows.Select(r => $"{r.Spaceholder},{r.EndingCarryoverAF:F1}"));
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
        _csvLines = new List<string> { "Year,Days,PeakDate,PeakStorageAF,EndStorageAF," + string.Join(",", userCols) };
        bool isContinuous = ContinuousCheck.IsChecked == true;
        Dictionary<(int StationId, int Tier), double>? carryForward = null; List<WaterRight>? continuousRights = null; List<SpaceholderAccount>? continuousAccounts = null; var wrChanges = (!string.IsNullOrWhiteSpace(WrChangesBox.Text) && File.Exists(WrChangesBox.Text)) ? WaterRightChangeEngine.LoadFromFile(WrChangesBox.Text) : null; var stChanges = (!string.IsNullOrWhiteSpace(StorageChangesBox.Text) && File.Exists(StorageChangesBox.Text)) ? StorageHistoryTracker.LoadFromFile(StorageChangesBox.Text) : null;
        for (int yr = 1986; yr <= 2025; yr++)
        {
            var res = UnifiedAccountingEngine.RunYear(basin, DirBox.Text, yr, mode, 5, UseLagsCheck.IsChecked == true, SlidingScaleConfig.BoiseDefault(SlidingScaleCheck.IsChecked == true), carryForwardFromPreviousYear: isContinuous ? carryForward : null, waterRightChanges: wrChanges, carryForwardRights: isContinuous ? continuousRights : null, endingRightsOut: isContinuous ? (continuousRights ??= new List<WaterRight>()) : null, storageChanges: stChanges, carryForwardAccounts: isContinuous ? continuousAccounts : null, endingAccountsOut: isContinuous ? (continuousAccounts ??= new List<SpaceholderAccount>()) : null);
            if (res is null) continue;
            if (isContinuous) carryForward = UnifiedAccountingEngine.ExtractCarryoverMap(res);
            _lastSummaries.Add(res);
            batchRows.Add(new { res.Year, res.DaysSimulated, PeakDate = res.DayOfAllocationPeak.ToString(), PeakAF = res.PeakPhysStorageAf, Oct31EndAF = res.EndingPhysStorageAf });
            var vals = userCols.Select(u => res.EndingUserBalances.GetValueOrDefault(u, 0.0).ToString("F1"));
            _csvLines.Add($"{res.Year},{res.DaysSimulated},{res.DayOfAllocationPeak},{res.PeakPhysStorageAf:F1},{res.EndingPhysStorageAf:F1}," + string.Join(",", vals));
        }
        SummaryText.Text = $"[{basin.BasinId}] Batch Complete ({mode}): {batchRows.Count} years simulated.";
        ResultsGrid.ItemsSource = batchRows;
        _defaultCsvName = $"{basin.BasinId}_batch_{mode}.csv";
    }

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (_csvLines.Count <= 1) { MessageBox.Show("Run or load data first."); return; }
        var dlg = new SaveFileDialog { FileName = _defaultCsvName, Filter = "CSV Files (*.csv)|*.csv" };
        if (dlg.ShowDialog() == true) { File.WriteAllLines(dlg.FileName, _csvLines); SummaryText.Text = $"Exported to {dlg.FileName}"; }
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
        string bJson = Path.Combine("basins", id, "basin.json");
        if (!File.Exists(bJson)) { SummaryText.Text = $"Missing {bJson}"; return; }
        var cfg = BasinConfiguration.LoadFromFile(bJson);
        var net = RiverNetwork.FromBasinConfiguration(cfg);
        var dlg = new SaveFileDialog { FileName = $"{id}_network.graphml", Filter = "GraphML Files (*.graphml)|*.graphml" };
        if (dlg.ShowDialog() == true)
        {
            IdwrDbfVerifier.AttachUtmCoordinatesToNetwork(net, @"D:\Data\wrpod\wrpod.dbf", Path.Combine("basins", id, "unified_rights.json"));
            net.ExportToGraphMl(dlg.FileName);
            SummaryText.Text = $"Exported {net.Nodes.Count} nodes & {net.Edges.Count} edges to {dlg.FileName}";
        }
    }

    private void OnForensicAuditClick(object sender, RoutedEventArgs e)
    {
        ForensicAuditLauncher.OpenAuditReport();
        SummaryText.Text = "Opened Forensic Audit report via ForensicAuditLauncher.";
    }
}
