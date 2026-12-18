using Microsoft.VisualBasic.FileIO;

namespace Idwr.WaterAccounting.Core;

/// <summary>Dated, documented right changes (rights ledger) applied to the legacy rights of a year in network mode.</summary>
public static class RightsLedger
{
    public sealed record Event(DateOnly EffectiveDate, int Station, DateOnly Priority, double RateAfter, int ToStation, string Rights, string Change = "", double RateBefore = 0.0, DateOnly? PriorityAfter = null);

    public static List<Event> Load(string path)
    {
        var list = new List<Event>();
        if (!File.Exists(path)) return list;
        using var p = new TextFieldParser(path) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
        p.SetDelimiters(",");
        var head = p.ReadFields() ?? Array.Empty<string>();
        int Col(string n) => Array.FindIndex(head, h => h.Equals(n, StringComparison.OrdinalIgnoreCase));
        int cD = Col("EffectiveDate"), cS = Col("Station"), cP = Col("Priority"), cR = Col("RateAfter"), cT = Col("ToStation"), cW = Col("WaterRights"), cC = Col("Change"), cRB = Col("RateBefore"), cPA = Col("PriorityAfter");
        while (!p.EndOfData)
        {
            var f = p.ReadFields();
            if (f is null || cD < 0 || cS < 0 || cP < 0 || cR < 0) continue;
            if (!DateOnly.TryParse(f[cD], out var d) || !int.TryParse(f[cS], out int st) || !DateOnly.TryParse(f[cP], out var pr) || !double.TryParse(f[cR], out double rate)) continue;
            int to = cT >= 0 && cT < f.Length && int.TryParse(f[cT], out int t) ? t : st;
            double rb = cRB >= 0 && cRB < f.Length && double.TryParse(f[cRB], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double rbv) ? rbv : 0.0;
            DateOnly? pa = cPA >= 0 && cPA < f.Length && DateOnly.TryParse(f[cPA], out var pav) ? pav : null;
            if (cC >= 0 && cC < f.Length && f[cC].Trim().EndsWith("-off", StringComparison.OrdinalIgnoreCase)) continue;   // kept on file, not applied
            list.Add(new Event(d, st, pr, rate, to, cW >= 0 && cW < f.Length ? f[cW] : "", cC >= 0 && cC < f.Length ? f[cC].Trim() : "", rb, pa));
        }
        return list;
    }

