using System.Collections.Generic;
using static SilksongTrailMinimap.MinimapShell;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongTrailMinimap;

internal sealed class MinimapView
{
    private readonly RectTransform panel;
    private readonly Canvas hudLayer;
    private bool hasFrame;
    private readonly RectTransform mapLayer;
    private readonly RectTransform pinLayer;
    private readonly MinimapShell shell;
    private readonly RouteGraphic route;
    private readonly UnmappedGridGraphic grid;
    private readonly PlayerMarkerGraphic player;
    private readonly CanvasGroup routeOpacity;
    private readonly CanvasGroup playerOpacity;
    private readonly CanvasGroup pinOpacity;
    private readonly List<RoomGraphic> roomViews = new();
    private readonly List<Image> pinViews = new();
    private IReadOnlyList<NativeMap.Room> rooms = System.Array.Empty<NativeMap.Room>();

    public Canvas Canvas { get; }
    public bool IsAlive => panel;

    public MinimapView(Canvas canvas, RouteTrail trail)
    {
        Canvas = canvas;
        panel = CreateRect("Trail Minimap", canvas.transform);
        panel.SetAsFirstSibling();
        panel.gameObject.SetActive(false);
        hudLayer = panel.gameObject.AddComponent<Canvas>();
        panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one;
        shell = new MinimapShell(panel);
        var viewport = shell.Viewport;

        mapLayer = CreateRect("Map rooms", shell.Surface);
        grid = CreateRect("Unmapped grid", shell.Surface).gameObject.AddComponent<UnmappedGridGraphic>();
        Fill(grid.rectTransform);
        grid.raycastTarget = false;
        route = CreateRect("Route", viewport).gameObject.AddComponent<RouteGraphic>();
        routeOpacity = route.gameObject.AddComponent<CanvasGroup>();
        Fill(route.rectTransform);
        route.raycastTarget = false;
        route.Trail = trail;

        pinLayer = CreateRect("Map icons", viewport);
        pinOpacity = pinLayer.gameObject.AddComponent<CanvasGroup>();
        player = CreateRect("Player", viewport).gameObject.AddComponent<PlayerMarkerGraphic>();
        playerOpacity = player.gameObject.AddComponent<CanvasGroup>();
        player.raycastTarget = false;
    }

    public void SortBehind(Renderer health)
    {
        if (!hudLayer.isActiveAndEnabled) return;
        if (!hudLayer.overrideSorting) hudLayer.overrideSorting = true;
        if (hudLayer.sortingLayerID != health.sortingLayerID) hudLayer.sortingLayerID = health.sortingLayerID;
        int order = health.sortingOrder - 1;
        if (hudLayer.sortingOrder != order) hudLayer.sortingOrder = order;
    }

    public void SetMap(NativeMap? native)
    {
        rooms = native != null ? native.Rooms : System.Array.Empty<NativeMap.Room>();
        route.SetVisibleZones(native?.VisibleZones);
    }

    private void ShowRooms(Rect visibleBounds)
    {
        int used = 0;
        for (int index = 0; index < rooms.Count; index++)
        {
            var room = rooms[index];
            if (!visibleBounds.Overlaps(room.Bounds)) continue;
            if (used == roomViews.Count)
            {
                var graphic = CreateRect("Room", mapLayer).gameObject.AddComponent<RoomGraphic>();
                graphic.raycastTarget = false;
                roomViews.Add(graphic);
            }
            var view = roomViews[used++];
            view.SetRoom(room);
            view.gameObject.SetActive(true);
        }
        for (int index = used; index < roomViews.Count; index++)
            roomViews[index].gameObject.SetActive(false);
    }

