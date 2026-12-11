using System.Threading;

namespace FSO.Common.Utils
{
    /// <summary>
    /// SPEC-BETA2 stutter diagnostics (instrumentation only — no render/simulation behavior change).
    /// Accumulates the cost of synchronous texture decode/upload work and the static-layer
    /// rebuild/redraw activity of the current frame so the Android host can attribute each frame
    /// over the adaptive hitch threshold — max(33.34 ms, frame budget × 1.5), i.e. 50 ms at the
    /// 30 Hz budget (DayframeHitch log line) — to a likely cause.
    /// Accumulation counters are Interlocked longs fed with Stopwatch.GetTimestamp() deltas,
    /// so the instrumented hot paths perform no allocations. They are read+reset by the host
    /// at every hitch (for a "since last hitch" attribution) and at every perf window emit.
    /// SPEC-BETA2: all probes are gated by <see cref="Enabled"/> (volatile, default false,
    /// armed once by the Android host in DayframeMobileGame.PrepareEnvironment). Desktop runs
    /// stay completely uninstrumented — callers skip even the timestamp reads when disabled.
    /// </summary>
    public static class HitchProbeMetrics
    {
        /// <summary>
        /// Master switch for every probe in this class. Volatile so the host thread can arm it
        /// during boot while the game thread reads it lock-free. Default false.
        /// </summary>
        public static volatile bool Enabled;

        private static long _TextureOps;
        private static long _TextureTicks;

        /// <summary>
        /// Records one completed synchronous texture operation (an upload batch from
        /// TextureUtils.UploadTexData, or a main-thread decode via AssetStreaming's
        /// non-streaming branch) with its duration in Stopwatch ticks. No-op when disabled.
        /// </summary>
        public static void AddTextureWork(long durationTicks)
        {
            if (!Enabled) return;
            Interlocked.Add(ref _TextureTicks, durationTicks);
            Interlocked.Increment(ref _TextureOps);
        }

        /// <summary>Reads and resets the accumulated texture operation count (per hitch read / per window).</summary>
        public static long TakeTextureOps()
        {
            if (!Enabled) return 0;
            return Interlocked.Exchange(ref _TextureOps, 0);
        }

        /// <summary>Reads and resets the accumulated texture work duration in Stopwatch ticks.</summary>
        public static long TakeTextureTicks()
        {
            if (!Enabled) return 0;
            return Interlocked.Exchange(ref _TextureTicks, 0);
        }

        /// <summary>
        /// Static-layer rebuild/redraw events within the current frame. Main game thread only
        /// (world update/draw paths), so a plain int write is sufficient. Incremented at:
        /// WorldPlatform2D.RecacheWalls, the WorldStatic static-surface rebuild, world
        /// scroll/zoom invalidation, and cleared offscreen PPX depth target switches.
        /// </summary>
        public static int StaticEventsThisFrame;

        public static void NoteStaticEvent()
        {
            if (Enabled) StaticEventsThisFrame++;
        }

        public static void ResetStaticEvents()
        {
            StaticEventsThisFrame = 0;
        }
    }
}
