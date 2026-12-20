using System;
using System.IO;
using Dalamud.Interface.Textures.TextureWraps;

namespace FitSwap.Services;

/// <summary>
/// The pictures on the buttons. A chosen picture is copied into the plugin's own folder, so it keeps working if the
/// original is moved or deleted.
/// </summary>
public static class ArtStore
{
    public const string Filter = "Pictures{.png,.jpg,.jpeg,.webp,.bmp,.gif,.tga,.dds}";

    private static string Folder => Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "art");

    /// <summary>Copies a picture in for a button and returns the name it is kept under.</summary>
    public static string Import(int slot, string source)
    {
        Directory.CreateDirectory(Folder);
        var name = $"key{slot + 1}-{Guid.NewGuid():N}{Path.GetExtension(source).ToLowerInvariant()}";
        File.Copy(source, Path.Combine(Folder, name));
        return name;
    }

    public static void Delete(string name)
    {
        if (name.Length == 0)
            return;
        try
        {
            File.Delete(Path.Combine(Folder, Path.GetFileName(name)));
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "Could not delete an old button picture");
        }
    }

    /// <summary>Where a button's picture is on disk, or empty when there is none.</summary>
    public static string PathOf(string name)
    {
        if (name.Length == 0)
            return "";
        var path = Path.Combine(Folder, Path.GetFileName(name));
        return File.Exists(path) ? path : "";
    }

    /// <summary>The picture, once it has loaded. Null while it loads, when there is none, or if it is not a picture.</summary>
    public static IDalamudTextureWrap? Get(string name)
    {
        if (name.Length == 0)
            return null;
        var file = new FileInfo(Path.Combine(Folder, Path.GetFileName(name)));
        if (!file.Exists)
            return null;
        return Plugin.TextureProvider.GetFromFile(file).TryGetWrap(out var wrap, out _) ? wrap : null;
    }
}
