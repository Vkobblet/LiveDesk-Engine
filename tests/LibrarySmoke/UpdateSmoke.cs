using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using LiveDeskEngine.Library;

internal static class UpdateSmoke
{
    private static readonly Uri Installer = new("https://updates.example/LiveDeskSetup.exe");

    public static async Task Run(string directory)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var untrusted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string version = "1.4.0.0";
        byte[] binary = "MZSigned synthetic update fixture"u8.ToArray();
        string sha = Convert.ToHexString(SHA256.HashData(binary));
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { version, installer = Installer.AbsoluteUri, size = binary.Length, sha256 = sha });
        byte[] signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        byte[] manifest = SignEnvelope(payload, signature);
        var installed = new Version(1, 3, 0, 0);
        var release = UpdateCatalog.Verify(manifest, key.ExportSubjectPublicKeyInfoPem(), installed);
        Check(release?.Version == new Version(version) && release.Installer == Installer, "Signed release manifest identifies a newer build");
        Check(UpdateCatalog.Verify(manifest, key.ExportSubjectPublicKeyInfoPem(), new Version(version)) is null,
            "An update cannot install the same or an older version");
        Reject(() => UpdateCatalog.Verify(manifest, untrusted.ExportSubjectPublicKeyInfoPem(), installed), "Untrusted update key is rejected");
        payload[^3] ^= 1;
        Reject(() => UpdateCatalog.Verify(SignEnvelope(payload, signature), key.ExportSubjectPublicKeyInfoPem(), installed),
            "A tampered update manifest is rejected");

        string path = Path.Combine(directory, "update-fixture.exe");
        using var valid = new HttpClient(new BinaryResponse(binary));
        await UpdateCatalog.Download(valid, release!, path, CancellationToken.None);
        Check(File.ReadAllBytes(path).SequenceEqual(binary), "Download validates exact size and SHA-256");
        try
        {
            await UpdateCatalog.Download(valid, release!, path, CancellationToken.None);
            throw new Exception("Existing update file was overwritten.");
        }
        catch (IOException)
        {
            Check(File.ReadAllBytes(path).SequenceEqual(binary), "Failed update download preserves an existing destination");
        }
        File.Delete(path);
        binary[^1] ^= 1;
        using var corrupt = new HttpClient(new BinaryResponse(binary));
        try
        {
            await UpdateCatalog.Download(corrupt, release!, path, CancellationToken.None);
            Check(false, "Tampered installers are rejected");
        }
        catch (InvalidDataException)
        {
            Check(!File.Exists(path), "Tampered installers are rejected and deleted");
        }

        string inbox = Path.Combine(directory, "browser-inbox");
        Directory.CreateDirectory(inbox);
        File.WriteAllText(Path.Combine(inbox, "existing.zip"), "existing");
        var watcher = new BrowserInbox(inbox, TimeSpan.FromMilliseconds(30));
        File.WriteAllText(Path.Combine(inbox, "download.zip.crdownload"), "incomplete");
        string finished = Path.Combine(inbox, "new-wallpaper.zip");
        File.WriteAllText(finished, "fixture");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Check(await watcher.Wait(timeout.Token) == finished, "Browser watcher ignores existing and unfinished files");
    }

    private static byte[] SignEnvelope(byte[] payload, byte[] signature) =>
        JsonSerializer.SerializeToUtf8Bytes(new { payload = Convert.ToBase64String(payload), signature = Convert.ToBase64String(signature) });

    private static void Reject(Action action, string description)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, description); return; }
        Check(false, description);
    }

    private static void Check(bool success, string description)
    {
        if (!success) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }

    private sealed class BinaryResponse(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
    }
}
