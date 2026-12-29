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

    /// <summary>
    /// Fast start, gentler settle than cubic. Short flights (~6-9 frames) read
    /// as jumps under cubic: it front-loads most of the distance into the first
    /// two frames. Quad spreads it evenly enough to read as a glide.
    /// </summary>
    public static double EaseOutQuad(double t)
    {
        double inv = 1.0 - t;
        return 1.0 - inv * inv;
    }
}