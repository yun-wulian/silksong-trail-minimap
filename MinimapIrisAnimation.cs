namespace SilksongTrailMinimap;

internal sealed class MinimapIrisAnimation
{
    internal readonly struct Frame(float x, float y, float opacity, int milliseconds = 0)
    {
        public readonly float X = x;
        public readonly float Y = y;
        public readonly float Opacity = opacity;
        public readonly double Seconds = milliseconds / 1000d;
    }

    private static readonly Frame Open = new(1f, 1f, 1f);
    private static readonly Frame[] Opening =
    {
        new(.023f, .13f, .75f, 40), new(.078f, .29f, .95f, 40),
        new(.21f, .48f, 1f, 40), new(.44f, .69f, 1f, 50),
        new(.72f, .87f, 1f, 50), new(.92f, .97f, 1f, 50),
        new(1.028f, .99f, 1f, 60), new(1.011f, 1.006f, 1f, 60),
    };
    private static readonly Frame[] Closing =
    {
        new(.98f, 1.025f, 1f, 40), new(.87f, .97f, 1f, 40),
        new(.65f, .85f, 1f, 50), new(.40f, .69f, 1f, 50),
        new(.195f, .49f, 1f, 50), new(.067f, .30f, .95f, 40),
        new(.022f, .14f, .75f, 40),
    };

    public Frame Current { get; private set; }
    private bool targetVisible;
    private Frame[]? sequence;
    private int next;
    private double deadline;

    public void Update(bool visible, double now)
    {
        Advance(now);
        if (visible == targetVisible) return;
        bool reversing = sequence != null;
        targetVisible = visible;
        sequence = visible ? Opening : Closing;
        next = 0;
        if (reversing)
        {
            // Finish the current cel, then continue from its counterpart on the opposite track.
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < sequence.Length; i++)
            {
                float dx = sequence[i].X - Current.X;
                float dy = sequence[i].Y - Current.Y;
                float distance = dx * dx + dy * dy;
                if (distance >= nearest) continue;
                nearest = distance;
                next = i + 1;
            }
        }
        else
        {
            deadline = now;
            Advance(now);
        }
    }

    private void Advance(double now)
    {
        while (sequence != null && now >= deadline)
        {
            if (next == sequence.Length)
            {
                Current = targetVisible ? Open : default;
                sequence = null;
                return;
            }
            Current = sequence[next++];
            deadline += Current.Seconds;
        }
    }

    public void Reset()
    {
        sequence = null;
        targetVisible = false;
        Current = default;
    }
}
