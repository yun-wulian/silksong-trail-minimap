using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongTrailMinimap;

internal sealed class RouteGraphic : MaskableGraphic
{
    private readonly RoutePainter painter = new();
    private Vector2 center;
    private TrailSpace space;
    private float scale;
    private float time;
    private float lifetime;
    private int pointCount;

    public RouteTrail Trail { get; set; } = null!;

    public void SetFrame(Vector2 position, TrailSpace currentSpace, float zoom, float now, float duration)
    {
        if (center == position && space.Equals(currentSpace) && scale == zoom && lifetime == duration
            && pointCount == Trail.Count && now - time < 0.1f) return;
        center = position;
        space = currentSpace;
        scale = zoom;
        time = now;
        lifetime = duration;
        pointCount = Trail.Count;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (Trail == null || scale <= 0f) return;

        Rect rect = rectTransform.rect;
        if (space.UnmappedScene != null) DrawGrid(mesh, rect);
        painter.Paint(mesh, Trail, Project, rect, time, lifetime, 1f);
        DrawDiamond(mesh, 7.5f, RoutePainter.Ink);
        DrawDiamond(mesh, 5.4f, Color.white);
    }

    private Vector2? Project(RouteTrail.Point point) =>
        point.Space.Equals(space) ? (point.Position - center) * scale : null;

    private void DrawGrid(VertexHelper mesh, Rect rect)
    {
        const float step = 26f;
        var tint = new Color32(113, 147, 149, 32);
        float startX = rect.xMin + Mathf.Repeat(-center.x * scale - rect.xMin, step);
        float startY = rect.yMin + Mathf.Repeat(-center.y * scale - rect.yMin, step);
        for (float x = startX; x < rect.xMax; x += step)
            RoutePainter.Quad(mesh, new(x, rect.yMin), new(x, rect.yMax), new(x + 0.7f, rect.yMax), new(x + 0.7f, rect.yMin), tint, tint);
        for (float y = startY; y < rect.yMax; y += step)
            RoutePainter.Quad(mesh, new(rect.xMin, y), new(rect.xMin, y + 0.7f), new(rect.xMax, y + 0.7f), new(rect.xMax, y), tint, tint);
    }

    private static void DrawDiamond(VertexHelper mesh, float radius, Color tint) =>
        RoutePainter.Quad(mesh, new(-radius, 0f), new(0f, radius), new(radius, 0f), new(0f, -radius), tint, tint);
}

internal sealed class RoutePainter
{
    private const float ArrowSpacing = 45f;
    internal static readonly Color Ink = new Color32(9, 16, 21, 255);
    private static readonly Color Gold = new Color32(255, 198, 83, 255);
    private static readonly Color Pale = new Color32(255, 242, 194, 255);
    private readonly List<PaintPoint> points = new();
    private float time;
    private float lifetime;
    private float opacity;

    private readonly struct PaintPoint(Vector2 position, float time, float distance, bool connected)
    {
        public readonly Vector2 Position = position;
        public readonly float Time = time;
        public readonly float Distance = distance;
        public readonly bool Connected = connected;
    }

    public void Paint(VertexHelper mesh, RouteTrail trail, Func<RouteTrail.Point, Vector2?> project,
        Rect? clip, float now, float duration, float alpha)
    {
        time = now;
        lifetime = duration;
        opacity = alpha;
        points.Clear();
        bool previousVisible = false;
        for (int index = 0; index < trail.Count; index++)
        {
            var point = trail[index];
            Vector2? position = project(point);
            if (!position.HasValue)
            {
                previousVisible = false;
                continue;
            }

            bool connected = previousVisible && point.Connected && point.Space.Equals(trail[index - 1].Space);
            float distance = 0f;
            if (connected)
            {
                PaintPoint previous = points[points.Count - 1];
                float length = Vector2.Distance(previous.Position, position.Value);
                if (length < 0.01f) continue;
                distance = previous.Distance + length;
            }
            points.Add(new PaintPoint(position.Value, point.Time, distance, connected));
            previousVisible = true;
        }

        DrawRoute(mesh, clip, 3.6f, Ink);
        DrawRoute(mesh, clip, 2.0f, Gold);
        DrawArrows(mesh, clip);
    }

