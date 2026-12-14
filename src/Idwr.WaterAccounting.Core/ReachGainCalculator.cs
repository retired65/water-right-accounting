namespace Idwr.WaterAccounting.Core;

public record ReachMassBalanceResult(
    int ReachIndex,
    double RoutedUpstreamInflowAf,
    double NaturalGainAf,
    double ConveyanceLossAf
);

public static class ReachGainCalculator
{
    public static ReachMassBalanceResult ComputeDailyReachBalance(
        ReachDefinition reach,
        DailyReachObservation? obs,
        ChannelRouter router)
    {
        if (obs is null)
            return new ReachMassBalanceResult(reach.ReachIndex, 0.0, 0.0, 0.0);

        double routedUpAf = router.RouteUpstreamInflow(reach.ReachIndex, obs.UpstreamGageAf);
        double diversionsAf = obs.MeasuredDiversionsAf.Where(kv => kv.Key.StartsWith("STN_")).Sum(kv => kv.Value);

                // Bear River Dietrich Decree fixed seasonal natural gain for Bear Lake (10055500)
        if (reach.ReservoirStn == 10055500)
        {
            int doy = obs.Date.DayOfYear;
            double decreeCfs = doy switch
            {
                >= 110 and <= 181 => 50.0,
                >= 182 and <= 196 => 35.0,
                >= 197 and <= 212 => 25.0,
                >= 213 and <= 258 => 15.0,
                _ => 0.0
            };
            return new ReachMassBalanceResult(reach.ReachIndex, routedUpAf, decreeCfs * LegacyFortranParser.CfsToAf, 0.0);
        }

        // Net reach residual = Outflow + dS - RoutedInflow + Diversions - ReturnFlows
        double netResidualAf = obs.DownstreamGageAf
                             + obs.DeltaReservoirStorageAf
                             - routedUpAf
                             + diversionsAf
                             - obs.ReturnFlowsAf;

        double naturalGainAf = Math.Max(0.0, netResidualAf);
        double rawLossAf = Math.Max(0.0, -netResidualAf);
        double reconcilableLossAf = Math.Min(rawLossAf, reach.MaxReconcilableLossAf);

        return new ReachMassBalanceResult(reach.ReachIndex, routedUpAf, naturalGainAf, reconcilableLossAf);
    }

    public static Dictionary<int, ReachMassBalanceResult> ComputeAllReaches(
        IEnumerable<ReachDefinition> reaches,
        IEnumerable<DailyReachObservation> dailyObs,
        ChannelRouter router)
    {
        var obsMap = dailyObs.ToDictionary(o => o.ReachIndex);
        var results = reaches.ToDictionary(
            r => r.ReachIndex,
            r => ComputeDailyReachBalance(r, obsMap.GetValueOrDefault(r.ReachIndex), router)
        );
        // Bear River (BARWRA4.FOR): split Oneida-to-State-Line gain 32% Oneida-Preston (10086500->10090500) / 68% Preston-State Line (10090500->10092700)
        var r10 = reaches.FirstOrDefault(r => r.UpstreamGageStn == 10086500 && r.DownstreamGageStn == 10090500);
        var r11 = reaches.FirstOrDefault(r => r.UpstreamGageStn == 10090500 && r.DownstreamGageStn == 10092700);
        if (r10 is not null && r11 is not null && results.TryGetValue(r10.ReachIndex, out var b10) && results.TryGetValue(r11.ReachIndex, out var b11))
        {
            double totGain = b10.NaturalGainAf + b11.NaturalGainAf;
            if (totGain > 0.0)
            {
                results[r10.ReachIndex] = b10 with { NaturalGainAf = totGain * 0.32 };
                results[r11.ReachIndex] = b11 with { NaturalGainAf = totGain * 0.68 };
            }
        }
        return results;
    }
}

