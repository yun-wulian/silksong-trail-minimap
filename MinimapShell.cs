using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SilksongTrailMinimap;

internal sealed class MinimapShell : IDisposable
{
    internal const float Aperture = 0.805f;
    private readonly RectTransform panel;
    private readonly CanvasGroup opacityGroup;
    private readonly CircleGraphic maskShape;
    private readonly RectTransform rim;
    private readonly Texture2D texture;
    private readonly Sprite sprite;
    private readonly MinimapIrisAnimation animation = new();
    private float opacity;
    public RectTransform Viewport { get; }

    public MinimapShell(RectTransform panel)
    {
        this.panel = panel;
        opacityGroup = panel.gameObject.AddComponent<CanvasGroup>();
        opacityGroup.interactable = false;
        opacityGroup.blocksRaycasts = false;
        Viewport = CreateRect("Circular viewport", panel);
        float inset = (1f - Aperture) * 0.5f;
        Viewport.anchorMin = Vector2.one * inset;
        Viewport.anchorMax = Vector2.one * (1f - inset);
        maskShape = Viewport.gameObject.AddComponent<CircleGraphic>();
        maskShape.raycastTarget = false;
        Viewport.gameObject.AddComponent<Mask>().showMaskGraphic = false;

        var backdrop = CreateRect("Map backing", Viewport).gameObject.AddComponent<CircleGraphic>();
        Fill(backdrop.rectTransform);
        backdrop.color = new Color32(14, 20, 25, 195);
        backdrop.raycastTarget = false;

        using var asset = typeof(MinimapShell).Assembly.GetManifestResourceStream("SilksongTrailMinimap.Assets.MinimapFrame.png")
            ?? throw new InvalidDataException("Embedded minimap frame is missing.");
        using var png = new MemoryStream();
        asset.CopyTo(png);
        texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "Trail Minimap Frame", wrapMode = TextureWrapMode.Clamp };
        if (!ImageConversion.LoadImage(texture, png.ToArray(), true)) throw new InvalidDataException("Could not decode the minimap frame.");
        sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
            Vector2.one * 0.5f, 100f, 0, SpriteMeshType.FullRect);
        var frame = CreateRect("Minimap frame", panel).gameObject.AddComponent<Image>();
        rim = frame.rectTransform;
        Fill(rim);
        frame.sprite = sprite;
        frame.raycastTarget = false;
    }

    public void Show(float configuredOpacity)
    {
        opacity = configuredOpacity;
        SetVisible(true);
    }

    public void Hide(bool immediate)
    {
        if (!panel) return;
        if (immediate)
        {
            animation.Reset();
            panel.gameObject.SetActive(false);
            return;
        }
        SetVisible(false);
    }

    private void SetVisible(bool visible)
    {
        animation.Update(visible, Time.unscaledTimeAsDouble);
        var frame = animation.Current;
        if (frame.Opacity == 0f)
        {
            if (panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
            return;
        }
        var scale = new Vector3(frame.X, frame.Y, 1f);
        if (rim.localScale != scale) rim.localScale = scale;
        maskShape.SetAperture(Mathf.Min(1f, frame.X), Mathf.Min(1f, frame.Y));
        float alpha = opacity * frame.Opacity;
        if (opacityGroup.alpha != alpha) opacityGroup.alpha = alpha;
        if (!panel.gameObject.activeSelf) panel.gameObject.SetActive(true);
    }

    public void Dispose()
    {
        Object.Destroy(sprite);
        Object.Destroy(texture);
    }

    internal static RectTransform CreateRect(string name, Transform parent)
    {
        var root = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
        var rect = (RectTransform)root.transform;
        rect.SetParent(parent, false);
        rect.sizeDelta = Vector2.zero;
        return rect;
    }

    internal static void Fill(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }
}

internal sealed class CircleGraphic : MaskableGraphic
{
    private Vector2 aperture = Vector2.one;

    public void SetAperture(float x, float y)
    {
        var next = new Vector2(x, y);
        if (aperture == next) return;
        aperture = next;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        const int sides = 80;
        Rect rect = rectTransform.rect;
        Vector2 radii = aperture * (Mathf.Min(rect.width, rect.height) * 0.5f);
        mesh.AddVert(rect.center, color, Vector2.zero);
        for (int i = 0; i < sides; i++)
        {
            float angle = i * (2f * Mathf.PI / sides);
            mesh.AddVert(rect.center + new Vector2(Mathf.Cos(angle) * radii.x, Mathf.Sin(angle) * radii.y), color, Vector2.zero);
            mesh.AddTriangle(0, 1 + (i + 1) % sides, 1 + i);
        }
    }
}
