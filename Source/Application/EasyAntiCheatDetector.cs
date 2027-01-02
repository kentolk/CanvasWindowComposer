using System;
using System.Diagnostics;

namespace CanvasDesktop;

/// <summary>
/// Process half of the game-mode input pause auto trigger (user directive:
/// release the input hooks whenever EasyAntiCheat is running, even outside a
/// game). The prefix match covers every EAC binary — EasyAntiCheat.exe (the
/// helper), EasyAntiCheat_Sandbox.exe, the EOS variants — without hardcoding
/// each name. Process names are injected so tests never touch the real box.
/// </summary>
internal sealed class EasyAntiCheatDetector
{
    private const string Prefix = "EasyAntiCheat";

    private readonly Func<string[]> _getProcessNames;

    public EasyAntiCheatDetector(Func<string[]>? getProcessNames = null)
    {
        _getProcessNames = getProcessNames ?? GetLiveProcessNames;
    }

    public bool IsRunning()
    {
        foreach (var name in _getProcessNames())
        {
            if (name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string[] GetLiveProcessNames()
    {
        var procs = Process.GetProcesses();
        try
        {
            var names = new string[procs.Length];
            for (int i = 0; i < procs.Length; i++) names[i] = procs[i].ProcessName;
            return names;
        }
        finally
        {
            foreach (var p in procs) p.Dispose();
        }
    }
}