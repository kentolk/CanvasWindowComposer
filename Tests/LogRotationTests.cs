using System;
using System.IO;
using System.Text;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class LogRotationTests
{
    private static string TempPath(string name) =>
        Path.Combine(Path.GetTempPath(), "cwc_logrot_" + Guid.NewGuid().ToString("N") + name);

    [Fact]
    public void Rotate_BelowTheCap_LeavesTheFileAlone()
    {
        string path = TempPath(".log");
        try
        {
            File.WriteAllText(path, new string('x', 100));
            TrayApp.RotateLogIfNeeded(path, 200);

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".1"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Rotate_AtTheCap_MovesTheFileToDotOne()
    {
        string path = TempPath(".log");
        try
        {
            File.WriteAllText(path, new string('x', 200));
            TrayApp.RotateLogIfNeeded(path, 200);

            Assert.False(File.Exists(path));
            Assert.True(File.Exists(path + ".1"));
            Assert.Equal(200, new FileInfo(path + ".1").Length);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".1")) File.Delete(path + ".1");
        }
    }

    [Fact]
    public void Rotate_ReplacesAnExistingDotOne()
    {
        string path = TempPath(".log");
        try
        {
            File.WriteAllText(path, new string('x', 200));
            File.WriteAllText(path + ".1", "stale");
            TrayApp.RotateLogIfNeeded(path, 200);

            Assert.Equal(200, new FileInfo(path + ".1").Length);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".1")) File.Delete(path + ".1");
        }
    }

    [Fact]
    public void Rotate_MissingFile_IsANoOp()
    {
        string path = TempPath(".log");
        TrayApp.RotateLogIfNeeded(path, 200);
        Assert.False(File.Exists(path));
    }
}