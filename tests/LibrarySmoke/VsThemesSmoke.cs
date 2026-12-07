using System.Net;
using System.Net.Http.Headers;
using LiveDeskEngine.Library;

internal static class VsThemesSmoke
{
    private static readonly Uri Page = new("https://vsthemes.org/ru/wallpapers/nature/123-forest.html");
    private const string Asset = "https://vsthemes.org/uploads/2026/forest.zip";

    public static async Task Run()
    {
        const string html = """
            <img src="/uploads/preview.jpg">
            <a href="https://vsthemes.org.example/uploads/elsewhere.zip" download>Download</a>
            <a href="/ru/dnew/gated.zip" download>Download</a>
            <a href="/uploads/other.zip">Preview</a>
            <a href="/uploads/2026/forest.zip" download>Скачать</a>
            """;
        Check(VsThemes.FindDownload(Page, html)?.AbsoluteUri == Asset,
            "VSThemes selects the public attachment over an unlabelled link");
        Check(VsThemes.FindDownload(Page, """
            <a href="/uploads/one.zip" download>Download</a><a href="/uploads/two.zip" download>Download</a>
            """) is null, "VSThemes rejects ambiguous downloads");
        Check(VsThemes.FindDownload(Page, """
            <a href="/uploads/thumb.gif">Preview</a><a href="/uploads/thumb.webp">Preview</a>
            <a href="/uploads/thumb.bmp">Preview</a><a href="/ru/download/file.zip" download>Download</a>
            """) is null, "VSThemes ignores thumbnails and gated endpoints");
        foreach (string extension in new[] { "webp", "bmp" })
        {
            string url = "https://vsthemes.org/uploads/wallpaper." + extension;
            Check(VsThemes.FindDownload(Page, $"<a href='{url}' download>Download</a>")?.AbsoluteUri == url,
                "VSThemes accepts explicitly labelled " + extension.ToUpperInvariant() + " downloads");
        }
        Check(VsThemes.FindDownload(Page, """
            <a href="/uploads/%252e%252e%252fdnew/file.zip" download>Download</a>
            """) is null, "VSThemes rejects ambiguously encoded traversal towards gated endpoints");

        using var valid = Create((Page.AbsoluteUri, Html(html)), (Asset, File("FromServer.zip")));
        var download = await VsThemes.Open(valid, Page, CancellationToken.None);
        using (download.Response)
            Check(download.Name == "FromServer.zip" && download.Response.IsSuccessStatusCode,
                "VSThemes resolves a wallpaper page and uses its download filename");

        using var direct = Create((Asset, File("forest.zip")));
        download = await VsThemes.Open(direct, new Uri(Asset), CancellationToken.None);
        using (download.Response)
            Check(download.Name == "forest.zip", "VSThemes handles a pasted direct link");

        var redirect = new HttpResponseMessage(HttpStatusCode.Found);
        redirect.Headers.Location = new Uri("https://other.example/file.zip");
        using var redirected = Create((Asset, redirect));
        try
        {
            await VsThemes.Open(redirected, new Uri(Asset), CancellationToken.None);
            Check(false, "VSThemes rejects external redirects");
        }
        catch (InvalidDataException)
        {
            Check(true, "VSThemes rejects external redirects");
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html")
    };

    private static HttpResponseMessage File(string name)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([80, 75, 3, 4]) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name };
        return response;
    }

    private static HttpClient Create(params (string Url, HttpResponseMessage Response)[] routes) => new(new Router(routes));

    private sealed class Router((string Url, HttpResponseMessage Response)[] routes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(routes.Single(route => route.Url == request.RequestUri!.AbsoluteUri).Response);
    }
}
