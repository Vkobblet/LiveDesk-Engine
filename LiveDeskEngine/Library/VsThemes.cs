using System.Net;
using System.Net.Http;
using HtmlAgilityPack;

namespace LiveDeskEngine.Library;

internal static class VsThemes
{
    private const int PageLimit = 3 * 1024 * 1024;
    private static readonly string[] GatedSegments = ["go", "dnew", "download", "dpage", "exclusive", "login", "user", "balance", "captcha"];

    public const string ManualDownload = "VSThemes не предоставил прямой файл. Откройте страницу в браузере и импортируйте скачанный файл. / Open the VSThemes page in a browser and import the downloaded file.";

    public static bool IsSite(Uri uri) => uri.IsAbsoluteUri &&
        (uri.IdnHost.Equals("vsthemes.org", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".vsthemes.org", StringComparison.OrdinalIgnoreCase));

    public static bool IsSafePage(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && IsSite(uri) && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private static bool CanRequest(Uri uri)
    {
        if (!IsSafePage(uri)) return false;
        string path = Uri.UnescapeDataString(uri.AbsolutePath).Replace('\\', '/');
        string[] ambiguousEncodings = ["%25", "%2e", "%2f", "%5c"];
        return !ambiguousEncodings.Any(value => path.Contains(value, StringComparison.OrdinalIgnoreCase)) &&
            !path.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => segment is "." or ".." || GatedSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsPublicAsset(Uri uri) => CanRequest(uri) &&
        (Uri.UnescapeDataString(uri.AbsolutePath).StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase) ||
         Importer.IsWallpaperDownload(Path.GetExtension(uri.AbsolutePath)) &&
            !IsHtml(Path.GetExtension(uri.AbsolutePath)));

    public static async Task<(HttpResponseMessage Response, string Name)> Open(HttpClient client, Uri address, CancellationToken token)
    {
        Uri current = address;
        bool readPage = false;
        for (int step = 0; step < 7; step++)
        {
            if (!CanRequest(current)) throw new InvalidDataException(ManualDownload);
            var response = await client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, token);
            try
            {
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (response.Headers.Location is not { } location || !Uri.TryCreate(current, location, out var next))
                        throw new InvalidDataException(ManualDownload);
                    current = next;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                    throw new InvalidDataException($"VSThemes HTTP {(int)response.StatusCode}. {ManualDownload}");

                string? attachmentName = response.Content.Headers.ContentDisposition?.FileNameStar ??
                    response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
                string? type = response.Content.Headers.ContentType?.MediaType;
                string name = SafeFileName(attachmentName ?? Uri.UnescapeDataString(current.AbsolutePath));
                bool isHtml = type is "text/html" or "application/xhtml+xml";
                bool htmlWallpaper = IsHtml(Path.GetExtension(name)) && attachmentName is not null &&
                    current.AbsolutePath.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase);
                if (IsPublicAsset(current) && Importer.IsWallpaperDownload(Path.GetExtension(name)) &&
                    (!isHtml && !IsHtml(Path.GetExtension(name)) || htmlWallpaper))
                {
                    var download = response;
                    response = null!;
                    return (download, name);
                }

                if (readPage || IsPublicAsset(current) || type is not null && !isHtml ||
                    response.Content.Headers.ContentLength > PageLimit)
                    throw new InvalidDataException(ManualDownload);
                string page = await ReadPage(response, token);
                current = FindDownload(current, page) ?? throw new InvalidDataException(ManualDownload);
                readPage = true;
            }
            finally { response?.Dispose(); }
        }
        throw new InvalidDataException(ManualDownload);
    }

    public sealed record Preview(string Title, string Description, byte[]? Image);

    public static async Task<Preview> Inspect(HttpClient client, Uri page, CancellationToken token)
    {
        if (!CanRequest(page) || IsPublicAsset(page)) throw new InvalidDataException("Введите ссылку на страницу обоев VSThemes.");
        using var response = await client.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw new InvalidDataException($"VSThemes HTTP {(int)response.StatusCode}. {ManualDownload}");
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
        document.LoadHtml(await ReadPage(response, token));
        string? Meta(string property) => document.DocumentNode.SelectSingleNode($"//meta[@property='{property}']")?
            .GetAttributeValue("content", "");
        string title = DisplayText(Meta("og:title") ?? document.DocumentNode.SelectSingleNode("//title")?.InnerText, 200);
        string description = DisplayText(Meta("og:description") ??
            document.DocumentNode.SelectSingleNode("//meta[@name='description']")?.GetAttributeValue("content", ""), 4000);
        byte[]? image = null;
        if (Uri.TryCreate(page, HtmlEntity.DeEntitize(Meta("og:image") ?? ""), out var address) &&
            IsPublicAsset(address) && ArchiveFiles.IsPreview(Path.GetExtension(address.AbsolutePath)))
        {
            try
            {
                using var preview = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
                if (preview.IsSuccessStatusCode && preview.Content.Headers.ContentLength is > 0 and <= 2 * 1024 * 1024 &&
                    preview.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
                {
                    await using var stream = await preview.Content.ReadAsStreamAsync(token);
                    image = new byte[(int)preview.Content.Headers.ContentLength.Value];
                    await stream.ReadExactlyAsync(image, token);
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException) { }
        }
        return new(title, description, image);
    }

    private static string DisplayText(string? value, int limit)
    {
        string text = HtmlEntity.DeEntitize(value ?? "").Trim();
        return text[..Math.Min(text.Length, limit)];
    }

    internal static Uri? FindDownload(Uri page, string html)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
        document.LoadHtml(html);
        var links = new Dictionary<Uri, int>();
        foreach (var link in document.DocumentNode.SelectNodes("//a[@href]") ?? Enumerable.Empty<HtmlNode>())
        {
            string target = HtmlEntity.DeEntitize(link.GetAttributeValue("href", "")).Trim();
            if (!Uri.TryCreate(page, target, out var uri) || !IsPublicAsset(uri)) continue;
            bool downloadAttribute = link.Attributes.Contains("download");
            string extension = Path.GetExtension(Uri.UnescapeDataString(uri.AbsolutePath));
            if (!Importer.IsWallpaperDownload(extension) && downloadAttribute)
                extension = Path.GetExtension(link.GetAttributeValue("download", ""));
            if (!Importer.IsWallpaperDownload(extension)) continue;
            bool downloadLabel = HtmlEntity.DeEntitize(link.InnerText).Contains("скачать", StringComparison.OrdinalIgnoreCase) ||
                link.InnerText.Contains("download", StringComparison.OrdinalIgnoreCase);
            bool imagesOrHtml = IsHtml(extension) ||
                new[] { ".jpg", ".jpeg", ".png", ".gif" }.Contains(extension, StringComparer.OrdinalIgnoreCase);
            if (imagesOrHtml && !downloadAttribute && !downloadLabel) continue;
            int score = downloadAttribute ? 3 : downloadLabel ? 2 : 1;
            if (!links.TryGetValue(uri, out int former) || score > former) links[uri] = score;
        }

        if (links.Count == 0) return null;
        int highest = links.Values.Max();
        var preferred = links.Where(pair => pair.Value == highest).Select(pair => pair.Key).ToArray();
        return preferred.Length == 1 ? preferred[0] : null;
    }

    private static async Task<string> ReadPage(HttpResponseMessage response, CancellationToken token)
    {
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var bytes = new byte[16384];
        while (true)
        {
            int read = await input.ReadAsync(bytes.AsMemory(), token);
            if (read == 0) break;
            if (buffer.Length + read > PageLimit) throw new InvalidDataException(ManualDownload);
            buffer.Write(bytes, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static bool IsHtml(string extension) => extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".htm", StringComparison.OrdinalIgnoreCase);

    private static string SafeFileName(string path) => path.Replace('\\', '/').Split('/')[^1];
}
