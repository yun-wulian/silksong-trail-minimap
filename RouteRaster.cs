using System;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongTrailMinimap;

// Each texel stores the union of a stroke's round brush footprints. Overlapping
// subdivisions of the same bend can never accumulate extra opacity.
internal sealed class RouteRaster
{
    internal readonly struct Brush(float radius, Color color, float alpha, float density)
    {
        public readonly float Radius = radius;
        public readonly Color Color = color;
        public readonly float Alpha = alpha;
        public readonly float Density = density;
    }

    private struct Visit
    {
        public int Epoch, Run;
        public float LastArc, LastTime, Best;
        public Color32 Under;
    }

    private Visit[] visits = Array.Empty<Visit>();
    private int epoch, usedWidth, usedHeight;
    private bool visible;
    internal Color32[] Pixels { get; private set; } = Array.Empty<Color32>();
    internal int Width { get; private set; }
    internal int Height { get; private set; }
    internal Vector2 Origin { get; private set; }
    internal float Scale { get; private set; }
    internal Rect Bounds => visible ? new Rect(Origin, new Vector2(usedWidth, usedHeight) / Scale) : default;
    internal Rect UV => visible ? new Rect(2f / Width, 2f / Height, (float)usedWidth / Width, (float)usedHeight / Height) : default;

    public void Begin(Rect bounds)
    {
        visible = bounds.width > 0f && bounds.height > 0f;
        if (!visible) return;
        Origin = new Vector2(Mathf.Floor(bounds.xMin), Mathf.Floor(bounds.yMin));
        float w = Mathf.Ceil(bounds.xMax) - Origin.x, h = Mathf.Ceil(bounds.yMax) - Origin.y;
        Scale = Mathf.Min(2f, Mathf.Min(1020f / Mathf.Max(w, h), Mathf.Sqrt(384000f / (w * h))));
        usedWidth = Mathf.CeilToInt(w * Scale);
        usedHeight = Mathf.CeilToInt(h * Scale);
        int width = ((usedWidth + 3 + 31) / 32) * 32;
        int height = ((usedHeight + 3 + 31) / 32) * 32;
        // Keep the backing store while the tight drawing bounds fluctuate during movement.
        if (width > Width || height > Height || Width * Height > 4 * width * height)
        {
            Width = width;
            Height = height;
            Pixels = new Color32[width * height];
            visits = new Visit[width * height];
        }
        else Array.Clear(Pixels, 0, Pixels.Length);
        epoch++;
    }

