namespace CanvasDesktop;

/// <summary>Easing curves shared by the passive camera/zoom animators.</summary>
internal static class Easing
{
    /// <summary>Fast start, gentle settle — the standard feel for a UI camera move.</summary>
    public static double EaseOutCubic(double t)
    {
        double inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }
}