    public void Show(Vector2 position, TrailSpace space, float height, float widthPercent, float opacity, float trailAlpha, float markerAlpha,
        float time, float lifetime, IReadOnlyList<MinimapPin> icons)
    {
        var screen = ((RectTransform)Canvas.transform).rect;
        float availableWidth = Mathf.Min(screen.width, screen.height * (16f / 9f));
        float diameter = availableWidth * widthPercent * 0.01f;
        var size = Vector2.one * diameter;
        if (panel.sizeDelta != size) panel.sizeDelta = size;
        float margin = Mathf.Min(screen.width, screen.height) * 0.018f;
        panel.anchoredPosition = new Vector2(-margin, -margin);

        var projection = new MinimapProjection(position, diameter * Aperture, height);
        mapLayer.gameObject.SetActive(space.UnmappedScene == null);
        mapLayer.localScale = new Vector3(projection.Scale, projection.Scale, 1f);
        mapLayer.anchoredPosition = projection.Point(Vector2.zero);
        if (space.UnmappedScene == null) ShowRooms(projection.MapBounds);
        grid.gameObject.SetActive(space.UnmappedScene != null);
        if (space.UnmappedScene != null) grid.SetOffset(mapLayer.anchoredPosition);
        player.rectTransform.sizeDelta = Vector2.one * (projection.Diameter * 0.053f);
        ShowPins(projection, icons);
        route.SetFrame(position, space, projection.Scale, time, lifetime);
        hasFrame = true;
        ShowLastFrame(opacity, trailAlpha, markerAlpha);
    }

    public void ShowLastFrame(float opacity, float trailAlpha, float markerAlpha)
    {
        if (!hasFrame) return;
        SetOpacity(pinOpacity, opacity);
        SetOpacity(routeOpacity, trailAlpha);
        SetOpacity(playerOpacity, markerAlpha);
        shell.Show(opacity);
    }

    private void ShowPins(MinimapProjection projection, IReadOnlyList<MinimapPin> icons)
    {
        int used = 0;
        for (int index = 0; index < icons.Count; index++)
        {
            var icon = icons[index];
            if (!icon.Sprite) continue;
            Vector2 offset = projection.Point(icon.Position);
            float diameter = projection.IconDiameter(icon.Size);
            if (!projection.Intersects(offset, diameter)) continue;

            if (used == pinViews.Count)
            {
                var image = CreateRect("Map icon", pinLayer).gameObject.AddComponent<Image>();
                image.preserveAspect = true;
                image.raycastTarget = false;
                pinViews.Add(image);
            }
            var view = pinViews[used++];
            if (view.sprite != icon.Sprite) view.sprite = icon.Sprite;
            if (view.color != icon.Color) view.color = icon.Color;
            view.rectTransform.sizeDelta = Vector2.one * diameter;
            view.rectTransform.anchoredPosition = offset;
            view.gameObject.SetActive(true);
        }

        for (int index = used; index < pinViews.Count; index++) pinViews[index].gameObject.SetActive(false);
    }

    public void Hide(bool immediate = false)
    {
        if (immediate) hasFrame = false;
        shell.Hide(immediate);
    }

    public void InvalidateTrail() => route.SetVerticesDirty();

    public void Dispose()
    {
        if (panel) Object.Destroy(panel.gameObject);
        shell.Dispose();
    }
}

internal sealed class RoomGraphic : MaskableGraphic
{
    private NativeMap.Room room;
    private Vector2[] vertices = System.Array.Empty<Vector2>();
    private Vector2[] uv = System.Array.Empty<Vector2>();
    private ushort[] triangles = System.Array.Empty<ushort>();

    public override Texture mainTexture => room.Sprite ? room.Sprite.texture : base.mainTexture;

    public void SetRoom(NativeMap.Room source)
    {
        if (room.Sprite == source.Sprite && room.Color == source.Color && room.LocalToMap == source.LocalToMap
            && room.FlipX == source.FlipX && room.FlipY == source.FlipY) return;
        room = source;
        vertices = room.Sprite.vertices;
        uv = room.Sprite.uv;
        triangles = room.Sprite.triangles;
        color = room.Color;

        Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            if (room.FlipX) vertex.x = -vertex.x;
            if (room.FlipY) vertex.y = -vertex.y;
            vertices[i] = room.LocalToMap.MultiplyPoint3x4(vertex);
            min = Vector2.Min(min, vertices[i]);
            max = Vector2.Max(max, vertices[i]);
        }

        Vector2 center = (min + max) * 0.5f;
        rectTransform.anchoredPosition = center;
        rectTransform.sizeDelta = max - min;
        for (int i = 0; i < vertices.Length; i++) vertices[i] -= center;
        SetAllDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        for (int i = 0; i < vertices.Length; i++) mesh.AddVert(vertices[i], color, uv[i]);
        for (int i = 0; i < triangles.Length; i += 3)
            mesh.AddTriangle(triangles[i], triangles[i + 1], triangles[i + 2]);
    }
}
