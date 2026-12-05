using System;
using GlobalEnums;
using UnityEngine;

namespace SilksongTrailMinimap;

internal readonly struct TrailSpace(MapZone zone, string? unmappedScene = null) : IEquatable<TrailSpace>
{
    public readonly MapZone Zone = zone;
    public readonly string? UnmappedScene = unmappedScene;

    public bool Equals(TrailSpace other) => Zone == other.Zone && UnmappedScene == other.UnmappedScene;
}

internal sealed class RouteTrail
{
    internal readonly struct Point(Vector2 position, TrailSpace space, float time, float distance, bool connected)
    {
        public readonly Vector2 Position = position;
        public readonly TrailSpace Space = space;
        public readonly float Time = time;
        public readonly float Distance = distance;
        public readonly bool Connected = connected;
    }

    private const float SampleInterval = 0.05f;
    private readonly Point[] samples = new Point[4096];
    private int start;
    private int count;
    private bool segmentOpen;
    private Point? tip;

    public int Count => count + (tip.HasValue ? 1 : 0);
    public int ResetVersion { get; private set; }
    public Point this[int index] => index == count ? tip!.Value : samples[(start + index) % samples.Length];

    public void Add(Vector2 position, TrailSpace space, float time, float step, bool resumeNearby = false)
    {
        if (!segmentOpen || count == 0 || !this[count - 1].Space.Equals(space))
        {
            EndSegment();
            var previous = count > 0 ? this[count - 1] : default;
            float seam = Vector2.Distance(previous.Position, position);
            // A nearby mapped exit or a pause can split sampling without interrupting the route.
            bool connected = resumeNearby && count > 0 && space.UnmappedScene == null && space.Equals(previous.Space)
                && seam <= 3f * step;
            Append(new Point(position, space, time, connected ? previous.Distance + seam : 0f, connected));
            segmentOpen = true;
            return;
        }

        var last = this[count - 1];
        var length = Vector2.Distance(position, last.Position);
        tip = length > 0.0001f ? new Point(position, space, time, last.Distance + length, true) : null;
        if (tip.HasValue && length >= step && (time - last.Time >= SampleInterval || length >= 3f * step))
        {
            Append(tip.Value);
            tip = null;
        }
    }

    public void EndSegment()
    {
        if (tip.HasValue) Append(tip.Value);
        tip = null;
        segmentOpen = false;
    }

    public void Expire(float cutoff)
    {
        while (count > 0 && this[0].Time < cutoff)
        {
            start = (start + 1) % samples.Length;
            count--;
        }
        if (count == 0) tip = null;
    }

    public void Clear()
    {
        if (Count != 0) ResetVersion++;
        start = count = 0;
        tip = null;
        segmentOpen = false;
    }

    private void Append(Point point)
    {
        if (count == samples.Length)
        {
            start = (start + 1) % samples.Length;
            count--;
        }
        samples[(start + count++) % samples.Length] = point;
    }
}
