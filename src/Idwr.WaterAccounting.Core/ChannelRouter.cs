namespace Idwr.WaterAccounting.Core;

public class ChannelRouter
{
    private readonly Dictionary<int, int> _lagDaysByReach;
    private readonly Dictionary<int, Queue<double>> _lagBuffers;
    private readonly bool _useLags;

    public ChannelRouter(IEnumerable<ReachDefinition> reaches, bool useLags = true)
    {
        _useLags = useLags;
        _lagDaysByReach = reaches.ToDictionary(r => r.ReachIndex, r => Math.Max(0, r.LagDays));
        _lagBuffers = reaches.ToDictionary(r => r.ReachIndex, _ => new Queue<double>());
    }

    public double RouteUpstreamInflow(int reachIndex, double rawUpstreamInflowAf)
    {
        if (!_useLags) return rawUpstreamInflowAf;
        int lag = _lagDaysByReach.GetValueOrDefault(reachIndex, 0);
        if (lag <= 0) return rawUpstreamInflowAf;

        if (!_lagBuffers.TryGetValue(reachIndex, out var queue))
        {
            queue = new Queue<double>();
            _lagBuffers.Add(reachIndex, queue);
        }

        queue.Enqueue(rawUpstreamInflowAf);
        return queue.Count > lag ? queue.Dequeue() : queue.Peek();
    }
}
