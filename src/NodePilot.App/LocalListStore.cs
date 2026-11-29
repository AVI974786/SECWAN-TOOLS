using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NodePilot.App;

internal class LocalListStore<T, TKey>(string path, Func<T, bool> isValid, Func<T, TKey> key) where T : class
{
    public List<T>? Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var items = JsonSerializer.Deserialize<List<T>>(stream);
            var keys = new HashSet<TKey>();
            if (items is null || items.Exists(item => item is null || !isValid(item) || !keys.Add(key(item))))
                throw new JsonException($"Le contenu de {Path.GetFileName(path)} est invalide.");
            return items;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public void Write(List<T> expected, List<T> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writeLock = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (!JsonSerializer.SerializeToUtf8Bytes(Read() ?? []).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected)))
            throw new IOException("La liste a changé dans une autre fenêtre NodePilot. Redémarre l’application avant de réessayer.");
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(items));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed class RemoteProfileStore(string path)
    : LocalListStore<RemoteProfile, Guid>(path, RemoteAddress.IsValid, profile => profile.Id)
{
    public static RemoteProfileStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NodePilot", "connections.json"));
}