    public static List<WaterRight> ApplyDocumentedEvents(BasinConfiguration basin, List<WaterRight> rights, int waterYear)
    {
        string path = Path.IsPathRooted(basin.RightsLedgerEvents!) ? basin.RightsLedgerEvents! : Path.Combine(basin.BasinDirectory ?? Path.Combine("basins", basin.BasinId), basin.RightsLedgerEvents!);
        if (!File.Exists(path)) { Console.WriteLine($"  rights ledger: {path} not found; no documented events applied"); return rights; }
        int m = basin.AccountingYearStartMonth;
        var yearStart = new DateOnly(m > 1 ? waterYear - 1 : waterYear, m, 1);
        // the latest applicable event per station and priority
        var all = Load(path).Where(e => e.EffectiveDate <= yearStart).ToList();
        // with the IDWR rights table, events fix legacy lines only: an event at a diversion the table covers is superseded by the IDWR record
        if (!string.IsNullOrWhiteSpace(basin.IdwrRightsTable) && IdwrRightsTable.CoveredStations.Count > 0)
        {
            foreach (var e in all.Where(e => IdwrRightsTable.CoveredStations.Contains(e.Station)))
                Console.WriteLine($"  rights ledger: {e.Station} {e.Priority:yyyy-MM-dd} event superseded by the IDWR rights table");
            all = all.Where(e => !IdwrRightsTable.CoveredStations.Contains(e.Station)).ToList();
        }
        var outList = new List<WaterRight>(rights);
        // splits: RateAfter cfs of the lines filed at Station/Priority belongs to another owner's diversion (ToStation); the lines are reduced
        // pro rata and the moved part is filed at ToStation (e.g. Burley ID's rights inside Minidoka North's lines)
        foreach (var ev in all.Where(e => e.Change.Equals("split", StringComparison.OrdinalIgnoreCase)))
        {
            var grp = outList.Where(w => !w.IsStorageRight && w.OwnerName == $"STN_{ev.Station}" && w.PriorityDate == ev.Priority).ToList();
            double sum = grp.Sum(w => w.MaxRateCfs);
            if (grp.Count == 0 || sum <= 0.0 || ev.RateAfter > sum + 1e-6) { Console.WriteLine($"  rights ledger: split of {ev.RateAfter} cfs at {ev.Station} {ev.Priority:yyyy-MM-dd} not possible (lines {sum:0.###} cfs)"); continue; }
            double k = ev.RateAfter / sum;
            foreach (var w in grp)
            {
                int i = outList.IndexOf(w);
                outList[i] = w with { MaxRateCfs = w.MaxRateCfs * (1.0 - k), MaxVolumeAf = w.MaxVolumeAf * (1.0 - k) };
                outList.Add(w with { RightId = $"{w.RightId}_TO_{ev.ToStation}", OwnerName = $"STN_{ev.ToStation}", MaxRateCfs = w.MaxRateCfs * k, MaxVolumeAf = w.MaxVolumeAf * k,
                    ReachIndex = basin.StationToReach.GetValueOrDefault(ev.ToStation, w.ReachIndex), OfficialWaterRightNumbers = string.IsNullOrWhiteSpace(ev.Rights) ? w.OfficialWaterRightNumbers : ev.Rights });
            }
            Console.WriteLine($"  rights ledger: {ev.Station} {ev.Priority:yyyy-MM-dd} {sum:0.###} cfs: {ev.RateAfter:0.###} cfs to {ev.ToStation} ({ev.Rights}), {sum - ev.RateAfter:0.###} stays");
        }
        // priority events: the line(s) at Station/Priority with rate RateBefore take PriorityAfter (e.g. the Fort Hall Tribal 390 cfs at 13060500,
        // 1891-12-14 in the legacy file, decreed 1867-06-14 as 1-10223)
        foreach (var ev in all.Where(e => e.Change.Equals("priority", StringComparison.OrdinalIgnoreCase) && e.PriorityAfter is not null))
        {
            var grp = outList.Where(w => !w.IsStorageRight && w.OwnerName == $"STN_{ev.Station}" && w.PriorityDate == ev.Priority && (ev.RateBefore <= 0.0 || Math.Abs(w.MaxRateCfs - ev.RateBefore) < 0.01)).ToList();
            foreach (var w in grp) outList[outList.IndexOf(w)] = w with { PriorityDate = ev.PriorityAfter!.Value, OfficialWaterRightNumbers = string.IsNullOrWhiteSpace(ev.Rights) ? w.OfficialWaterRightNumbers : ev.Rights };
            Console.WriteLine($"  rights ledger: {ev.Station} {ev.Priority:yyyy-MM-dd} {ev.RateBefore:0.###} cfs ({grp.Count} line(s)) -> priority {ev.PriorityAfter:yyyy-MM-dd}, {ev.Rights}");
        }
        all = all.Where(e => !e.Change.Equals("priority", StringComparison.OrdinalIgnoreCase)).ToList();
        var events = all.Where(e => !e.Change.Equals("split", StringComparison.OrdinalIgnoreCase)).GroupBy(e => (e.Station, e.Priority)).Select(g => g.OrderBy(e => e.EffectiveDate).Last()).ToList();
        foreach (var ev in events)
        {
            var grp = outList.Where(w => !w.IsStorageRight && w.OwnerName == $"STN_{ev.Station}" && w.PriorityDate == ev.Priority).ToList();
            double sum = grp.Sum(w => w.MaxRateCfs);
            if (grp.Count == 0 || sum <= 0.0)
            {
                // the right exists but this year's legacy file does not carry it: add it, taking the season and type from another
                // natural-flow line at the diversion (or at any diversion if this one has none in this year's file)
                int? lead = basin.CombinedGroups.FirstOrDefault(m => m.StationId == ev.ToStation) is { } gm ? basin.CombinedGroups.FirstOrDefault(m => m.GroupNum == gm.GroupNum && m.Member == "A")?.StationId : null;
                var tpl = outList.FirstOrDefault(w => !w.IsStorageRight && w.OwnerName == $"STN_{ev.ToStation}")
                          ?? (lead is int ld ? outList.FirstOrDefault(w => !w.IsStorageRight && !w.IsInstreamFlowRight && w.OwnerName == $"STN_{ld}") : null)
                          ?? outList.FirstOrDefault(w => !w.IsStorageRight && w.OwnerName.StartsWith("STN_") && w.RightTypeCode >= 0);
                if (tpl is null || ev.RateAfter <= 0.0) { Console.WriteLine($"  rights ledger: no legacy right at {ev.Station} {ev.Priority:yyyy-MM-dd} for the {ev.EffectiveDate:yyyy-MM-dd} event"); continue; }
                outList.Add(tpl with { RightId = $"LEDGER_{ev.ToStation}_{ev.Priority:yyyyMMdd}", OwnerName = $"STN_{ev.ToStation}", PriorityDate = ev.Priority,
                    MaxRateCfs = ev.RateAfter, MaxVolumeAf = 0.0, SeasonalVolumeLimitAf = double.PositiveInfinity,
                    ReachIndex = basin.StationToReach.GetValueOrDefault(ev.ToStation, tpl.ReachIndex), OfficialWaterRightNumbers = ev.Rights });
                Console.WriteLine($"  rights ledger: {ev.ToStation} {ev.Priority:yyyy-MM-dd} not in this year's file: added {ev.RateAfter:0.###} cfs, event {ev.EffectiveDate:yyyy-MM-dd} {ev.Rights}");
                continue;
            }
            double k = ev.RateAfter / sum;
            Console.WriteLine($"  rights ledger: {ev.Station} {ev.Priority:yyyy-MM-dd} {sum:0.###} -> {ev.RateAfter:0.###} cfs ({grp.Count} legacy line(s)){(ev.ToStation != ev.Station ? $" moved to {ev.ToStation}" : "")}, event {ev.EffectiveDate:yyyy-MM-dd} {ev.Rights}");
            foreach (var w in grp)
                outList[outList.IndexOf(w)] = w with { MaxRateCfs = w.MaxRateCfs * k, OwnerName = $"STN_{ev.ToStation}",
                    ReachIndex = basin.StationToReach.GetValueOrDefault(ev.ToStation, w.ReachIndex),
                    OfficialWaterRightNumbers = string.IsNullOrWhiteSpace(ev.Rights) ? w.OfficialWaterRightNumbers : ev.Rights };
        }
        return outList;
    }
}
