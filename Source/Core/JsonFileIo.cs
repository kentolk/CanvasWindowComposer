using System;
using System.IO;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// The JSON persistence contract every config-directory store shares: the
/// case-insensitive indented options, the load semantics (a missing file
/// clears, malformed JSON or a transient IO error keeps the last valid
/// state, nothing ever throws out), and the atomic save (sibling .tmp write
/// then File.Move over the real path — a crash mid-write leaves the previous
/// file intact). Stores keep their own validation and filtering; only the
/// file plumbing lives here.
/// </summary>
internal static class JsonFileIo
{
    public static readonly JsonSerializerOptions Default = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public enum LoadResult
    {
        /// <summary>No file on disk — the caller resets to its empty state.</summary>
        Missing,
        /// <summary>Parsed; <c>data</c> is the file content (null for JSON "null").</summary>
        Parsed,
        /// <summary>Malformed JSON or an IO error — the caller keeps its current state.</summary>
        Failed
    }

    public static LoadResult Load<T>(string path, out T? data,
        JsonSerializerOptions? options = null)
    {
        data = default;
        if (!File.Exists(path)) return LoadResult.Missing;

        try
        {
            data = JsonSerializer.Deserialize<T>(File.ReadAllText(path), options ?? Default);
            return LoadResult.Parsed;
        }
        catch (JsonException)
        {
            return LoadResult.Failed;
        }
        catch (IOException)
        {
            return LoadResult.Failed;
        }
    }

    public static void Save<T>(string path, T data,
        JsonSerializerOptions? options = null)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(data, options ?? Default));
        File.Move(tempPath, path, overwrite: true);
    }
}