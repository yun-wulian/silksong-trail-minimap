using UnityEngine;

namespace SilksongTrailMinimap;

internal readonly struct MinimapProjection(Vector2 playerPosition, float diameter, float mapSpan)
{
    public readonly Vector2 Center = playerPosition;
    public readonly float Diameter = diameter;
    public readonly float Scale = Mathf.Max(1f, diameter) / mapSpan;
    public readonly Rect MapBounds = new(playerPosition - Vector2.one * (mapSpan * 0.5f), Vector2.one * mapSpan);

    public Vector2 Point(Vector2 mapPosition) => (mapPosition - Center) * Scale;

    public float IconDiameter(float nativeSize) =>
        Mathf.Clamp(nativeSize * Scale * 0.72f, Diameter * 0.052f, Diameter * 0.088f);

    public bool Intersects(Vector2 offset, float iconDiameter)
    {
        float reach = (Diameter + iconDiameter) * 0.5f;
        return offset.sqrMagnitude <= reach * reach;
    }
}
