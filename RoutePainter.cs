using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongTrailMinimap;

internal sealed class RoutePainter : IDisposable
{
    internal static readonly Color Ink = new Color32(9, 16, 21, 255);
    private static readonly Color Copper = new Color32(219, 150, 105, 255);
    private static readonly Color Aqua = new Color32(113, 239, 219, 255);
    private static readonly Color Cream = new Color32(255, 240, 189, 255);
    private const float DashPeriod = 11f;
    private readonly List<Point> projected = new(), simplified = new(), curve = new();
    private readonly Stack<Vector2Int> spans = new();
    private readonly List<bool> keep = new();
    private readonly List<(Vector2 position, Vector2 direction, float time, float distance)> arrows = new();
    private readonly RouteRaster raster = new();
    internal readonly RouteTexture Texture = new();
    private Rect? clip;
    private float now, newest, lifetime;
    private bool hud;
    private Task<(long curveTicks, long rasterTicks, int curvePoints)>? pending;
    internal bool Busy => pending != null;
    internal bool Ready => pending?.IsCompleted == true;

    private readonly struct Point(Vector2 position, float time, int run, float distance = 0f)
    {
        public readonly Vector2 Position = position;
        public readonly float Time = time;
        public readonly int Run = run;
        public readonly float Distance = distance;
    }

    // Copy only projected values. Painting never reads the live trail, map or camera.
    internal void StartBake(RouteTrail trail, Func<RouteTrail.Point, Vector2?> project,
        Rect? clip, float time, float duration)
    {
        if (Busy) throw new InvalidOperationException("The previous route snapshot is still in use.");
        this.clip = clip;
        hud = clip.HasValue;
        now = time;
        lifetime = duration;
        projected.Clear();
        if (trail.Count >= 2 && duration > 0f)
        {
            using var capture = TrailPerformance.Measure(TrailPhase.Curve);
            newest = trail[trail.Count - 1].Time;
            ReadPath(trail, project);
        }
        pending = Task.Run(BakeCaptured);
    }

    internal bool FinishBake(bool publish)
    {
        if (pending?.IsCompleted != true) return false;
        var finished = pending;
        pending = null;
        var stats = finished.GetAwaiter().GetResult();
        TrailPerformance.WorkerFinished(hud, stats.curveTicks, stats.rasterTicks, stats.curvePoints);
        if (publish) Texture.Upload(raster);
        return publish;
    }

    private (long curveTicks, long rasterTicks, int curvePoints) BakeCaptured()
    {
        long start = Stopwatch.GetTimestamp();
        MakeCurve();
        long shaped = Stopwatch.GetTimestamp();
        Rasterize();
        return (shaped - start, Stopwatch.GetTimestamp() - shaped, curve.Count);
    }

    private void MakeCurve()
    {
        SimplifyPath();
        BuildCurve();
    }

