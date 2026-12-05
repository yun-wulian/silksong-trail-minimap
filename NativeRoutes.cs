using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using TeamCherry.NestedFadeGroup;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace SilksongTrailMinimap;

internal sealed class NativeRoutes(NativeMap mapData, RouteTrail trail) : IDisposable
{
    private static readonly FieldInfo mapManager = RequireField<GameMap>("mapManager");
    private static readonly FieldInfo detailCompass = RequireField<GameMap>("compassIcon");
    private static readonly FieldInfo detailFade = RequireField<InventoryMapManager>("sceneMapFade");
    private static readonly FieldInfo inventoryPane = RequireField<InventoryMapManager>("pane");
    private static readonly FieldInfo wideMap = RequireField<InventoryMapManager>("wideMap");
    private static readonly FieldInfo overviewCompass = RequireField<InventoryWideMap>("compassIcon");
    private static readonly FieldInfo overviewSprite = RequireField<InventoryItemWideMapZone>("sprite");
    private readonly Dictionary<MapZone, bool> visibleZones = new();
    private readonly Dictionary<MapZone, OverviewProjection> overviewZones = new();
    private RouteMesh? detail;
    private RouteMesh? overview;

    private readonly struct OverviewProjection(Rect source, Rect destination)
    {
        public Vector2 Project(Vector2 position) => new(
            Mathf.Lerp(destination.xMin, destination.xMax, Mathf.InverseLerp(source.xMin, source.xMax, position.x)),
            Mathf.Lerp(destination.yMin, destination.yMax, Mathf.InverseLerp(source.yMin, source.yMax, position.y)));
    }

    public void Update(GameMap? map, bool quick, bool inventory, float time, float lifetime)
    {
        if (map == null || trail.Count < 2 || (!quick && !inventory))
        {
            Hide();
            return;
        }

        var manager = (InventoryMapManager)mapManager.GetValue(map);
        var pane = manager ? (InventoryPane)inventoryPane.GetValue(manager) : null;
        bool inventoryMap = inventory && pane && pane.IsPaneActive;
        var fade = inventoryMap ? (NestedFadeGroupBase)detailFade.GetValue(manager) : null;
        float detailOpacity = quick ? 1f : fade ? fade.AlphaTotal : 0f;
        if (detailOpacity > 0.001f && map.gameObject.activeInHierarchy)
        {
            var icon = (GameObject)detailCompass.GetValue(map);
            if (detail == null || !detail.IsAttachedTo(map.transform))
            {
                detail?.Dispose();
                detail = new RouteMesh(map.transform, icon.transform, 55f);
            }
            if (detail.NeedsRedraw(trail, time, lifetime, detailOpacity))
            {
                visibleZones.Clear();
                detail.Draw(trail, point => ProjectDetail(map, point), time, lifetime, detailOpacity);
            }
        }
        else detail?.Hide();

        var wide = inventoryMap && !quick ? (InventoryWideMap)wideMap.GetValue(manager) : null;
        if (wide && wide.gameObject.activeInHierarchy && wide.FadeGroup.AlphaTotal > 0.001f)
        {
            var icon = (Transform)overviewCompass.GetValue(wide);
            if (overview == null || !overview.IsAttachedTo(wide.transform))
            {
                overview?.Dispose();
                overview = new RouteMesh(wide.transform, icon, 69f);
            }
            float opacity = wide.FadeGroup.AlphaTotal;
            if (overview.NeedsRedraw(trail, time, lifetime, opacity))
            {
                ReadOverviewZones(map, wide);
                overview.Draw(trail, ProjectOverview, time, lifetime, opacity);
            }
        }
        else overview?.Hide();
    }

    private Vector2? ProjectDetail(GameMap map, RouteTrail.Point point)
    {
        if (point.Space.UnmappedScene != null) return null;
        MapZone zone = point.Space.Zone;
        if (!visibleZones.TryGetValue(zone, out bool visible))
        {
            visible = mapData.IsZoneVisible(map, zone);
            visibleZones.Add(zone, visible);
        }
        return visible ? point.Position : null;
    }

    private Vector2? ProjectOverview(RouteTrail.Point point) =>
        point.Space.UnmappedScene == null && overviewZones.TryGetValue(point.Space.Zone, out var projection)
            ? projection.Project(point.Position) : null;

