using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GlobalEnums;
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
    private Vector2 bakedCenter;
    private Vector2 requestedCenter;
    private Rect requestedRect;
    private float requestedAt;
    private int resetVersion;
    private bool baked, acceptResult;
    private Task<(long curveTicks, long rasterTicks, int curvePoints)>? pending;
    private ISet<MapZone>? visibleZones;

    public RouteTrail Trail { get; set; } = null!;
    public override Texture mainTexture => painter.Texture.MainTexture;

    public void SetVisibleZones(ISet<MapZone>? zones)
    {
        visibleZones = zones;
        Invalidate();
    }

    public void SetFrame(Vector2 position, TrailSpace currentSpace, float zoom, float now, float duration)
    {
        bool changed = center != position || pointCount != Trail.Count;
        if (!space.Equals(currentSpace) || scale != zoom || lifetime != duration || now < time || resetVersion != Trail.ResetVersion)
            Invalidate();
        center = position;
        space = currentSpace;
        scale = zoom;
        time = now;
        lifetime = duration;
        pointCount = Trail.Count;
        resetVersion = Trail.ResetVersion;
        if (changed || (pending == null && pointCount >= 2 && NeedsBake())) SetVerticesDirty();
    }

    private void Update()
    {
        // Sampling may be paused while the last gameplay frame is still on screen.
        if (pending?.IsCompleted == true) SetVerticesDirty();
    }

    private void Invalidate()
    {
        baked = acceptResult = false;
        SetVerticesDirty();
    }

    private bool NeedsBake()
    {
        if (!baked) return true;
        float moved = ((center - requestedCenter) * scale).sqrMagnitude;
        float interval = moved > 9f ? 1f / 30f : moved > 0.0001f ? 0.06f : 0.4f;
        return time - requestedAt >= interval;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        using var meshTiming = TrailPerformance.Measure(TrailPhase.HudMesh);
        mesh.Clear();
        if (Trail == null) return;
        Rect rect = rectTransform.rect;
        bool drawable = Trail.Count >= 2 && Trail.ResetVersion == resetVersion && scale > 0f && rect.width > 0f && rect.height > 0f;
        if (!drawable || requestedRect != rect) baked = acceptResult = false;
        bool uploaded = false;
        if (pending?.IsCompleted == true)
        {
            var finished = pending;
            pending = null;
            var stats = finished.GetAwaiter().GetResult();
            TrailPerformance.WorkerFinished(stats.curveTicks, stats.rasterTicks, stats.curvePoints);
            if (acceptResult)
            {
                painter.Texture.Upload(painter.Raster);
                canvasRenderer.SetTexture(mainTexture);
                bakedCenter = requestedCenter;
                baked = uploaded = true;
            }
        }
        if (!drawable) return;
        if (pending == null && NeedsBake())
        {
            // Project into private storage before yielding ownership to the worker.
            Rect padded = Rect.MinMaxRect(rect.xMin - 16f, rect.yMin - 16f, rect.xMax + 16f, rect.yMax + 16f);
            painter.Capture(Trail, Project, padded, time, lifetime, 1f);
            requestedAt = time;
            requestedCenter = center;
            requestedRect = rect;
            acceptResult = true;
            pending = Task.Run(painter.BakeCaptured);
        }
        if (baked)
        {
            painter.Texture.AddQuad(mesh, (bakedCenter - center) * scale);
            if (!uploaded) TrailPerformance.CacheHit();
        }
    }

    protected override void OnDestroy()
    {
        // The final CPU-only bake may finish after the view goes away.
        if (pending != null)
            pending.ContinueWith(task => Debug.LogException(task.Exception!.GetBaseException()), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.FromCurrentSynchronizationContext());
        painter.Dispose();
        base.OnDestroy();
    }

    private Vector2? Project(RouteTrail.Point point)
    {
        bool visible = space.UnmappedScene != null ? point.Space.Equals(space)
            : point.Space.UnmappedScene == null && visibleZones?.Contains(point.Space.Zone) == true;
        return visible ? (point.Position - center) * scale : null;
    }

}

internal sealed class UnmappedGridGraphic : MaskableGraphic
{
    private Vector2 offset;

    public void SetOffset(Vector2 value)
    {
        if (offset == value) return;
        offset = value;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        Rect rect = rectTransform.rect;
        const float step = 26f;
        var tint = new Color32(113, 147, 149, 32);
        float startX = rect.xMin + Mathf.Repeat(offset.x - rect.xMin, step);
        float startY = rect.yMin + Mathf.Repeat(offset.y - rect.yMin, step);
        for (float x = startX; x < rect.xMax; x += step)
            RoutePainter.Quad(mesh, new(x, rect.yMin), new(x, rect.yMax), new(x + 0.7f, rect.yMax), new(x + 0.7f, rect.yMin), tint, tint);
        for (float y = startY; y < rect.yMax; y += step)
            RoutePainter.Quad(mesh, new(rect.xMin, y), new(rect.xMin, y + 0.7f), new(rect.xMax, y + 0.7f), new(rect.xMax, y), tint, tint);
    }

}

internal sealed class PlayerMarkerGraphic : MaskableGraphic
{
    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        float radius = rectTransform.rect.width * 0.5f;
        DrawDiamond(mesh, radius, RoutePainter.Ink);
        DrawDiamond(mesh, radius * 0.72f, Color.white);
    }

    private static void DrawDiamond(VertexHelper mesh, float radius, Color tint) =>
        RoutePainter.Quad(mesh, new(-radius, 0f), new(0f, radius), new(radius, 0f), new(0f, -radius), tint, tint);
}