    private void Rasterize()
    {
        raster.Begin(default);
        if (curve.Count < 2) return;
        Vector2 min = curve[0].Position, max = min;
        foreach (Point p in curve)
        {
            min = Vector2.Min(min, p.Position);
            max = Vector2.Max(max, p.Position);
        }
        min -= Vector2.one * 7f;
        max += Vector2.one * 7f;
        if (clip is Rect rect) { min = Vector2.Max(min, rect.min); max = Vector2.Min(max, rect.max); }
        if (max.x <= min.x || max.y <= min.y) return;
        raster.Begin(Rect.MinMaxRect(min.x, min.y, max.x, max.y));
        arrows.Clear();
        for (int i = 1; i < curve.Count; i++)
        {
            Point a = curve[i - 1], b = curve[i];
            if (a.Run != b.Run) continue;
            if (Mathf.Max(a.Position.x, b.Position.x) < min.x - 6f || Mathf.Min(a.Position.x, b.Position.x) > max.x + 6f
                || Mathf.Max(a.Position.y, b.Position.y) < min.y - 6f || Mathf.Min(a.Position.y, b.Position.y) > max.y + 6f) continue;
            PaintSegment(a, b);
            float spacing = hud ? 58f : 42f;
            float mark = (Mathf.Floor(a.Distance / spacing) + 1f) * spacing;
            if (newest - b.Time > 8f || (hud && b.Distance - a.Distance < 8f) || mark > b.Distance) continue;
            float t = (mark - a.Distance) / (b.Distance - a.Distance);
            Vector2 position = Vector2.LerpUnclamped(a.Position, b.Position, t);
            if (hud && position.sqrMagnitude < 17f * 17f) continue;
            arrows.Add((position, (b.Position - a.Position).normalized, Mathf.LerpUnclamped(a.Time, b.Time, t), mark));
        }
        for (int i = 0; i < arrows.Count; i++)
        {
            var arrow = arrows[i];
            var body = BrushAt(arrow.time, arrow.distance);
            var brush = new RouteRaster.Brush(0.58f, body.Color, body.Alpha, body.Density);
            Vector2 side = Normal(arrow.direction) * 2.2f;
            Vector2 back = arrow.position - arrow.direction * 2.1f;
            Vector2 tip = arrow.position + arrow.direction * 1.5f;
            raster.Stroke(back - side, tip, brush, brush, -1 - i, 0f, 4f, arrow.time, arrow.time, true);
            raster.Stroke(tip, back + side, brush, brush, -1 - i, 4f, 4f, arrow.time, arrow.time, true);
        }
    }

    private void ReadPath(RouteTrail trail, Func<RouteTrail.Point, Vector2?> project)
    {
        int run = 0;
        bool connected = false;
        for (int index = 0; index < trail.Count; index++)
        {
            var point = trail[index];
            Vector2? position = project(point);
            if (!position.HasValue)
            {
                connected = false;
                continue;
            }
            if (!connected || !point.Connected || !point.Space.Equals(trail[index - 1].Space)) run++;
            var previous = projected.Count == 0 ? default : projected[projected.Count - 1];
            if (previous.Run != run || (position.Value - previous.Position).sqrMagnitude >= 0.0001f)
                projected.Add(new Point(position.Value, point.Time, run));
            connected = true;
        }
    }

    private void SimplifyPath()
    {
        // Work in drawing units so small positional jitter stays small at every map zoom.
        simplified.Clear();
        keep.Clear();
        for (int i = 0; i < projected.Count; i++) keep.Add(false);
        int first = 0;
        while (first < projected.Count)
        {
            int last = first;
            while (last + 1 < projected.Count && projected[last + 1].Run == projected[first].Run) last++;
            keep[first] = keep[last] = true;
            spans.Push(new Vector2Int(first, last));
            while (spans.Count > 0)
            {
                Vector2Int span = spans.Pop();
                int pivot = FindPivot(span.x, span.y);
                if (pivot < 0) continue;
                keep[pivot] = true;
                spans.Push(new Vector2Int(span.x, pivot));
                spans.Push(new Vector2Int(pivot, span.y));
            }
            for (int i = first; i <= last; i++)
                if (keep[i]) simplified.Add(projected[i]);
            first = last + 1;
        }
    }

