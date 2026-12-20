using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class JsonFileIoTests
{
    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cwc_jsonio_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed record Item(int Id, string Name);

    [Fact]
    public void Load_MissingFile_ReportsMissingWithoutThrowing()
    {
        string dir = TempDir();
        try
        {
            var result = JsonFileIo.Load<List<Item>>(Path.Combine(dir, "nope.json"), out var data);
            Assert.Equal(JsonFileIo.LoadResult.Missing, result);
            Assert.Null(data);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_ParsesWithCaseInsensitiveOptions()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "items.json");
            File.WriteAllText(path, "[{\"id\": 1, \"NAME\": \"one\"}]");

            var result = JsonFileIo.Load<List<Item>>(path, out var data);

            Assert.Equal(JsonFileIo.LoadResult.Parsed, result);
            Assert.Single(data!);
            Assert.Equal(1, data![0].Id);
            Assert.Equal("one", data[0].Name);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_MalformedJson_ReportsFailed()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "items.json");
            File.WriteAllText(path, "{ not json");

            var result = JsonFileIo.Load<List<Item>>(path, out var data);

            Assert.Equal(JsonFileIo.LoadResult.Failed, result);
            Assert.Null(data);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_JsonNull_ParsesToNull()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "items.json");
            File.WriteAllText(path, "null");

            var result = JsonFileIo.Load<List<Item>>(path, out var data);

            Assert.Equal(JsonFileIo.LoadResult.Parsed, result);
            Assert.Null(data);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Save_WritesIndentedJsonAndLeavesNoTempFile()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "nested", "items.json");
            JsonFileIo.Save(path, new List<Item> { new(1, "one") });

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            string written = File.ReadAllText(path);
            Assert.Contains("\n", written); // indented, the shared contract

            var result = JsonFileIo.Load<List<Item>>(path, out var data);
            Assert.Equal(JsonFileIo.LoadResult.Parsed, result);
            Assert.Equal("one", data![0].Name);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Save_ReplacesAnExistingFile()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "items.json");
            JsonFileIo.Save(path, new List<Item> { new(1, "one"), new(2, "two") });
            JsonFileIo.Save(path, new List<Item> { new(3, "three") });

            var result = JsonFileIo.Load<List<Item>>(path, out var data);
            Assert.Equal(JsonFileIo.LoadResult.Parsed, result);
            Assert.Single(data!);
            Assert.Equal(3, data![0].Id);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}