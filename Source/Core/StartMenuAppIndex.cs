using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Turns Start Menu .lnk file paths into launcher candidates (step 14). Pure
/// string handling only; the service feeds it filesystem results so tests can
/// drive it without touching the disk.
/// </summary>
internal static class StartMenuAppIndex
{
    public static List<LauncherCandidate> BuildItems(IEnumerable<string> lnkPaths)
    {
        ArgumentNullException.ThrowIfNull(lnkPaths);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<LauncherCandidate>();

        foreach (string path in lnkPaths)
        {
            string file = Path.GetFileNameWithoutExtension(path);
            if (file.Length == 0) continue;
            if (!seen.Add(file)) continue;

            items.Add(new LauncherCandidate(
                LauncherItemKind.App,
                file,
                Subtitle: "app shortcut",
                LaunchPath: path));
        }

        items.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
        return items;
    }
}