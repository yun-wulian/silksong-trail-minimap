using System.Collections.Generic;
using static SilksongTrailMinimap.MinimapShell;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongTrailMinimap;

internal sealed class MinimapView
{
    private readonly RectTransform panel;
    private readonly RectTransform mapLayer;
    private readonly MinimapShell shell;
    private readonly RouteGraphic route;
    private readonly List<RoomGraphic> roomViews = new();

    public Canvas Canvas { get; }
    public bool IsAlive => panel;

    public MinimapView(Canvas canvas, RouteTrail trail)
    {
        Canvas = canvas;
        panel = CreateRect("Trail Minimap", canvas.transform);
        panel.SetAsFirstSibling();
        panel.gameObject.SetActive(false);
        panel.gameObject.AddComponent<Canvas>();
        panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one;
        shell = new MinimapShell(panel);
        var viewport = shell.Viewport;

        mapLayer = CreateRect("Map rooms", viewport);
        route = CreateRect("Route and player", viewport).gameObject.AddComponent<RouteGraphic>();
        Fill(route.rectTransform);
        route.raycastTarget = false;
        route.Trail = trail;
    }

    public void SetRooms(IReadOnlyList<NativeMap.Room> rooms)
    {
        for (int index = 0; index < rooms.Count; index++)
        {
            if (index == roomViews.Count)
            {
                var graphic = CreateRect("Room", mapLayer).gameObject.AddComponent<RoomGraphic>();
                graphic.raycastTarget = false;
                roomViews.Add(graphic);
            }
            roomViews[index].SetRoom(rooms[index]);
            roomViews[index].gameObject.SetActive(true);
        }
        for (int index = rooms.Count; index < roomViews.Count; index++)
            roomViews[index].gameObject.SetActive(false);
    }

    public void Show(Vector2 position, TrailSpace space, float height, float widthPercent, float opacity, float time, float lifetime)
    {
        var screen = ((RectTransform)Canvas.transform).rect;
        float availableWidth = Mathf.Min(screen.width, screen.height * (16f / 9f));
        float width = availableWidth * widthPercent * 0.01f;
        var size = Vector2.one * width;
        if (panel.sizeDelta != size) panel.sizeDelta = size;
        float margin = Mathf.Min(screen.width, screen.height) * 0.018f;
        panel.anchoredPosition = new Vector2(-margin, -margin);

        float scale = Mathf.Max(1f, size.y * Aperture) / height;
        mapLayer.gameObject.SetActive(space.UnmappedScene == null);
        mapLayer.localScale = new Vector3(scale, scale, 1f);
        mapLayer.anchoredPosition = -position * scale;
        shell.Show(opacity);
        route.SetFrame(position, space, scale, time, lifetime);
    }

    public void Hide(bool immediate = false) => shell.Hide(immediate);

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
