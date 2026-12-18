using Microsoft.VisualBasic.FileIO;

namespace Idwr.WaterAccounting.Core;

/// <summary>Natural-flow rights from the IDWR record (scripts/build_idwr_model_rights.py), network mode. At every diversion the table
/// covers, the legacy RTS natural-flow lines are replaced by the IDWR rights at their legal POD (priority, rate, season from the report).
/// Diversions the table does not cover keep their legacy lines; storage and instream rights are not touched.</summary>
public static class IdwrRightsTable
{
    [ThreadStatic] private static HashSet<int>? _covered;
    public static HashSet<int> CoveredStations { get => _covered ??= new(); private set => _covered = value; }
    public static void Reset() => CoveredStations = new();

    public static List<WaterRight> Apply(BasinConfiguration basin, List<WaterRight> rights)
    {
        string path = Path.IsPathRooted(basin.IdwrRightsTable!) ? basin.IdwrRightsTable! : Path.Combine(basin.BasinDirectory ?? Path.Combine("basins", basin.BasinId), basin.IdwrRightsTable!);
        if (!File.Exists(path)) { Console.WriteLine($"  IDWR rights: {path} not found; legacy rights used"); CoveredStations = new(); return rights; }
        var add = new List<WaterRight>();
        using (var p = new TextFieldParser(path) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true })
        {
            p.SetDelimiters(",");
            var head = p.ReadFields() ?? Array.Empty<string>();
            int Col(string n) => Array.FindIndex(head, h => h.Equals(n, StringComparison.OrdinalIgnoreCase));
            int cT = Col("RightType"), cEP = Col("EffectivePriority");
            int cS = Col("Station"), cP = Col("Priority"), cR = Col("RateCfs"), cB = Col("SeasonStartDoy"), cE = Col("SeasonEndDoy"), cW = Col("WaterRight");
            int n = 0;
            while (!p.EndOfData)
            {
                var f = p.ReadFields();
                if (f is null || !int.TryParse(f[cS], out int st) || !DateOnly.TryParse(f[cP], out var pr) || !double.TryParse(f[cR], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double q) || q <= 0.0) continue;
                int b = int.TryParse(f[cB], out int bb) ? bb : 1, e = int.TryParse(f[cE], out int ee) ? ee : 366;
                string Md(int d) => new DateOnly(2001, 1, 1).AddDays(Math.Clamp(d, 1, 365) - 1).ToString("MM-dd");
                // power: a non-consumptive call at the plant (instream type); a subordinated right allocates at its EffectivePriority, behind later rights
                bool power = cT >= 0 && cT < f.Length && f[cT].Equals("Power", StringComparison.OrdinalIgnoreCase);
                if (cEP >= 0 && cEP < f.Length && DateOnly.TryParse(f[cEP], out var ep)) pr = ep;
                add.Add(new WaterRight($"IDWR_{f[cW]}_{++n}", $"STN_{st}", pr, basin.StationToReach.GetValueOrDefault(st, 0), q, 0.0, false, false, Md(b), Md(e),
                    OfficialWaterRightNumbers: f[cW], SeasonStartDoy: b, SeasonEndDoy: e, RightTypeCode: power ? -1 : 0));
            }
        }
        var covered = add.Where(w => !w.IsInstreamFlowRight).Select(w => int.Parse(w.OwnerName[4..])).ToHashSet();
        var coveredPower = add.Where(w => w.IsInstreamFlowRight).Select(w => int.Parse(w.OwnerName[4..])).ToHashSet();
        // diversion rights replace the legacy flow lines at their diversion; power rights replace the legacy power (instream-type) lines at their plant
        bool IsLegacyFlow(WaterRight w) => !w.IsStorageRight && w.OwnerName.StartsWith("STN_") && int.TryParse(w.OwnerName[4..], out int s)
                                            && (w.IsInstreamFlowRight ? coveredPower.Contains(s) : covered.Contains(s));
        var replaced = rights.Where(IsLegacyFlow).ToList();
        var kept = rights.Where(w => !w.IsStorageRight && !w.IsInstreamFlowRight && w.OwnerName.StartsWith("STN_") && !IsLegacyFlow(w)).ToList();
        covered.UnionWith(coveredPower);
        var outList = rights.Where(w => !IsLegacyFlow(w)).Concat(add).ToList();
        CoveredStations = covered;
        Console.WriteLine($"  IDWR rights: {add.Count} rows at {covered.Count} diversions replace {replaced.Count} legacy lines; " +
                          $"{kept.Select(w => w.OwnerName).Distinct().Count()} diversions without IDWR rights keep {kept.Count} legacy lines");
        return outList;
    }
}
