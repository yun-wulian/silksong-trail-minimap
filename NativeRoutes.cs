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
        if (!map.gameObject.activeInHierarchy) detailOpacity = 0f;
        if (detailOpacity > 0.001f && (detail == null || !detail.IsAttachedTo(map.transform)))
        {
            var icon = (GameObject)detailCompass.GetValue(map);
            detail?.Dispose();
            detail = new RouteMesh(map.transform, icon.transform, 55f);
        }
        if ((quick || inventoryMap) && detail != null && detail.IsAttachedTo(map.transform))
        {
            detail.Update(trail, time, lifetime, detailOpacity);
            if (detail.NeedsBake)
            {
                visibleZones.Clear();
                detail.StartBake(trail, point => ProjectDetail(map, point));
            }
        }
        else detail?.Hide();

        var wide = inventoryMap && !quick ? (InventoryWideMap)wideMap.GetValue(manager) : null;
        float wideOpacity = wide && wide.gameObject.activeInHierarchy ? wide.FadeGroup.AlphaTotal : 0f;
        if (wideOpacity > 0.001f && (overview == null || !overview.IsAttachedTo(wide!.transform)))
        {
            var icon = (Transform)overviewCompass.GetValue(wide);
            overview?.Dispose();
            overview = new RouteMesh(wide!.transform, icon, 69f);
        }
        if (wide && overview != null && overview.IsAttachedTo(wide.transform))
        {
            overview.Update(trail, time, lifetime, wideOpacity);
            if (overview.NeedsBake)
            {
                ReadOverviewZones(map, wide);
                overview.StartBake(trail, ProjectOverview);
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
    private (int count, int reset, float time, float lifetime) snapshot;
    private bool captured, published;
    private float alpha = -1f;
    public bool NeedsBake => !captured && !painter.Busy && alpha > 0.001f;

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

    public void Update(RouteTrail trail, float time, float lifetime, float opacity)
    {
        var next = (trail.Count, trail.ResetVersion, time, lifetime);
        if (snapshot != next)
        {
            captured = published = false;
            snapshot = next;
        }
        if (painter.FinishBake(captured))
        {
            vertices.Clear();
            painter.Texture.AddQuad(vertices, Vector2.zero);
            vertices.FillMesh(mesh);
            material.mainTexture = painter.Texture.MainTexture;
            published = true;
        }
        if (alpha != opacity)
        {
            alpha = opacity;
            material.color = new Color(1f, 1f, 1f, alpha);
        }
        bool visible = published && alpha > 0.001f;
        if (root.activeSelf != visible) root.SetActive(visible);
    }

    public void StartBake(RouteTrail trail, Func<RouteTrail.Point, Vector2?> project)
    {
        painter.StartBake(trail, point => project(point) * scale, null, snapshot.time, snapshot.lifetime);
        captured = true;
    }

    public void Hide()
    {
        captured = published = false;
        painter.FinishBake(false);
        if (root && root.activeSelf) root.SetActive(false);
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
