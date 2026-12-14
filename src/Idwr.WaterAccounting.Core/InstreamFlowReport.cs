using System.Globalization;
using System.Text;

namespace Idwr.WaterAccounting.Core;

/// <summary>One day of one instream-flow or power station: the target (rate of its rights in effect), the actual flow at its point (the
/// downstream gage of its reach), the natural flow credited to it in priority, and stored water released for it (measured instream
/// releases such as the Boise fish flows). <see cref="Enforced"/> is false for a right that holds back no natural flow (an unmeasured
/// right outside <see cref="BasinConfiguration.UnmeasuredInstreamRightsKeptAt"/>); its target is still reported.</summary>
public record InstreamDay(DateOnly Date, int Station, double TargetCfs, bool Enforced, double ActualCfs, double NaturalCfs, double StorageReleasedCfs)
{
    const double Tol = 0.5;
    public bool Met => TargetCfs > 0 && ActualCfs + Tol >= TargetCfs;
    /// <summary>Met by natural flow in priority alone.</summary>
    public bool MetByNatural => Met && NaturalCfs + Tol >= TargetCfs;
    /// <summary>Met, but natural flow in priority fell short and nothing was released for it: stored water passing to other users met it.</summary>
    public bool MetByOperations => Met && !MetByNatural && StorageReleasedCfs <= Tol;
    public bool MetWithRelease => Met && !MetByNatural && StorageReleasedCfs > Tol;
}

public static class InstreamFlowReport
{
    const double CfsToAf = LegacyFortranParser.CfsToAf;

    /// <summary>Stations that carry instream/power rights or measured instream releases, with each station's reach for its actual flow.</summary>
    public static Dictionary<int, int> Stations(IEnumerable<WaterRight> rights, BasinConfiguration basin)
    {
        var map = new Dictionary<int, int>();
        foreach (var wr in rights.Where(r => r.IsInstreamFlowRight))
        {
            int stn = WaterRightAllocator.ParseStationFromOwner(wr.OwnerName);
            if (stn > 0 && !map.ContainsKey(stn)) map[stn] = basin.StationToReach.GetValueOrDefault(stn, wr.ReachIndex);
        }
        foreach (int stn in basin.MeasuredInstreamStationSet)
            if (!map.ContainsKey(stn) && basin.StationToReach.TryGetValue(stn, out int r)) map[stn] = r;
        return map;
    }

    /// <summary>The day's rows (cfs).</summary>
    public static IEnumerable<InstreamDay> Day(DateOnly d, Dictionary<int, int> stations, IEnumerable<WaterRight> rights, BasinConfiguration basin,
        IReadOnlyList<DailyReachObservation> obs, NaturalFlowAllocationResult nf)
    {
        var measured = basin.MeasuredInstreamStationSet;
        foreach (var (stn, reach) in stations)
        {
            double target = rights.Where(r => r.IsInstreamFlowRight && r.IsActiveOnDate(d) && WaterRightAllocator.ParseStationFromOwner(r.OwnerName) == stn).Sum(r => r.MaxRateCfs);
            bool isMeasured = measured.Contains(stn);
            bool enforced = isMeasured || basin.UnmeasuredInstreamRightsKeptAt is not { } kept || kept.Contains(stn);
            double actual = obs.Where(o => o.ReachIndex == reach).Sum(o => o.DownstreamGageAf) / CfsToAf;
            double natural = (nf.InstreamFlowSatisfiedAf?.GetValueOrDefault(stn) ?? 0.0) / CfsToAf;
            double released = isMeasured ? obs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"INSTREAM_{stn}").Sum(kv => kv.Value) / CfsToAf : 0.0;
            if (target <= 0 && released <= 0) continue;
            yield return new InstreamDay(d, stn, target, enforced, actual, natural, released);
        }
    }

    public static string WriteCsv(string path, IEnumerable<InstreamDay> rows, IReadOnlyDictionary<int, string>? names = null)
    {
        var sb = new StringBuilder("Date,Station,Name,Enforced,TargetCfs,ActualCfs,NaturalCfs,StorageReleasedCfs,Met,MetBy\n");
        foreach (var x in rows.OrderBy(x => x.Station).ThenBy(x => x.Date))
            sb.Append(CultureInfo.InvariantCulture, $"{x.Date:yyyy-MM-dd},{x.Station},\"{names?.GetValueOrDefault(x.Station) ?? ""}\",{(x.Enforced ? 1 : 0)},{x.TargetCfs:F1},{x.ActualCfs:F1},{x.NaturalCfs:F1},{x.StorageReleasedCfs:F1},{(x.Met ? 1 : 0)},{(x.MetByNatural ? "natural" : x.MetWithRelease ? "release" : x.MetByOperations ? "operations" : x.Met ? "" : "missed")}\n");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    public static void PrintSummary(IReadOnlyCollection<InstreamDay> rows, IReadOnlyDictionary<int, string>? names = null)
    {
        if (rows.Count == 0) return;
        Console.WriteLine($"\n  INSTREAM FLOWS {rows.Min(x => x.Date):yyyy-MM-dd} to {rows.Max(x => x.Date):yyyy-MM-dd}: days with a target, met by natural flow in priority,");
        Console.WriteLine("  by operations with no release for it, or with a release; natural flow credited and stored water released in AF:");
        Console.WriteLine($"    {"stn",-9}{"name",-22}{"enforced",-9}{"days",6}{"met",6}{"natural",9}{"oper.",7}{"release",9}{"missed",8}{"naturalAF",11}{"releaseAF",11}");
        foreach (var g in rows.GroupBy(x => x.Station).OrderBy(g => g.Key))
        {
            var t = g.Where(x => x.TargetCfs > 0).ToList();
            Console.WriteLine($"    {g.Key,-9}{(names?.GetValueOrDefault(g.Key) ?? ""),-22}{(g.Any(x => x.Enforced) ? "yes" : "no"),-9}{t.Count,6}{t.Count(x => x.Met),6}{t.Count(x => x.MetByNatural),9}{t.Count(x => x.MetByOperations),7}{t.Count(x => x.MetWithRelease),9}{t.Count(x => !x.Met),8}{g.Sum(x => x.NaturalCfs) * CfsToAf,11:N0}{g.Sum(x => x.StorageReleasedCfs) * CfsToAf,11:N0}");
        }
    }
}
