using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public record ReachLagDiagnostic(
    int ReachIndex,
    string ReachName,
    int UpstreamGage,
    int DownstreamGage,
    int OptimalLagDays,
    int CumulativeLagToOutletDays,
    double PeakCorrelation,
    double ZeroLagCorrelation,
    int SamplePulseDays
);

public static partial class TravelLagCalibrator
{
    [GeneratedRegex(@"(\d{8})([FDWRX])(\d{7})(.*?)(?=\d{8}[FDWRX]\d{7}|$)", RegexOptions.Singleline)]
    private static partial Regex FlowScanRegex();

    public static List<ReachLagDiagnostic> CalibrateFromArchive(
        BasinConfiguration basin,
        string dataDir,
        int maxLagDays = 7,
        bool updateBasinInPlace = true)
    {
        var dailyFlows = new SortedDictionary<DateOnly, Dictionary<int, double>>();
        foreach (var (_, txt) in LegacyBasinBuilder.EnumerateLegacyFiles(dataDir, "hst").Take(8))
        {
            foreach (Match m in FlowScanRegex().Matches(txt))
            {
                char typ = char.ToUpperInvariant(m.Groups.Cast<Group>().ElementAt(2).Value.First());
                if (typ != 'F') continue;

                int stn = int.Parse(m.Groups.Cast<Group>().ElementAt(1).ValueSpan);
                var date = LegacyFortranParser.JulianToDate(int.Parse(m.Groups.Cast<Group>().ElementAt(3).ValueSpan));
                var nums = m.Groups.Cast<Group>().ElementAt(4).Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => double.TryParse(s, out var v) ? v : double.NaN).Where(v => !double.IsNaN(v)).ToList();
                double val = nums.FirstOrDefault();
                if (val <= 0.0 || val >= 900000.0) continue;

                if (!dailyFlows.TryGetValue(date, out var map)) dailyFlows.Add(date, map = new());
                map.Remove(stn);
                map.Add(stn, val);
            }
        }

        var orderedDates = dailyFlows.Keys.ToList();
        int outletGage = basin.Reaches.OrderBy(r => r.ReachIndex).LastOrDefault()?.DownstreamGageStn ?? 0;

        // 1. Compute reach-to-reach lag AND direct upstream-gage-to-outlet cumulative lag
        var rawDiags = new List<(ReachDefinition Reach, int ReachLag, int DirectOutletLag, double PeakR, double ZeroR, int Pulses)>();
        foreach (var reach in basin.Reaches.OrderBy(r => r.ReachIndex))
        {
            var (reachLag, peakR, zeroR, pulses) = EstimateLagBetweenGages(dailyFlows, orderedDates, reach.UpstreamGageStn, reach.DownstreamGageStn, maxLagDays);
            int outletLag = reachLag;
            if (outletGage > 0 && outletGage != reach.UpstreamGageStn)
            {
                var (oLag, oPeak, oZero, _) = EstimateLagBetweenGages(dailyFlows, orderedDates, reach.UpstreamGageStn, outletGage, maxLagDays + 3);
                if (oPeak >= 0.25 && (oPeak - oZero) >= 0.01) outletLag = oLag;
            }
            rawDiags.Add((reach, reachLag, outletLag, peakR, zeroR, pulses));
        }

        // 2. Enforce downstream-to-upstream monotonic cumulative transit time to outlet
        var cumByReach = new Dictionary<int, int>();
        int runningCum = 0;
        foreach (var item in rawDiags.OrderByDescending(x => x.Reach.ReachIndex))
        {
            runningCum = Math.Max(runningCum + item.ReachLag, item.DirectOutletLag);
            cumByReach.Add(item.Reach.ReachIndex, runningCum);
        }

        var diagnostics = new List<ReachLagDiagnostic>();
        var updatedReaches = new List<ReachDefinition>();
        foreach (var item in rawDiags.OrderBy(x => x.Reach.ReachIndex))
        {
            int cumLag = cumByReach.GetValueOrDefault(item.Reach.ReachIndex);
            diagnostics.Add(new ReachLagDiagnostic(
                item.Reach.ReachIndex, item.Reach.Name, item.Reach.UpstreamGageStn, item.Reach.DownstreamGageStn,
                item.ReachLag, cumLag, Math.Round(item.PeakR, 3), Math.Round(item.ZeroR, 3), item.Pulses));
            updatedReaches.Add(item.Reach with { LagDays = item.ReachLag });
        }

        if (updateBasinInPlace) basin.Reaches = updatedReaches;
        return diagnostics;
    }

    private static (int Lag, double PeakR, double ZeroR, int Pulses) EstimateLagBetweenGages(
        SortedDictionary<DateOnly, Dictionary<int, double>> dailyFlows,
        List<DateOnly> orderedDates,
        int upGage,
        int dnGage,
        int maxLag)
    {
        var dUp = new Dictionary<DateOnly, double>();
        var dDn = new Dictionary<DateOnly, double>();
        for (int i = 1; i < orderedDates.Count; i++)
        {
            var dPrev = orderedDates.ElementAt(i - 1);
            var dCurr = orderedDates.ElementAt(i);
            if (dCurr.DayNumber - dPrev.DayNumber != 1) continue;

            var fPrev = dailyFlows.GetValueOrDefault(dPrev)!;
            var fCurr = dailyFlows.GetValueOrDefault(dCurr)!;
            if (fPrev.ContainsKey(upGage) && fCurr.ContainsKey(upGage) && fPrev.ContainsKey(dnGage) && fCurr.ContainsKey(dnGage))
            {
                dUp.Add(dCurr, fCurr.GetValueOrDefault(upGage) - fPrev.GetValueOrDefault(upGage));
                dDn.Add(dCurr, fCurr.GetValueOrDefault(dnGage) - fPrev.GetValueOrDefault(dnGage));
            }
        }

        var absSorted = dUp.Values.Select(Math.Abs).Order().ToList();
        double thresh = absSorted.Count > 10 ? absSorted.ElementAt((int)(absSorted.Count * 0.70)) : 0.0;

        int bestLag = 0, pulses = 0;
        double bestR = -1.0, zeroR = 0.0;
        for (int k = 0; k <= maxLag; k++)
        {
            var xs = new List<double>();
            var ys = new List<double>();
            foreach (var (date, dnDelta) in dDn)
            {
                if (dUp.TryGetValue(date.AddDays(-k), out double upDelta) && Math.Abs(upDelta) >= thresh)
                {
                    xs.Add(upDelta);
                    ys.Add(dnDelta);
                }
            }
            if (k == 0) pulses = xs.Count;
            double r = PearsonCorrelation(xs, ys);
            if (k == 0) zeroR = r;
            if (r > bestR) { bestR = r; bestLag = k; }
        }
        int selected = (bestR >= 0.20 && (bestR - zeroR) >= 0.01) ? bestLag : 0;
        return (selected, bestR, zeroR, pulses);
    }

    private static double PearsonCorrelation(List<double> xs, List<double> ys)
    {
        if (xs.Count < 15) return 0.0;
        double meanX = xs.Average(), meanY = ys.Average();
        double num = 0.0, denX = 0.0, denY = 0.0;
        for (int i = 0; i < xs.Count; i++)
        {
            double dx = xs.ElementAt(i) - meanX, dy = ys.ElementAt(i) - meanY;
            num += dx * dy; denX += dx * dx; denY += dy * dy;
        }
        double denom = Math.Sqrt(denX * denY);
        return denom > 1e-9 ? num / denom : 0.0;
    }
}