    private int FindPivot(int first, int last)
    {
        if (last - first < 2) return -1;

        var a = projected[first];
        var b = projected[last];
        Vector2 delta = b.Position - a.Position;
        float length = delta.magnitude;
        Vector2 direction = length > 0.0001f ? delta / length : Vector2.zero;
        float tolerance = hud ? 0.8f : 0.55f;
        float best = 1f;
        int pivot = -1;
        int farthest = first;
        float progress = 0f;
        for (int i = first + 1; i < last; i++)
        {
            var sample = projected[i];
            Vector2 offset = sample.Position - a.Position;
            float along = Mathf.Clamp(Vector2.Dot(offset, direction), 0f, length);
            float spatialError = (offset - direction * along).magnitude / tolerance;
            if (spatialError > best)
            {
                pivot = i;
                best = spatialError;
            }

            // Even a collinear retrace must retain the point where it changes direction.
            float backwards = (progress - along) / (tolerance * 2f);
            if (backwards > best)
            {
                pivot = farthest;
                best = backwards;
            }
            if (along > progress)
            {
                progress = along;
                farthest = i;
            }

            // Preserve timing where a pause or speed change would move the active color transition.
            if (length <= tolerance || newest - sample.Time > 12f) continue;
            float estimatedTime = Mathf.Lerp(a.Time, b.Time, along / length);
            float timeError = Mathf.Abs(estimatedTime - sample.Time) / 0.65f;
            if (timeError > best)
            {
                pivot = i;
                best = timeError;
            }
        }
        return pivot;
    }

    private void BuildCurve()
    {
        curve.Clear();
        for (int i = 0; i < simplified.Count; i++)
        {
            var b = simplified[i];
            if (i == 0 || simplified[i - 1].Run != b.Run)
            {
                curve.Add(b);
                continue;
            }
            var a = simplified[i - 1];
            Vector2 chord = b.Position - a.Position;
            float length = chord.magnitude;
            if (length < 0.001f) continue;
            Vector2 first = chord / 3f, last = first;
            if (i >= 2 && simplified[i - 2].Run == a.Run)
                first = Handle(a.Position - simplified[i - 2].Position, chord, chord);
            if (i + 1 < simplified.Count && simplified[i + 1].Run == b.Run)
                last = Handle(chord, simplified[i + 1].Position - b.Position, chord);
            Flatten(a.Position, a.Position + first, b.Position - last, b.Position, a.Time, b.Time, b.Run, 0);
        }
    }

    // Centripetal Catmull–Rom derivative at a knot, expressed as a cubic Bézier handle.
    // Scale the whole handle so both adjoining segments keep the same tangent direction.
    private Vector2 Handle(Vector2 incoming, Vector2 outgoing, Vector2 chord)
    {
        float h0 = Mathf.Sqrt(incoming.magnitude), h1 = Mathf.Sqrt(outgoing.magnitude);
        if (h0 * h1 < 0.00001f || Vector2.Dot(incoming.normalized, outgoing.normalized) < -0.85f)
            return Vector2.zero;
        float length = chord.magnitude;
        Vector2 derivative = (incoming * (h1 / h0) + outgoing * (h0 / h1)) / (h0 + h1);
        Vector2 handle = derivative * (Mathf.Sqrt(length) / 3f);
        float projection = Vector2.Dot(handle, chord / length);
        if (projection <= 0f) return Vector2.zero;
        float lateral = Mathf.Abs(Vector2.Dot(handle, Normal(chord / length)));
        float factor = Mathf.Min(1f, (length / 3f) / Mathf.Max(projection, 0.0001f));
        factor = Mathf.Min(factor, (hud ? 1f : 0.7f) / Mathf.Max(lateral, 0.0001f));
        return handle * factor;
    }

    private void Flatten(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float start, float end, int run, int depth)
    {
        Vector2 normal = Normal((d - a).normalized);
        float deviation = Mathf.Max(Mathf.Abs(Vector2.Dot(b - a, normal)), Mathf.Abs(Vector2.Dot(c - a, normal)));
        if (deviation <= 0.10f || depth >= 8)
        {
            var previous = curve[curve.Count - 1];
            float length = Vector2.Distance(previous.Position, d);
            if (length >= 0.001f) curve.Add(new Point(d, end, run, previous.Distance + length));
            return;
        }
        Vector2 ab = (a + b) * 0.5f, bc = (b + c) * 0.5f, cd = (c + d) * 0.5f;
        Vector2 left = (ab + bc) * 0.5f, right = (bc + cd) * 0.5f, mid = (left + right) * 0.5f;
        float time = (start + end) * 0.5f;
        Flatten(a, ab, left, mid, start, time, run, depth + 1);
        Flatten(mid, right, cd, d, time, end, run, depth + 1);
    }