    public void Stroke(Vector2 a, Vector2 b, Brush start, Brush end, int run,
        float arc, float length, float timeA, float timeB, bool arrow = false)
    {
        if (!visible || Mathf.Max(start.Density, end.Density) <= 0f) return;
        Vector2 delta = b - a;
        float squared = delta.sqrMagnitude;
        if (squared < 0.000001f) return;
        float extent = Mathf.Max(start.Radius, end.Radius) + 1.45f;
        int left = Mathf.Max(2, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - extent - Origin.x) * Scale) + 2);
        int right = Mathf.Min(usedWidth + 1, Mathf.CeilToInt((Mathf.Max(a.x, b.x) + extent - Origin.x) * Scale) + 2);
        int bottom = Mathf.Max(2, Mathf.FloorToInt((Mathf.Min(a.y, b.y) - extent - Origin.y) * Scale) + 2);
        int top = Mathf.Min(usedHeight + 1, Mathf.CeilToInt((Mathf.Max(a.y, b.y) + extent - Origin.y) * Scale) + 2);
        float invScale = 1f / Scale;
        float invSquared = 1f / squared;
        Color32 colorA = start.Color, colorB = end.Color, ink = RoutePainter.Ink;
        float dr = colorB.r - colorA.r, dg = colorB.g - colorA.g, db = colorB.b - colorA.b;
        for (int y = bottom; y <= top; y++)
        {
            float py = Origin.y + (y - 1.5f) * invScale - a.y;
            for (int x = left; x <= right; x++)
            {
                float px = Origin.x + (x - 1.5f) * invScale - a.x;
                float t = Mathf.Clamp01((px * delta.x + py * delta.y) * invSquared);
                float dx = px - delta.x * t, dy = py - delta.y * t;
                float d2 = dx * dx + dy * dy;
                if (d2 >= extent * extent) continue;
                float radius = Mathf.LerpUnclamped(start.Radius, end.Radius, t);
                float inside = radius - Mathf.Sqrt(d2);
                float mask = Mathf.Clamp01((inside + 1.4f) / 0.7f)
                    * Mathf.LerpUnclamped(start.Density, end.Density, t);
                if (mask <= 0.001f) continue;
                int index = y * Width + x;
                float at = arc + length * t;
                float timestamp = Mathf.LerpUnclamped(timeA, timeB, t);
                ref Visit visit = ref visits[index];
                if (arrow && visit.Epoch == epoch && visit.Run != run && visit.LastTime > timestamp + 0.3f) continue;
                if (visit.Epoch != epoch || visit.Run != run || at - visit.LastArc > 9f)
                {
                    visit = new Visit { Epoch = epoch, Run = run, Under = Pixels[index], Best = float.NegativeInfinity };
                }
                visit.LastArc = at;
                visit.LastTime = timestamp;
                // Prefer a filled dash to its transparent end, and the interior to its soft edge.
                float score = Mathf.Min(inside, radius) + 4f * (mask - 1f);
                if (score < visit.Best - 0.0001f) continue;
                visit.Best = score;
                float core = Mathf.Clamp01(1f + inside / 0.7f);
                float red = ink.r + (colorA.r + t * dr - ink.r) * core;
                float green = ink.g + (colorA.g + t * dg - ink.g) * core;
                float blue = ink.b + (colorA.b + t * db - ink.b) * core;
                float alpha = Mathf.LerpUnclamped(start.Alpha, end.Alpha, t) * mask * 255f;
                Color32 under = visit.Under;
                float carry = under.a * (1f - mask);
                float total = alpha + carry;
                if (carry > 0f)
                {
                    float lower = carry / total;
                    red += (under.r - red) * lower;
                    green += (under.g - green) * lower;
                    blue += (under.b - blue) * lower;
                }
                Pixels[index] = new Color32((byte)(red + 0.5f), (byte)(green + 0.5f), (byte)(blue + 0.5f), (byte)(total + 0.5f));
            }
        }
    }
}

// Only the main thread owns Unity textures and the geometry describing the last upload.
internal sealed class RouteTexture : IDisposable
{
    private Texture2D? texture;
    private Rect bounds, uv;
    public Texture MainTexture => texture ? texture! : Texture2D.whiteTexture;

    public void AddQuad(VertexHelper mesh, Vector2 offset) => AddQuad(mesh, bounds, uv, offset);

    internal static void AddQuad(VertexHelper mesh, Rect bounds, Rect uv, Vector2 offset)
    {
        if (bounds.width <= 0f) return;
        int i = mesh.currentVertCount;
        Vector2 min = bounds.min + offset, opposite = bounds.max + offset;
        float u0 = uv.xMin, v0 = uv.yMin, u1 = uv.xMax, v1 = uv.yMax;
        mesh.AddVert(min, Color.white, new Vector2(u0, v0));
        mesh.AddVert(new Vector2(min.x, opposite.y), Color.white, new Vector2(u0, v1));
        mesh.AddVert(opposite, Color.white, new Vector2(u1, v1));
        mesh.AddVert(new Vector2(opposite.x, min.y), Color.white, new Vector2(u1, v0));
        mesh.AddTriangle(i, i + 1, i + 2);
        mesh.AddTriangle(i, i + 2, i + 3);
    }

    public void Upload(RouteRaster raster)
    {
        bounds = raster.Bounds;
        uv = raster.UV;
        if (bounds.width <= 0f) return;
        using var uploadTiming = TrailPerformance.Measure(TrailPhase.Upload);
        TrailPerformance.Uploaded(raster.Pixels.Length);
        if (!texture || texture!.width != raster.Width || texture.height != raster.Height)
        {
            Dispose();
            texture = new Texture2D(raster.Width, raster.Height, TextureFormat.RGBA32, false)
            {
                name = "Silksong route coverage", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
            };
        }
        texture.SetPixels32(raster.Pixels);
        texture.Apply(false, false);
    }

    public void Dispose()
    {
        if (texture) UnityEngine.Object.Destroy(texture);
        texture = null;
    }
}
