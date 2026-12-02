namespace Idwr.WaterAccounting.Core;

public record ReturnFlowRule(
    int SourceDiversionStn,
    int TargetReachIndex,
    double Fraction,
    int LagDays = 0
);

public class ReturnFlowCalculator
{
    private readonly List<ReturnFlowRule> _rules;
    private readonly Dictionary<int, Queue<double>> _lagQueues = new();

    public ReturnFlowCalculator(IEnumerable<ReturnFlowRule>? rules = null)
    {
        _rules = rules?.ToList() ?? new List<ReturnFlowRule>();
    }

    public Dictionary<int, double> ComputeDailyReturnFlows(IEnumerable<DailyReachObservation> obsList)
    {
        var obsArray = obsList.ToList();
        var returnsByReach = obsArray.ToDictionary(o => o.ReachIndex, o => o.ReturnFlowsAf);

        if (_rules.Count == 0) return returnsByReach;

        var divsByStn = new Dictionary<int, double>();
        foreach (var (key, val) in obsArray.SelectMany(o => o.MeasuredDiversionsAf))
        {
            if (key.StartsWith("STN_") && int.TryParse(key.Substring(4), out int stn))
            {
                divsByStn[stn] = divsByStn.GetValueOrDefault(stn) + val;
            }
        }

        for (int i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            double rawRet = divsByStn.GetValueOrDefault(rule.SourceDiversionStn) * rule.Fraction;

            if (rule.LagDays > 0)
            {
                if (!_lagQueues.TryGetValue(i, out var q)) _lagQueues[i] = q = new Queue<double>();
                q.Enqueue(rawRet);
                rawRet = q.Count > rule.LagDays ? q.Dequeue() : 0.0;
            }

            returnsByReach[rule.TargetReachIndex] = returnsByReach.GetValueOrDefault(rule.TargetReachIndex) + rawRet;
        }

        return returnsByReach;
    }
}
