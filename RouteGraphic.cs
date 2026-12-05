using System;
using System.Collections.Generic;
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
    private Rect bakedRect;
    private float bakedAt;
    private bool baked;
    private ISet<MapZone>? visibleZones;

    public RouteTrail Trail { get; set; } = null!;
    public override Texture mainTexture => painter.Raster.MainTexture;

    public void SetVisibleZones(ISet<MapZone>? zones)
    {
        visibleZones = zones;
        baked = false;
        SetVerticesDirty();
    }

    public void SetFrame(Vector2 position, TrailSpace currentSpace, float zoom, float now, float duration)
    {
        if (center == position && space.Equals(currentSpace) && scale == zoom && lifetime == duration
            && pointCount == Trail.Count && now - time < 0.1f) return;
        if (!space.Equals(currentSpace) || scale != zoom || lifetime != duration || now < time || Trail.Count < 2) baked = false;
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
        using var meshTiming = TrailPerformance.Measure(TrailPhase.HudMesh);
        mesh.Clear();
        if (Trail == null || scale <= 0f) return;

        Rect rect = rectTransform.rect;
        if (Trail.Count < 2) { baked = false; return; }
        Vector2 scroll = (bakedCenter - center) * scale;
        if (baked && bakedRect == rect && time - bakedAt < 0.06f && scroll.sqrMagnitude <= 9f)
        {
            painter.Raster.AddQuad(mesh, scroll);
            TrailPerformance.CacheHit();
            return;
        }
        // Slide the cached quad with the map between texture updates. The extra border covers that motion.
        Rect padded = Rect.MinMaxRect(rect.xMin - 4f, rect.yMin - 4f, rect.xMax + 4f, rect.yMax + 4f);
        painter.Paint(mesh, Trail, Project, padded, time, lifetime, 1f);
        painter.Raster.Upload();
        canvasRenderer.SetTexture(mainTexture);
        bakedCenter = center;
        bakedAt = time;
        bakedRect = rect;
        baked = true;
    }

    protected override void OnDestroy()
    {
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
