using System;
using System.Collections.Generic;

namespace Idwr.WaterAccounting.Core.Accounting;

public sealed class ReachLossNode
{
    public required string ReachId { get; init; }
    public int Index { get; init; }
    public int DownstreamReachIndex { get; init; } = -1;
    public double TotalInflowCfs { get; set; }
    public double TotalOutflowCfs { get; set; }
    public double NetGainLossCfs { get; set; }
    public double InitialNaturalInflowCfs { get; set; }
    public double RemainingNaturalInflowCfs { get; set; }
    public double LossFraction { get; private set; }

    public double NaturalFlowLossCfs => LossFraction > 0.0 ? LossFraction * RemainingNaturalInflowCfs : 0.0;
    public double StoredFlowLossCfs => NetGainLossCfs < 0.0 ? (-NetGainLossCfs) - NaturalFlowLossCfs : 0.0;
    public double RemainingNaturalOutflowCfs => NetGainLossCfs >= 0.0
        ? RemainingNaturalInflowCfs + NetGainLossCfs
        : RemainingNaturalInflowCfs * (1.0 - LossFraction);
    public double RemainingStoredOutflowCfs => Math.Max(0.0, TotalOutflowCfs - RemainingNaturalOutflowCfs);

    public void Initialize()
    {
        LossFraction = (NetGainLossCfs < 0.0 && TotalInflowCfs > 1e-9)
            ? Math.Clamp((-NetGainLossCfs) / TotalInflowCfs, 0.0, 1.0) : 0.0;
        RemainingNaturalInflowCfs = Math.Max(0.0, InitialNaturalInflowCfs);
    }
}

public sealed class ProportionalReachLossAllocator
{
    private const double Eps = 1e-6;

    public void InitializeNetwork(IReadOnlyList<ReachLossNode> reaches)
    {
        for (int i = 0; i < reaches.Count; i++) reaches[i].Initialize();
    }

    public double GetMaxAllocatableNaturalFlow(IReadOnlyList<ReachLossNode> reaches, int targetIndex)
    {
        double maxAlloc = reaches[targetIndex].RemainingNaturalInflowCfs;
        double survival = 1.0;
        int cursor = targetIndex, guard = 0;

        while (cursor >= 0 && cursor < reaches.Count && guard++ <= reaches.Count)
        {
            var r = reaches[cursor];
            if (r.RemainingNaturalInflowCfs <= Eps) return 0.0;
            double limit = survival > Eps ? r.RemainingNaturalInflowCfs / survival : double.PositiveInfinity;
            if (limit < maxAlloc) maxAlloc = limit;
            survival *= (1.0 - r.LossFraction);
            if (survival <= Eps) break;
            cursor = r.DownstreamReachIndex;
        }
        return Math.Max(0.0, maxAlloc);
    }

    public double AllocatePriorityDiversion(IReadOnlyList<ReachLossNode> reaches, int targetIndex, double demandCfs)
    {
        if (demandCfs <= Eps) return 0.0;
        double alloc = Math.Min(demandCfs, GetMaxAllocatableNaturalFlow(reaches, targetIndex));
        if (alloc <= Eps) return 0.0;

        double delta = alloc;
        int cursor = targetIndex, guard = 0;
        while (cursor >= 0 && cursor < reaches.Count && guard++ <= reaches.Count)
        {
            var r = reaches[cursor];
            r.RemainingNaturalInflowCfs = Math.Max(0.0, r.RemainingNaturalInflowCfs - delta);
            delta *= (1.0 - r.LossFraction);
            if (delta <= Eps) break;
            cursor = r.DownstreamReachIndex;
        }
        return alloc;
    }
    public void CreditReturnFlow(IReadOnlyList<ReachLossNode> reaches, int reconnectIndex, double returnCfs)
    {
        if (returnCfs <= Eps || reconnectIndex < 0 || reconnectIndex >= reaches.Count) return;
        double delta = returnCfs;
        int cursor = reconnectIndex, guard = 0;
        while (cursor >= 0 && cursor < reaches.Count && guard++ <= reaches.Count)
        {
            var r = reaches[cursor];
            r.RemainingNaturalInflowCfs += delta;
            delta *= (1.0 - r.LossFraction);
            if (delta <= Eps) break;
            cursor = r.DownstreamReachIndex;
        }
    }
}