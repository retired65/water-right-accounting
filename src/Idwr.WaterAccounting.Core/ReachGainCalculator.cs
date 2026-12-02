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
        double diversionsAf = obs.MeasuredDiversionsAf.Values.Sum();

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
        return reaches.ToDictionary(
            r => r.ReachIndex,
            r => ComputeDailyReachBalance(r, obsMap.GetValueOrDefault(r.ReachIndex), router)
        );
    }
}
