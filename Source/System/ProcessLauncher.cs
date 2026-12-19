using System;
using System.Diagnostics;

namespace CanvasDesktop;

/// <summary>
/// Launches processes for session restore (relaunch mode, explicit restore).
/// Abstracted so tests never spawn real processes.
/// </summary>
internal interface IProcessLauncher
{
    /// <summary>Starts the exe and returns its process id, or null on any failure.</summary>
    uint? Launch(string exePath);
}

internal sealed class ProcessLauncher : IProcessLauncher
{
    public uint? Launch(string exePath)
    {
        try
        {
            // UseShellExecute: the exe may be a document-type association and
            // must go through the same path as Explorer would take.
            var psi = new ProcessStartInfo(exePath) { UseShellExecute = true };
            using Process? proc = Process.Start(psi);
            return proc is null ? null : (uint)proc.Id;
        }
        catch
        {
            // Missing exe, SmartScreen refusal, ... — restore simply skips it.
            return null;
        }
    }
}