using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SilksongTrailMinimap;

internal enum TrailPhase { Update, Sample, MapLookup, Pins, HudLayout, NativeMap, HudMesh, Curve, Raster, Upload }

internal static class TrailPerformance
{
    private static readonly string[] names = Enum.GetNames(typeof(TrailPhase));
    private static readonly long[] current = new long[names.Length], peak = new long[names.Length], slowest = new long[names.Length];
    private static readonly CultureInfo culture = CultureInfo.InvariantCulture;
    private static readonly double msPerTick = 1000d / Stopwatch.Frequency;
    internal static Action<string> Write = null!;
    private static bool active;
    private static long frameStart, windowStart, longest, updateTotal, hudMeshTotal;
    private static int frames, slowFrames, points, minPoints, maxPoints, slowestPoints, gcStart;
    private static int hudPaint, reuse, nativePaint, maxCurve, maxTexels;
    private static long workerCurvePeak, workerRasterPeak, nativeWorkerCurvePeak, nativeWorkerRasterPeak;
    private static string scene = "", mode = "", slowestScene = "", slowestMode = "";

    internal readonly struct Timing : IDisposable
    {
        private readonly TrailPhase phase;
        private readonly long start;
        internal Timing(TrailPhase phase)
        {
            this.phase = phase;
            start = Stopwatch.GetTimestamp();
        }
        public void Dispose()
        {
            if (start != 0) current[(int)phase] += Stopwatch.GetTimestamp() - start;
        }
    }

    internal static Timing Measure(TrailPhase phase) => active ? new Timing(phase) : default;

    // A LateUpdate-to-LateUpdate interval also includes the canvas rebuild after the first LateUpdate.
    internal static void BeginFrame(string room, string mapMode, int pointCount)
    {
        long now = Stopwatch.GetTimestamp();
        if (active)
        {
            FinishFrame(now);
            if (now - windowStart >= 5L * Stopwatch.Frequency) Report(now);
        }
        else
        {
            windowStart = now;
            gcStart = GC.CollectionCount(0);
        }
        active = true;
        frameStart = now;
        scene = room;
        mode = mapMode;
        points = pointCount;
    }

    internal static void CacheHit() { if (active) reuse++; }

    internal static void Uploaded(int texels)
    {
        if (active) maxTexels = Math.Max(maxTexels, texels);
    }

    internal static void WorkerFinished(bool hud, long curveTicks, long rasterTicks, int curvePoints)
    {
        if (!active) return;
        maxCurve = Math.Max(maxCurve, curvePoints);
        if (hud)
        {
            hudPaint++;
            workerCurvePeak = Math.Max(workerCurvePeak, curveTicks);
            workerRasterPeak = Math.Max(workerRasterPeak, rasterTicks);
        }
        else
        {
            nativePaint++;
            nativeWorkerCurvePeak = Math.Max(nativeWorkerCurvePeak, curveTicks);
            nativeWorkerRasterPeak = Math.Max(nativeWorkerRasterPeak, rasterTicks);
        }
    }

    internal static void Stop()
    {
        if (!active) return;
        long now = Stopwatch.GetTimestamp();
        FinishFrame(now);
        Report(now);
        active = false;
    }

    private static void FinishFrame(long now)
    {
        long elapsed = now - frameStart;
        minPoints = frames == 0 ? points : Math.Min(minPoints, points);
        maxPoints = Math.Max(maxPoints, points);
        frames++;
        updateTotal += current[(int)TrailPhase.Update];
        hudMeshTotal += current[(int)TrailPhase.HudMesh];
        if (elapsed * msPerTick >= 33.33) slowFrames++;
        if (elapsed >= longest)
        {
            longest = elapsed;
            slowestPoints = points;
            slowestScene = scene;
            slowestMode = mode;
            Array.Copy(current, slowest, current.Length);
        }
        for (int i = 0; i < current.Length; i++)
        {
            peak[i] = Math.Max(peak[i], current[i]);
            current[i] = 0;
        }
    }

    private static void Report(long now)
    {
        int gc = GC.CollectionCount(0);
        var line = new StringBuilder(450);
        line.AppendFormat(culture, "[TrailPerf] frames={0} frameAvgMs={1:F2} frameMaxMs={2:F2} framesOver33ms={3} points={4}..{5} " +
            "hudPaint={6} hudReuse={7} nativePaint={8} curvePointsMax={9} uploadTexelsMax={10} gc0={11}",
            frames, (now - windowStart) * msPerTick / frames, longest * msPerTick, slowFrames, minPoints, maxPoints,
            hudPaint, reuse, nativePaint, maxCurve, maxTexels, gc - gcStart);
        line.AppendFormat(culture, " updateAvgMs={0:F2} hudMeshAvgMs={1:F2}", updateTotal * msPerTick / frames, hudMeshTotal * msPerTick / frames);
        line.AppendFormat(culture, " workerCurveMaxMs={0:F2} workerRasterMaxMs={1:F2}", workerCurvePeak * msPerTick, workerRasterPeak * msPerTick);
        line.AppendFormat(culture, " nativeWorkerCurveMaxMs={0:F2} nativeWorkerRasterMaxMs={1:F2}", nativeWorkerCurvePeak * msPerTick, nativeWorkerRasterPeak * msPerTick);
        line.Append(" slowestFrame=").Append(slowestScene).Append('/').Append(slowestMode).Append(" points=").Append(slowestPoints);
        AppendTimes(line, " slowestFrameMs", slowest);
        AppendTimes(line, " stageMaxMs", peak);
        Write(line.ToString());
        Array.Clear(peak, 0, peak.Length);
        windowStart = now;
        gcStart = gc;
        longest = updateTotal = hudMeshTotal = workerCurvePeak = workerRasterPeak = 0;
        nativeWorkerCurvePeak = nativeWorkerRasterPeak = 0;
        frames = slowFrames = maxPoints = hudPaint = reuse = nativePaint = maxCurve = maxTexels = 0;
    }

    private static void AppendTimes(StringBuilder line, string label, long[] times)
    {
        line.Append(label).Append('[');
        for (int i = 0; i < times.Length; i++)
        {
            if (i > 0) line.Append(' ');
            line.Append(names[i]).Append('=').Append((times[i] * msPerTick).ToString("F2", culture));
        }
        line.Append(']');
    }
}
