using System.Diagnostics;

namespace Overhead.Services;

public readonly record struct GpuProc(double DedicatedMb, double SharedMb, double UtilPct);

/// <summary>Windows "GPU Process Memory", "GPU Engine" and "GPU Adapter Memory" performance counters (what Task Manager uses).</summary>
public sealed class GpuCounters
{
    private Dictionary<string, CounterSample> _prevEngine = new();
    public bool Available { get; private set; } = true;

    private static InstanceDataCollectionCollection? Read(string category)
    {
        try { return new PerformanceCounterCategory(category).ReadCategory(); } catch { return null; }
    }

    private static int Pid(string inst)
    {
        if (!inst.StartsWith("pid_")) return -1;
        int end = inst.IndexOf('_', 4);
        return end > 4 && int.TryParse(inst.AsSpan(4, end - 4), out var p) ? p : -1;
    }

    public Dictionary<int, GpuProc> ReadProcesses()
    {
        var ded = new Dictionary<int, double>(); var sh = new Dictionary<int, double>(); var util = new Dictionary<(int, string), double>();
        var mem = Read("GPU Process Memory");
        Available = mem != null;
        if (mem != null)
        {
            Sum(mem, "Dedicated Usage", ded);
            Sum(mem, "Shared Usage", sh);
        }
        var eng = Read("GPU Engine");
        var next = new Dictionary<string, CounterSample>();
        if (eng != null && eng.Contains("Utilization Percentage"))
        {
            foreach (InstanceData d in eng["Utilization Percentage"].Values)
            {
                var cur = d.Sample; next[d.InstanceName] = cur;
                int pid = Pid(d.InstanceName);
                if (pid < 0 || !_prevEngine.TryGetValue(d.InstanceName, out var prev)) continue;
                int t = d.InstanceName.IndexOf("engtype_", StringComparison.Ordinal);
                var key = (pid, t >= 0 ? d.InstanceName[(t + 8)..] : "");
                util[key] = util.GetValueOrDefault(key) + CounterSample.Calculate(prev, cur);
            }
        }
        _prevEngine = next;

        var result = new Dictionary<int, GpuProc>();
        foreach (var pid in ded.Keys.Union(sh.Keys).Union(util.Keys.Select(k => k.Item1)))
        {
            double u = util.Where(kv => kv.Key.Item1 == pid).Select(kv => kv.Value).DefaultIfEmpty(0).Max(); // Task Manager: busiest engine
            result[pid] = new(ded.GetValueOrDefault(pid) / 1048576, sh.GetValueOrDefault(pid) / 1048576, Math.Min(100, u));
        }
        return result;
    }

    private static void Sum(InstanceDataCollectionCollection c, string counter, Dictionary<int, double> into)
    {
        if (!c.Contains(counter)) return;
        foreach (InstanceData d in c[counter].Values)
        {
            int pid = Pid(d.InstanceName);
            if (pid > 0) into[pid] = into.GetValueOrDefault(pid) + d.RawValue;
        }
    }

    /// <summary>Adapter-wide dedicated/shared usage in MB (largest adapter).</summary>
    public (double ded, double shared)? ReadAdapter()
    {
        var c = Read("GPU Adapter Memory");
        if (c == null || !c.Contains("Dedicated Usage")) return null;
        (double, double)? best = null;
        foreach (InstanceData d in c["Dedicated Usage"].Values)
        {
            double s = c.Contains("Shared Usage") && c["Shared Usage"].Contains(d.InstanceName) ? c["Shared Usage"][d.InstanceName].RawValue : 0;
            if (best == null || d.RawValue > best.Value.Item1 * 1048576) best = (d.RawValue / 1048576.0, s / 1048576.0);
        }
        return best;
    }
}