    private void PaintSegment(Point a, Point b)
    {
        float length = b.Distance - a.Distance;
        float t = 0f;
        var start = BrushAt(a.Time, a.Distance);
        while (t < 1f)
        {
            float distance = a.Distance + length * t;
            float next = 1f;
            // Put samples directly at the dash knots and across the time gradient.
            if (newest - Mathf.LerpUnclamped(a.Time, b.Time, t) > 7.4f)
            {
                float phase = Mathf.Repeat(distance + 0.0005f, DashPeriod);
                float knot = phase < 1.2f ? 1.2f : phase < 6.6f ? 6.6f : phase < 8f ? 8f : DashPeriod;
                next = Mathf.Min(1f, t + (knot - phase + 0.0005f) / length);
            }
            // Bounded brush segments keep diagonal raster work proportional to route length.
            next = Mathf.Min(next, t + 8f / length);
            if (b.Time > a.Time && newest - b.Time < 12f)
                next = Mathf.Min(next, t + 0.65f / (b.Time - a.Time));
            next = Mathf.Clamp(next, Mathf.Min(1f, t + 0.00001f), 1f);
            float timeA = Mathf.LerpUnclamped(a.Time, b.Time, t), timeB = Mathf.LerpUnclamped(a.Time, b.Time, next);
            var end = BrushAt(timeB, a.Distance + length * next);
            raster.Stroke(Vector2.LerpUnclamped(a.Position, b.Position, t), Vector2.LerpUnclamped(a.Position, b.Position, next),
                start, end, a.Run, distance, length * (next - t), timeA, timeB);
            start = end;
            t = next;
        }
    }

    private RouteRaster.Brush BrushAt(float created, float distance)
    {
        float age = newest - created;
        float history = Ease(7.4f, 11.6f, age);
        float lead = 1f - Ease(1f, 3.7f, age);
        Color tint = Color.Lerp(Color.Lerp(Aqua, Copper, history), Cream, lead);
        float radius = hud ? Mathf.Lerp(1.68f, 0.72f, history) + 0.42f * lead
            : Mathf.Lerp(1.325f, 0.9f, history) + 0.35f * lead;
        float phase = Mathf.Repeat(distance, DashPeriod);
        float dash = Ease(0f, 1.2f, phase) * (1f - Ease(6.6f, 8f, phase));
        float alpha = Mathf.Sqrt(Mathf.Clamp01(1f - (now - created) / lifetime)) * Mathf.Lerp(1f, 0.76f, history);
        if (hud) alpha *= Mathf.Lerp(1f, 0.65f, Ease(12f, 32f, age));
        return new RouteRaster.Brush(radius, tint, alpha, Mathf.Lerp(1f, dash, history));
    }

    private static float Ease(float start, float end, float value)
    {
        float t = Mathf.InverseLerp(start, end, value);
        return t * t * (3f - 2f * t);
    }

    private static Vector2 Normal(Vector2 direction) => new(-direction.y, direction.x);

    public void Dispose()
    {
        if (pending != null)
            pending.ContinueWith(task => UnityEngine.Debug.LogException(task.Exception!.GetBaseException()), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.FromCurrentSynchronizationContext());
        Texture.Dispose();
    }

    internal static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color left, Color right)
    {
        int i = mesh.currentVertCount;
        mesh.AddVert(a, left, Vector2.zero);
        mesh.AddVert(b, left, Vector2.zero);
        mesh.AddVert(c, right, Vector2.zero);
        mesh.AddVert(d, right, Vector2.zero);
        mesh.AddTriangle(i, i + 1, i + 2);
        mesh.AddTriangle(i, i + 2, i + 3);
    }
}