    private void DrawRoute(VertexHelper mesh, Rect? clip, float halfWidth, Color tint)
    {
        for (int end = 1; end < points.Count; end++)
        {
            if (!TrySegment(end, clip, out Vector2 from, out Vector2 to)) continue;

            Vector2 travel = (to - from).normalized;
            Vector2 normal = new(-travel.y, travel.x);
            Vector2 startOffset = JoinedOffset(end - 1, end - 2, normal, travel, halfWidth);
            Vector2 endOffset = JoinedOffset(end, end + 1, normal, travel, halfWidth);
            Color fromTint = Fade(tint, points[end - 1].Time);
            Color toTint = Fade(tint, points[end].Time);
            Quad(mesh, from - startOffset, from + startOffset, to + endOffset, to - endOffset, fromTint, toTint);
        }
    }

    private Vector2 JoinedOffset(int point, int neighbor, Vector2 normal, Vector2 travel, float width)
    {
        if (neighbor < 0 || neighbor >= points.Count) return normal * width;
        var other = points[neighbor];
        var current = points[point];
        bool incoming = neighbor < point;
        if (!(incoming ? current.Connected : other.Connected)) return normal * width;
        Vector2 adjacent = (incoming ? current.Position - other.Position : other.Position - current.Position).normalized;
        if (Vector2.Dot(travel, adjacent) < -0.75f) return normal * width;
        Vector2 miter = (normal + new Vector2(-adjacent.y, adjacent.x)).normalized;
        return miter * (width / Mathf.Max(0.55f, Vector2.Dot(miter, normal)));
    }

    private void DrawArrows(VertexHelper mesh, Rect? clip)
    {
        for (int end = 1; end < points.Count; end++)
        {
            if (!TrySegment(end, clip, out Vector2 from, out Vector2 to)) continue;
            var a = points[end - 1];
            var b = points[end];
            Vector2 direction = (to - from).normalized;
            Vector2 side = new(-direction.y, direction.x);
            int first = Mathf.FloorToInt(a.Distance / ArrowSpacing) + 1;
            int last = Mathf.FloorToInt(b.Distance / ArrowSpacing);
            for (int index = first; index <= last; index++)
            {
                float fraction = (index * ArrowSpacing - a.Distance) / (b.Distance - a.Distance);
                Vector2 tip = Vector2.LerpUnclamped(from, to, fraction);
                if (clip.HasValue && (tip.sqrMagnitude < 13f * 13f || !clip.Value.Contains(tip))) continue;
                float age = Mathf.LerpUnclamped(a.Time, b.Time, fraction);
                Triangle(mesh, tip + direction * 4f, tip - direction * 5f + side * 6f,
                    tip - direction * 5f - side * 6f, Fade(Ink, age));
                Triangle(mesh, tip + direction * 2f, tip - direction * 3.5f + side * 3.7f,
                    tip - direction * 3.5f - side * 3.7f, Fade(Pale, age));
            }
        }
    }

    private bool TrySegment(int end, Rect? clip, out Vector2 from, out Vector2 to)
    {
        from = points[end - 1].Position;
        to = points[end].Position;
        if (!points[end].Connected) return false;
        if (!clip.HasValue) return true;
        Rect rect = clip.Value;
        const float padding = 10f;
        return Mathf.Max(from.x, to.x) >= rect.xMin - padding && Mathf.Min(from.x, to.x) <= rect.xMax + padding
            && Mathf.Max(from.y, to.y) >= rect.yMin - padding && Mathf.Min(from.y, to.y) <= rect.yMax + padding;
    }

    private Color Fade(Color color, float created)
    {
        float remaining = Mathf.Clamp01(1f - (time - created) / lifetime);
        color.a = Mathf.Sqrt(remaining) * opacity;
        return color;
    }

    private static void Triangle(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Color tint)
    {
        int i = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddTriangle(i, i + 1, i + 2);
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
