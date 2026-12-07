#if DEBUG
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FSO.Client;
using FSO.Common;
using FSO.Common.Utils;
using FSO.LotView;
using FSO.LotView.Model;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.DebugBridge;

internal sealed class DebugTelemetryCollector(
    Func<string?>? getGlVersionRaw = null,
    Func<bool>? getVsync = null,
    Func<bool>? getFixedTimeStep = null,
    Func<double>? getTargetElapsedMs = null)
{
    private const int FrameHistoryCapacity = 120;
    private const int UpdateHistoryCapacity = 60;

    private static readonly ConcurrentDictionary<string, CounterSlot> Counters = new(StringComparer.OrdinalIgnoreCase);

    private readonly float[] frameIntervalMsHistory = new float[FrameHistoryCapacity];
    private int frameIntervalIndex;
    private int frameIntervalCount;
    private long lastDrawEndStamp;

    private readonly double[] drawDurationHistoryMs = new double[UpdateHistoryCapacity];
    private int drawDurationIndex;
    private int drawDurationCount;

    private readonly double[] updateDurationHistoryMs = new double[UpdateHistoryCapacity];
    private int updateDurationIndex;
    private int updateDurationCount;

    private GraphicsMetrics lastGraphicsMetrics;

    private int lastLotId = -1;
    private readonly Stopwatch vmHzWatch = Stopwatch.StartNew();
    private uint lastVmTick;
    private double measuredVmHz;

    private readonly Stopwatch lotViewRateWatch = Stopwatch.StartNew();
    private long prevStaticRebuilds;
    private long prevWallRecaches;
    private long prevFloorResets;
    private long prevLightUpdates;
    private long prevDirtyDispatches;
    private readonly long[] prevDirtyBitHits = new long[24];
    private double staticRebuildsPerSec;
    private double wallRecachesPerSec;
    private double floorResetsPerSec;
    private double lightUpdatesPerSec;
    private double dirtyDispatchesPerSec;
    private readonly double[] dirtyBitsPerSec = new double[24];

    private readonly Stopwatch cpuWatch = Stopwatch.StartNew();
    private TimeSpan lastCpuTime = SafeGetCpuTime();
    private double lastCpuSampleSec;
    private float cpuPercent;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private sealed class CounterSlot
    {
        private readonly object sync = new();
        private long total;
        private long windowCount;
        private long windowStartStamp = Stopwatch.GetTimestamp();
        private double lastPerSec;

        public void Increment(long delta)
        {
            long now = Stopwatch.GetTimestamp();
            lock (sync)
            {
                total += delta;
                double elapsedSec = (now - windowStartStamp) / (double)Stopwatch.Frequency;
                if (elapsedSec >= 1.0)
                {
                    lastPerSec = windowCount / elapsedSec;
                    windowCount = delta;
                    windowStartStamp = now;
                }
                else
                {
                    windowCount += delta;
                }
            }
        }

        public (long Total, double PerSec) Snapshot()
        {
            long now = Stopwatch.GetTimestamp();
            lock (sync)
            {
                double elapsedSec = (now - windowStartStamp) / (double)Stopwatch.Frequency;
                if (elapsedSec >= 1.0)
                {
                    lastPerSec = windowCount / elapsedSec;
                    windowCount = 0;
                    windowStartStamp = now;
                }
                double effectivePerSec = elapsedSec >= 0.25 ? Math.Max(lastPerSec, 0.0) : lastPerSec;
                return (total, Math.Round(windowCount > 0 && elapsedSec >= 0.25 ? windowCount / elapsedSec : effectivePerSec, 2));
            }
        }
    }

    public static void RecordCounter(string name, long delta = 1)
    {
        if (string.IsNullOrWhiteSpace(name) || delta == 0) return;
        Counters.GetOrAdd(name, _ => new CounterSlot()).Increment(delta);
    }

    public void RecordUpdate(double updateDurationMs, TS1GameScreen? ts1)
    {
        updateDurationHistoryMs[updateDurationIndex] = updateDurationMs;
        updateDurationIndex = (updateDurationIndex + 1) % UpdateHistoryCapacity;
        if (updateDurationCount < UpdateHistoryCapacity) updateDurationCount++;

        var vm = ts1?.vm;
        if (vm == null)
        {
            lastVmTick = 0;
            measuredVmHz = 0;
            vmHzWatch.Restart();
            return;
        }

        int currentLotId = vm.GetGlobalValue(10);
        if (currentLotId != lastLotId)
        {
            lastLotId = currentLotId;
            lastVmTick = vm.Scheduler.CurrentTickID;
            measuredVmHz = 0;
            vmHzWatch.Restart();
            return;
        }

        double elapsedSec = vmHzWatch.Elapsed.TotalSeconds;
        if (elapsedSec >= 0.5)
        {
            uint curTick = vm.Scheduler.CurrentTickID;
            if (curTick >= lastVmTick)
                measuredVmHz = Math.Round((curTick - lastVmTick) / elapsedSec, 2);
            lastVmTick = curTick;
            vmHzWatch.Restart();
        }
    }

    public void RecordDraw(GraphicsDevice? gd, double drawDurationMs, World? activeWorld)
    {
        long now = Stopwatch.GetTimestamp();
        if (lastDrawEndStamp != 0)
        {
            float intervalMs = (float)((now - lastDrawEndStamp) * 1000.0 / Stopwatch.Frequency);
            if (intervalMs >= 0.25f && intervalMs <= 1000.0f)
            {
                frameIntervalMsHistory[frameIntervalIndex] = intervalMs;
                frameIntervalIndex = (frameIntervalIndex + 1) % FrameHistoryCapacity;
                if (frameIntervalCount < FrameHistoryCapacity) frameIntervalCount++;
            }
        }
        lastDrawEndStamp = now;

        drawDurationHistoryMs[drawDurationIndex] = drawDurationMs;
        drawDurationIndex = (drawDurationIndex + 1) % UpdateHistoryCapacity;
        if (drawDurationCount < UpdateHistoryCapacity) drawDurationCount++;

        if (gd != null)
            lastGraphicsMetrics = gd.Metrics;

        SampleLotViewRatesIfDue();

        if (activeWorld?.State?.Changes?.StaticSurfaceDirty == true)
            RecordCounter("static_surface_dirty_frames");
    }

    public string BuildSnapshotJson(GraphicsDevice? gd, int hostSimErrorCount)
    {
        SampleCpuPercentIfDue();
        SampleLotViewRatesIfDue();

        var (ftCur, ftMin, ftAvg, ftP95, ftMax, historyOrdered) = SummarizeFrameIntervals();
        var (updAvg, updMax) = SummarizeDurations(updateDurationHistoryMs, updateDurationCount);
        var (drwAvg, drwMax) = SummarizeDurations(drawDurationHistoryMs, drawDurationCount);

        double fpsCur = ftCur > 0.001 ? Math.Round(1000.0 / ftCur, 1) : 0.0;
        double fpsAvg = ftAvg > 0.001 ? Math.Round(1000.0 / ftAvg, 1) : 0.0;
        double fpsMin = ftMax > 0.001 ? Math.Round(1000.0 / ftMax, 1) : 0.0;
        double fpsMax = ftMin > 0.001 ? Math.Round(1000.0 / ftMin, 1) : 0.0;

        long workingSetBytes = 0;
        try { workingSetBytes = Process.GetCurrentProcess().WorkingSet64; } catch { }
        double workingSetMb = Math.Round(workingSetBytes / (1024.0 * 1024.0), 1);
        double managedHeapMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 1);

        var hw = UIDebugOverlay.GetCachedHardwareInfo();
        var currentScreen = GameFacade.Screens?.CurrentUIScreen;
        var ts1 = currentScreen as TS1GameScreen;
        var vm = ts1?.vm;
        var world = ts1?.LotControl?.World
            ?? vm?.Context?.World
            ?? GameFacade.Scenes?.Scenes.OfType<World>().FirstOrDefault();

        int bbW = gd?.PresentationParameters?.BackBufferWidth ?? 0;
        int bbH = gd?.PresentationParameters?.BackBufferHeight ?? 0;

        int neighId = 0;
        try
        {
            if (!string.IsNullOrEmpty(FSOEnvironment.UserDir))
                neighId = FSO.Content.TS1.TS1NeighborhoodCatalog.ReadCurrent(FSOEnvironment.UserDir);
        }
        catch { }

        string? simClock = vm?.Context?.Clock != null
            ? $"{vm.Context.Clock.Hours:D2}:{vm.Context.Clock.Minutes:D2}"
            : null;

        var counterSnapshots = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in Counters)
        {
            var snap = kv.Value.Snapshot();
            counterSnapshots[kv.Key] = new { total = snap.Total, perSec = snap.PerSec };
        }

        var dirtyByBit = new Dictionary<string, object>();
        for (int bit = 0; bit <= 13; bit++)
        {
            long totalHits = LotViewDebugHooks.DirtyBitHits[bit];
            if (totalHits > 0 || dirtyBitsPerSec[bit] > 0)
            {
                string flagName = ((BlueprintGlobalChanges)(1 << bit)).ToString();
                dirtyByBit[flagName] = new { total = totalHits, perSec = Math.Round(dirtyBitsPerSec[bit], 2) };
            }
        }

        var gm = lastGraphicsMetrics;
        var payload = new
        {
            ok = true,
            timestampUtc = DateTime.UtcNow.ToString("o"),
            fps = new
            {
                current = fpsCur,
                min = fpsMin,
                avg = fpsAvg,
                max = fpsMax,
                target = FSOEnvironment.RefreshRate
            },
            frametimeMs = new
            {
                current = Math.Round(ftCur, 2),
                min = Math.Round(ftMin, 2),
                avg = Math.Round(ftAvg, 2),
                p95 = Math.Round(ftP95, 2),
                max = Math.Round(ftMax, 2),
                samples = frameIntervalCount,
                historyMs = historyOrdered
            },
            loopMs = new
            {
                updateAvg = Math.Round(updAvg, 2),
                updateMax = Math.Round(updMax, 2),
                drawAvg = Math.Round(drwAvg, 2),
                drawMax = Math.Round(drwMax, 2)
            },
            loop = new
            {
                isFixedTimeStep = getFixedTimeStep?.Invoke() ?? (GameFacade.Game?.IsFixedTimeStep ?? true),
                vsync = getVsync?.Invoke() ?? (GameFacade.GraphicsDeviceManager?.SynchronizeWithVerticalRetrace ?? false),
                targetElapsedMs = Math.Round(getTargetElapsedMs?.Invoke() ?? (GameFacade.Game?.TargetElapsedTime.TotalMilliseconds ?? 33.33), 2),
                renderScale = Math.Round(PPXDepthEngine.RenderScale, 3),
                toggles = new
                {
                    lightingDisabled = LotViewDebugHooks.DisableLighting,
                    shadowsDisabled = LotViewDebugHooks.DisableShadows,
                    heads3dDisabled = LotViewDebugHooks.Disable3DHeads,
                    staticDisabled = LotViewDebugHooks.DisableStaticLayer,
                    dynamicDisabled = LotViewDebugHooks.DisableDynamicObjects,
                    avatarsDisabled = LotViewDebugHooks.DisableAvatars,
                    architectureDisabled = LotViewDebugHooks.DisableArchitecture,
                    worldBackbufferDisabled = LotViewDebugHooks.DisableWorldBackbuffer,
                    softwareDepthPassDisabled = LotViewDebugHooks.DisableSoftwareDepthPass
                }
            },
            process = new
            {
                cpuPercent = Math.Round(cpuPercent, 1),
                workingSetMb,
                managedHeapMb,
                gcGen0 = GC.CollectionCount(0),
                gcGen1 = GC.CollectionCount(1),
                gcGen2 = GC.CollectionCount(2)
            },
            hardware = new
            {
                cpu = hw?.CpuName ?? "—",
                gpu = hw?.GpuName ?? "—",
                driver = hw?.DriverVersion ?? "—",
                glVersionRaw = getGlVersionRaw?.Invoke()
            },
            display = new
            {
                backbufferWidth = bbW,
                backbufferHeight = bbH,
                dpiScale = Math.Round(FSOEnvironment.DPIScaleFactor, 3),
                effectiveUiScale = ts1 != null ? Math.Round(ts1.EffectiveUIScale, 3) : 1.0,
                mobileUiScale = GlobalSettings.Default.MobileUIScale,
                uiMode = ts1 != null ? (ts1.Desktop ? "desktop" : "mobile") : "unknown",
                softwareDepth = FSOEnvironment.SoftwareDepth,
                softwareKeyboard = FSOEnvironment.SoftwareKeyboard
            },
            screen = new
            {
                type = currentScreen?.GetType().Name ?? "none",
                inLot = ts1?.InLot ?? false,
                neighbourhoodId = neighId,
                lotId = vm != null ? vm.GetGlobalValue(10) : 0,
                activePanel = ts1?.Frontend?.MainPanel != null
                    ? new
                    {
                        mode = ts1.Frontend.MainPanel.Mode.ToString(),
                        open = ts1.Frontend.MainPanel.PanelActive
                    }
                    : null,
                debugOverlay = ts1?.DebugOverlay?.Mode.ToString() ?? "Off",
                loadProgress = FSO.Content.Content.LoadProgress
            },
            vm = vm == null ? null : new
            {
                ready = vm.Ready,
                speed = vm.SpeedMultiplier,
                hz = measuredVmHz,
                tick = vm.Scheduler.CurrentTickID,
                simClock,
                entities = vm.Entities.Count,
                avatars = vm.Context?.ObjectQueries?.Avatars?.Count ?? 0,
                activeSim = ts1?.LotControl?.ActiveEntity?.ToString(),
                simErrorCount = hostSimErrorCount,
                loadErrorCount = vm.LoadErrors.Count
            },
            graphicsMetrics = new
            {
                drawCount = gm.DrawCount,
                primitiveCount = gm.PrimitiveCount,
                spriteCount = gm.SpriteCount,
                targetCount = gm.TargetCount,
                textureCount = gm.TextureCount,
                clearCount = gm.ClearCount,
                pixelShaderCount = gm.PixelShaderCount,
                vertexShaderCount = gm.VertexShaderCount
            },
            lotView = new
            {
                staticSurfaceRebuildsTotal = LotViewDebugHooks.StaticSurfaceRebuilds,
                staticSurfaceRebuildsPerSec = Math.Round(staticRebuildsPerSec, 2),
                wallRecachesTotal = LotViewDebugHooks.WallRecaches,
                wallRecachesPerSec = Math.Round(wallRecachesPerSec, 2),
                floorResetsTotal = LotViewDebugHooks.FloorResets,
                floorResetsPerSec = Math.Round(floorResetsPerSec, 2),
                lightUpdatesTotal = LotViewDebugHooks.LightUpdates,
                lightUpdatesPerSec = Math.Round(lightUpdatesPerSec, 2),
                dirtyDispatchesTotal = LotViewDebugHooks.DirtyDispatches,
                dirtyDispatchesPerSec = Math.Round(dirtyDispatchesPerSec, 2),
                dirtyFlagsByBit = dirtyByBit
            },
            render = world == null ? null : new
            {
                staticSurfaceRebuildsTotal = LotViewDebugHooks.StaticSurfaceRebuilds,
                staticSurfaceRebuildsPerSec = Math.Round(staticRebuildsPerSec, 2),
                staticSurfaceDirty = world.State?.Changes?.StaticSurfaceDirty ?? false,
                dirtyFlags = world.State?.Changes?.Dirty.ToString() ?? "None",
                staticObjects = world.State?.Changes?.StaticObjects?.Count ?? 0,
                dynamicObjects = world.State?.Changes?.DynamicObjects?.Count ?? 0,
                drawImmediate = world.State?.Changes?.DrawImmediate ?? false,
                cameraMode = world.State?.CameraMode.ToString() ?? "unknown",
                zoom = world.State?.Zoom.ToString() ?? "unknown",
                preciseZoom = world.State != null ? Math.Round(world.State.PreciseZoom, 3) : 0.0,
                targetZoom = ts1?.LotControl != null ? Math.Round(ts1.LotControl.TargetZoom, 3) : 0.0,
                rotation = world.State?.Rotation.ToString() ?? "unknown",
                level = world.State?.Level ?? 0,
                lightingMode = WorldConfig.Current.LightingMode
            },
            counters = counterSnapshots
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private void SampleLotViewRatesIfDue()
    {
        double sec = lotViewRateWatch.Elapsed.TotalSeconds;
        if (sec < 1.0) return;

        staticRebuildsPerSec = Math.Max(0, LotViewDebugHooks.StaticSurfaceRebuilds - prevStaticRebuilds) / sec;
        prevStaticRebuilds = LotViewDebugHooks.StaticSurfaceRebuilds;

        wallRecachesPerSec = Math.Max(0, LotViewDebugHooks.WallRecaches - prevWallRecaches) / sec;
        prevWallRecaches = LotViewDebugHooks.WallRecaches;

        floorResetsPerSec = Math.Max(0, LotViewDebugHooks.FloorResets - prevFloorResets) / sec;
        prevFloorResets = LotViewDebugHooks.FloorResets;

        lightUpdatesPerSec = Math.Max(0, LotViewDebugHooks.LightUpdates - prevLightUpdates) / sec;
        prevLightUpdates = LotViewDebugHooks.LightUpdates;

        dirtyDispatchesPerSec = Math.Max(0, LotViewDebugHooks.DirtyDispatches - prevDirtyDispatches) / sec;
        prevDirtyDispatches = LotViewDebugHooks.DirtyDispatches;

        for (int i = 0; i < prevDirtyBitHits.Length; i++)
        {
            long cur = LotViewDebugHooks.DirtyBitHits[i];
            dirtyBitsPerSec[i] = Math.Max(0, cur - prevDirtyBitHits[i]) / sec;
            prevDirtyBitHits[i] = cur;
        }

        lotViewRateWatch.Restart();
    }

    private void SampleCpuPercentIfDue()
    {
        double nowSec = cpuWatch.Elapsed.TotalSeconds;
        if (nowSec - lastCpuSampleSec < 0.25) return;

        TimeSpan cpuNow = SafeGetCpuTime();
        double wallDelta = nowSec - lastCpuSampleSec;
        if (wallDelta > 0.05)
        {
            double cpuDelta = (cpuNow - lastCpuTime).TotalSeconds;
            cpuPercent = (float)Math.Clamp(cpuDelta / (wallDelta * Math.Max(1, Environment.ProcessorCount)) * 100.0, 0.0, 100.0);
        }
        lastCpuTime = cpuNow;
        lastCpuSampleSec = nowSec;
    }

    private static TimeSpan SafeGetCpuTime()
    {
        try { return Process.GetCurrentProcess().TotalProcessorTime; }
        catch { return TimeSpan.Zero; }
    }

    private (double Cur, double Min, double Avg, double P95, double Max, double[] History) SummarizeFrameIntervals()
    {
        if (frameIntervalCount == 0) return (0, 0, 0, 0, 0, []);

        int lastIdx = (frameIntervalIndex - 1 + FrameHistoryCapacity) % FrameHistoryCapacity;
        double cur = frameIntervalMsHistory[lastIdx];

        var ordered = new double[frameIntervalCount];
        var sorted = new double[frameIntervalCount];
        int start = (frameIntervalIndex - frameIntervalCount + FrameHistoryCapacity) % FrameHistoryCapacity;
        double sum = 0;
        for (int i = 0; i < frameIntervalCount; i++)
        {
            double v = Math.Round(frameIntervalMsHistory[(start + i) % FrameHistoryCapacity], 2);
            ordered[i] = v;
            sorted[i] = v;
            sum += v;
        }
        Array.Sort(sorted);
        double min = sorted[0];
        double max = sorted[^1];
        int p95Idx = Math.Clamp((int)Math.Ceiling(0.95 * frameIntervalCount) - 1, 0, frameIntervalCount - 1);
        double p95 = sorted[p95Idx];
        return (cur, min, sum / frameIntervalCount, p95, max, ordered);
    }

    private static (double Avg, double Max) SummarizeDurations(double[] buffer, int count)
    {
        if (count == 0) return (0, 0);
        double sum = 0;
        double max = 0;
        for (int i = 0; i < count; i++)
        {
            double v = buffer[i];
            sum += v;
            if (v > max) max = v;
        }
        return (sum / count, max);
    }
}
#endif
