using System.Diagnostics;

namespace RuntimeLab.Frontend;

// DF-PERF-01 (desktop): per-call CPU time and main-thread allocation of the engine's Update and Draw.
// Measured on the host that runs the smoke; not a device or GPU measurement.
internal sealed class FramePerfSampler
{
    private readonly List<double> updateMs = [];
    private readonly List<double> drawMs = [];
    private readonly List<long> updateAlloc = [];
    private readonly List<long> drawAlloc = [];
    private readonly int[] gcAtStart = new int[3];
    private bool started;
    private long allocAtBegin;

    public long Begin(bool sample)
    {
        if (!sample) return 0;
        if (!started)
        {
            started = true;
            for (var g = 0; g < 3; g++) gcAtStart[g] = GC.CollectionCount(g);
        }
        allocAtBegin = GC.GetAllocatedBytesForCurrentThread();
        return Stopwatch.GetTimestamp();
    }

    public void EndUpdate(bool sample, long start)
    {
        if (!sample) return;
        updateMs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        updateAlloc.Add(GC.GetAllocatedBytesForCurrentThread() - allocAtBegin);
    }

    public void EndDraw(bool sample, long start)
    {
        if (!sample) return;
        drawMs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        drawAlloc.Add(GC.GetAllocatedBytesForCurrentThread() - allocAtBegin);
    }

    public FramePerfReport? Summarize()
    {
        if (updateMs.Count == 0 || drawMs.Count == 0) return null;
        return new FramePerfReport
        {
            UpdateSamples = updateMs.Count,
            DrawSamples = drawMs.Count,
            UpdateMsP50 = Percentile(updateMs, 0.50), UpdateMsP95 = Percentile(updateMs, 0.95), UpdateMsMax = updateMs.Max(),
            DrawMsP50 = Percentile(drawMs, 0.50), DrawMsP95 = Percentile(drawMs, 0.95), DrawMsMax = drawMs.Max(),
            UpdateAllocKbMean = Math.Round(updateAlloc.Average() / 1024.0, 1),
            DrawAllocKbMean = Math.Round(drawAlloc.Average() / 1024.0, 1),
            DrawAllocKbP95 = Math.Round(Percentile(drawAlloc.Select(x => (double)x).ToList(), 0.95) / 1024.0, 1),
            Gen0Collections = GC.CollectionCount(0) - gcAtStart[0],
            Gen1Collections = GC.CollectionCount(1) - gcAtStart[1],
            Gen2Collections = GC.CollectionCount(2) - gcAtStart[2],
            Scope = "Desktop host CPU time of base.Update/base.Draw (main thread), lot ready frames 151 to final capture. Excludes Present and GPU time."
        };
    }

    private static double Percentile(List<double> values, double p)
    {
        var sorted = values.OrderBy(x => x).ToList();
        var index = Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1);
        return Math.Round(sorted[index], 3);
    }
}

public sealed class FramePerfReport
{
    public int UpdateSamples { get; set; }
    public int DrawSamples { get; set; }
    public double UpdateMsP50 { get; set; }
    public double UpdateMsP95 { get; set; }
    public double UpdateMsMax { get; set; }
    public double DrawMsP50 { get; set; }
    public double DrawMsP95 { get; set; }
    public double DrawMsMax { get; set; }
    public double UpdateAllocKbMean { get; set; }
    public double DrawAllocKbMean { get; set; }
    public double DrawAllocKbP95 { get; set; }
    public int Gen0Collections { get; set; }
    public int Gen1Collections { get; set; }
    public int Gen2Collections { get; set; }
    public string Scope { get; set; } = "";
}
