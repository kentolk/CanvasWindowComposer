namespace CanvasDesktop;

/// <summary>
/// Shared physical-key check: the 0x8000 down bit and its GetAsyncKeyState
/// call were re-declared in every input-sensitive file.
/// </summary>
internal static class KeyState
{
    private const int DownBit = 0x8000;

    public static bool IsDown(int vk) =>
        (PInvoke.GetAsyncKeyState(vk) & DownBit) != 0;
}