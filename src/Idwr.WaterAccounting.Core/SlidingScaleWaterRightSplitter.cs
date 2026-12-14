namespace Idwr.WaterAccounting.Core;

public record SlidingScaleVerificationRow(
    int StationId,
    string DecreeCategory,
    DateOnly PrimaryPriorityDate,
    double VerifiedTotalCfs,
    double Tranche60Cfs,
    double Tranche15Cfs,
    double Tranche25Cfs,
    bool RatioVerified
);

public record SlidingScaleConfig(
    bool Enabled = true,
    double[] SplitFractions = null!,
    int Tier2PriorityOffsetDays = 1,
    int Tier3PriorityOffsetDays = 2
)
{
    public static SlidingScaleConfig BoiseDefault(bool enabled = true) => new(
        Enabled: enabled,
        SplitFractions: new[] { 0.60, 0.15, 0.25 },
        Tier2PriorityOffsetDays: 1,
        Tier3PriorityOffsetDays: 2
    );
}

public static class SlidingScaleWaterRightSplitter
{
    public static (List<WaterRight> ConsolidatedRights, List<SlidingScaleVerificationRow> Report)
        ConsolidateAndVerifyFromRts(IEnumerable<WaterRight> rawRights)
    {
        var all = rawRights.ToList();
        var consumedIndices = new HashSet<int>();
        var consolidated = new List<WaterRight>();
        var report = new List<SlidingScaleVerificationRow>();

        // Group non-storage rights by station to detect pre-split 60% / 15% / 25% Stewart & Bryan triads
        var byStation = all
            .Select((wr, idx) => (wr, idx))
            .Where(x => !x.wr.IsStorageRight)
            .GroupBy(x => x.wr.OwnerName);

        foreach (var grp in byStation)
        {
            var items = grp.ToList();
            for (int i = 0; i < items.Count; i++)
            {
                if (consumedIndices.Contains(items[i].idx)) continue;
                var r60 = items[i].wr;
                if (r60.MaxRateCfs <= 0.1) continue;

                double estTotal = r60.MaxRateCfs / 0.60;
                double exp15 = estTotal * 0.15;
                double exp25 = estTotal * 0.25;

                // Find matching 15% and 25% companion rows for the same canal
                var match15 = items.FirstOrDefault(x =>
                    !consumedIndices.Contains(x.idx) && x.idx != items[i].idx &&
                    x.wr.PriorityDate.Year == r60.PriorityDate.Year && Math.Abs(x.wr.MaxRateCfs - exp15) <= Math.Max(0.015, estTotal * 0.015));

                var match25 = items.FirstOrDefault(x =>
                    !consumedIndices.Contains(x.idx) && x.idx != items[i].idx && x.idx != match15.idx &&
                    x.wr.PriorityDate.Year == r60.PriorityDate.Year && Math.Abs(x.wr.MaxRateCfs - exp25) <= Math.Max(0.015, estTotal * 0.015));

                if (match15.wr is not null && match25.wr is not null)
                {
                    consumedIndices.Add(items[i].idx);
                    consumedIndices.Add(match15.idx);
                    consumedIndices.Add(match25.idx);

                    double totalCfs = Math.Round(r60.MaxRateCfs + match15.wr.MaxRateCfs + match25.wr.MaxRateCfs, 3);
                    int stn = int.TryParse(r60.OwnerName.Replace("STN_", ""), out int s) ? s : 0;
                    string decreeLabel = r60.PriorityDate.Year <= 1906 ? "Stewart Decree (1906)" : "Bryan Decree (1929)";

                    report.Add(new SlidingScaleVerificationRow(
                        stn, decreeLabel, r60.PriorityDate, totalCfs,
                        r60.MaxRateCfs, match15.wr.MaxRateCfs, match25.wr.MaxRateCfs, true));

                    consolidated.Add(r60 with
                    {
                        RightId = $"{r60.RightId}_UNIFIED_SS",
                        MaxRateCfs = totalCfs,
                        IsSlidingScale = true
                    });
                }
            }
        }

        // Keep all non-triad rights untouched
        for (int i = 0; i < all.Count; i++)
        {
            if (!consumedIndices.Contains(i))
                consolidated.Add(all[i]);
        }

        return (consolidated.OrderBy(r => r.PriorityDate).ThenBy(r => r.RightId).ToList(),
                report.OrderBy(r => r.StationId).ThenBy(r => r.PrimaryPriorityDate).ToList());
    }

    public static List<WaterRight> ApplySlidingScale(
        IEnumerable<WaterRight> rights,
        SlidingScaleConfig? config)
    {
        var list = rights.ToList();
        if (config is null || !config.Enabled || !list.Any(r => r.IsSlidingScale)) return list;

        var fractions = (config.SplitFractions is { Length: > 0 })
            ? config.SplitFractions
            : new[] { 0.60, 0.15, 0.25 };

        var output = new List<WaterRight>();
        foreach (var wr in list)
        {
            if (!wr.IsSlidingScale || wr.IsStorageRight)
            {
                output.Add(wr);
                continue;
            }

            for (int i = 0; i < fractions.Length; i++)
            {
                int dayOffset = i == 0 ? 0 : (i == 1 ? config.Tier2PriorityOffsetDays : config.Tier3PriorityOffsetDays * i);
                output.Add(wr with
                {
                    RightId = $"{wr.RightId}_SS{i + 1}",
                    PriorityDate = i == 0 ? wr.PriorityDate : wr.PriorityDate.AddYears(100 * i),
                    MaxRateCfs = Math.Round(wr.MaxRateCfs * fractions[i], 4),
                    MaxVolumeAf = double.IsPositiveInfinity(wr.MaxVolumeAf)
                        ? double.PositiveInfinity
                        : Math.Round(wr.MaxVolumeAf * fractions[i], 2)
                });
            }
        }
        return output;
    }