    private void ReadOverviewZones(GameMap map, InventoryWideMap wide)
    {
        overviewZones.Clear();
        var transform = wide.transform;
        foreach (var tile in wide.DefaultSelectables)
        {
            if (!tile || !tile.gameObject.activeInHierarchy || !tile.IsUnlocked) continue;
            if (overviewSprite.GetValue(tile) is not SpriteRenderer sprite || !sprite) continue;

            Rect? source = null;
            var eligibleZones = new List<MapZone>();
            foreach (MapZone zone in tile.EnumerateMapZones())
            {
                if (!map.HasAnyMapForZone(zone)) continue;
                Rect bounds = mapData.GetZoneBounds(map, zone);
                if (bounds.width <= 0f || bounds.height <= 0f) continue;
                eligibleZones.Add(zone);
                source = source is Rect prior
                    ? Rect.MinMaxRect(Mathf.Min(prior.xMin, bounds.xMin), Mathf.Min(prior.yMin, bounds.yMin),
                        Mathf.Max(prior.xMax, bounds.xMax), Mathf.Max(prior.yMax, bounds.yMax)) : bounds;
            }
            if (!source.HasValue) continue;

            Vector3 min = transform.InverseTransformPoint(sprite.bounds.min);
            Vector3 max = transform.InverseTransformPoint(sprite.bounds.max);
            var destination = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            foreach (MapZone zone in eligibleZones)
                overviewZones[zone] = new OverviewProjection(source.Value, destination);
        }
    }

    public void Hide()
    {
        detail?.Hide();
        overview?.Hide();
    }

    public void Dispose()
    {
        detail?.Dispose();
        overview?.Dispose();
        detail = overview = null;
    }

    private static FieldInfo RequireField<T>(string name) =>
        typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(T).FullName, name);
}

internal sealed class RouteMesh : IDisposable
{
    private readonly GameObject root;
    private readonly Mesh mesh = new() { name = "Silksong Trail Route" };
    private readonly Material material;
    private readonly VertexHelper vertices = new();
    private readonly RoutePainter painter = new();
    private readonly float scale;
    private float lastTime;
    private float lastLifetime;
    private float lastOpacity;
    private int lastCount = -1;

    public RouteMesh(Transform parent, Transform compass, float unitsToDrawing)
    {
        scale = unitsToDrawing;
        var icon = compass.GetComponentInChildren<Renderer>(true);
        root = new GameObject("Trail route") { layer = icon ? icon.gameObject.layer : compass.gameObject.layer };
        root.transform.SetParent(parent, false);
        root.transform.localPosition = new Vector3(0f, 0f, parent.InverseTransformPoint(compass.position).z + 0.025f);
        root.transform.localScale = new Vector3(1f / scale, 1f / scale, 1f);
        var renderer = root.AddComponent<MeshRenderer>();
        if (icon)
        {
            renderer.sortingLayerID = icon.sortingLayerID;
            renderer.sortingOrder = icon.sortingOrder - 1;
        }
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        renderer.sharedMaterial = material;
        root.AddComponent<MeshFilter>().sharedMesh = mesh;
        mesh.MarkDynamic();
        root.SetActive(false);
    }

    public bool IsAttachedTo(Transform parent) => root && root.transform.parent == parent;

    public bool NeedsRedraw(RouteTrail trail, float time, float lifetime, float opacity) =>
        !root.activeSelf || time != lastTime || lifetime != lastLifetime || opacity != lastOpacity || trail.Count != lastCount;

    public void Draw(RouteTrail trail, Func<RouteTrail.Point, Vector2?> project, float time, float lifetime, float opacity)
    {
        vertices.Clear();
        painter.Paint(vertices, trail, point => project(point) * scale, null, time, lifetime, opacity);
        painter.Texture.Upload(painter.Raster);
        material.mainTexture = painter.Texture.MainTexture;
        vertices.FillMesh(mesh);
        root.SetActive(true);
        lastTime = time;
        lastLifetime = lifetime;
        lastOpacity = opacity;
        lastCount = trail.Count;
    }

    public void Hide()
    {
        if (root) root.SetActive(false);
    }

    public void Dispose()
    {
        vertices.Dispose();
        painter.Dispose();
        UnityEngine.Object.Destroy(root);
        UnityEngine.Object.Destroy(mesh);
        UnityEngine.Object.Destroy(material);
    }
}
