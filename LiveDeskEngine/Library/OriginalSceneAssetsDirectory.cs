namespace LiveDeskEngine.Library;

internal static class OriginalSceneAssetsDirectory
{
    // An install folder may be selected instead of its assets child. Prefer an
    // explicitly selected resource tree, including custom/partial asset folders.
    internal static string Resolve(string selected)
    {
        string root = Path.GetFullPath(selected);
        string child = Path.Combine(root, "assets");
        return !LooksLikeAssetRoot(root) && Directory.Exists(child) &&
            (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0 &&
            LooksLikeAssetRoot(child) ? child : root;
    }

    private static bool LooksLikeAssetRoot(string path) =>
        Directory.Exists(Path.Combine(path, "materials")) ||
        Directory.Exists(Path.Combine(path, "shaders")) ||
        Directory.Exists(Path.Combine(path, "models")) ||
        Directory.Exists(Path.Combine(path, "particles")) ||
        Directory.Exists(Path.Combine(path, "effects"));
}