    public record LegacyRtsErrorRow(
        string StationId,
        DateOnly PriorityDate,
        string ErrorType,
        double ObservedTotalCfs,
        string Details
    );

    public static List<LegacyRtsErrorRow> DetectLegacyRtsSlidingScaleErrors(IEnumerable<WaterRight> rawRights)
    {
        var all = rawRights.Where(r => !r.IsStorageRight).ToList();
        var (consolidated, _) = ConsolidateAndVerifyFromRts(all);
        var verifiedKeys = consolidated
            .Where(r => r.IsSlidingScale)
            .Select(r => (r.OwnerName, r.PriorityDate))
            .ToHashSet();

        var errors = new List<LegacyRtsErrorRow>();
        var byStnAndYear = all
            .Where(r => r.PriorityDate.Year >= 1864 && r.PriorityDate.Year <= 1929 && r.MaxRateCfs > 0.25)
            .GroupBy(r => (r.OwnerName, r.PriorityDate));

        foreach (var grp in byStnAndYear)
        {
            if (verifiedKeys.Contains(grp.Key)) continue;
            var rows = grp.ToList();
            double sumCfs = Math.Round(rows.Sum(x => x.MaxRateCfs), 3);

            if (rows.Count == 1)
            {
                errors.Add(new LegacyRtsErrorRow(grp.Key.OwnerName, grp.Key.PriorityDate, "UNSPLIT_STEWART_BRYAN", sumCfs,
                    $"Single unsplit 100% row ({sumCfs:F3} cfs) in Stewart/Bryan era (1864-1929)"));
            }
            else if (rows.Count == 2)
            {
                errors.Add(new LegacyRtsErrorRow(grp.Key.OwnerName, grp.Key.PriorityDate, "INCOMPLETE_PAIR", sumCfs,
                    $"Only 2 rows ({string.Join(" + ", rows.Select(r => r.MaxRateCfs.ToString("F3")))} cfs) - missing 3rd sliding-scale tranche"));
            }
            else if (rows.Count >= 3)
            {
                errors.Add(new LegacyRtsErrorRow(grp.Key.OwnerName, grp.Key.PriorityDate, "BROKEN_RATIO_SUM", sumCfs,
                    $"3+ rows ({string.Join(" + ", rows.Select(r => r.MaxRateCfs.ToString("F3")))} cfs) do not match 60/15/25 ratio"));
            }
        }
        return errors.OrderBy(e => e.StationId).ThenBy(e => e.PriorityDate).ToList();
    }

    public static void GenerateCleanRtsFile(
        IEnumerable<WaterRight> unifiedRights,
        string outputRtsPath,
        bool preSplitForLegacyComparison = false)
    {
        var rightsToWrite = preSplitForLegacyComparison
            ? ApplySlidingScale(unifiedRights, SlidingScaleConfig.BoiseDefault(true))
            : unifiedRights.ToList();

        var lines = new List<string>();
        int seq = 0;
        foreach (var wr in rightsToWrite.OrderBy(r => r.PriorityDate).ThenBy(r => r.OwnerName))
        {
            seq++;
            string pDateStr = wr.PriorityDate.ToString("yyyyMMdd");
            string rateStr = wr.MaxRateCfs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture).PadLeft(15);
            int stn = 0;
            if (wr.OwnerName.StartsWith("STN_")) int.TryParse(wr.OwnerName.Substring(4), out stn);
            else if (wr.OwnerName.StartsWith("RES_RIGHT_")) stn = 0;
            string stnStr = stn.ToString().PadLeft(10);
            int jr = (wr.IsStorageRight && int.TryParse(wr.OwnerName.Replace("RES_RIGHT_", ""), out int rNum)) ? rNum : (wr.IsStorageRight ? 1 : 0);
            string jrStr = "     " + jr.ToString().PadLeft(5);
            string wrNote = !string.IsNullOrWhiteSpace(wr.OfficialWaterRightNumbers) ? $"WR={wr.OfficialWaterRightNumbers} ({wr.OfficialDiversionName})" : ""; string ssNote = wr.IsSlidingScale && !preSplitForLegacyComparison ? "SS_UNIFIED " : ""; string tag = (!string.IsNullOrWhiteSpace(ssNote) || !string.IsNullOrWhiteSpace(wrNote)) ? $"  ! {ssNote}{wrNote}".TrimEnd() : "";
            lines.Add($"  {pDateStr}{rateStr}{stnStr}{jrStr}{tag}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputRtsPath)!);
        File.WriteAllLines(outputRtsPath, lines);
    }

    public static List<AdjudicatedWaterRight> BuildTypedHierarchy(IEnumerable<WaterRight> rawRights)
    {
        var (consolidated, _) = ConsolidateAndVerifyFromRts(rawRights);
        return consolidated.Select(AdjudicatedWaterRight.FromFlatWaterRight).ToList();
    }
}


