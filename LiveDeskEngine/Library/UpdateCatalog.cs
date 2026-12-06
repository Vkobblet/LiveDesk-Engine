using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal sealed record ReleaseUpdate(Version Version, Uri Installer, long Size, string Sha256);

internal static class UpdateCatalog
{
    internal const int MaximumManifest = 65536;
    internal const long MaximumInstaller = 512L * 1024 * 1024;

    private sealed record SignedFile(string Payload, string Signature);
    private sealed record Manifest(string Version, string Installer, long Size, string Sha256);

    internal static bool IsHttps(string value, out Uri? address) =>
        Uri.TryCreate(value, UriKind.Absolute, out address) && address.Scheme == "https" && address.UserInfo.Length == 0;

    public static void ValidateKey(string pem)
    {
        using var key = OpenKey(pem);
    }

    private static ECDsa OpenKey(string pem)
    {
        if (pem.Length > 4096 || !pem.TrimStart().StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal))
            throw new InvalidDataException("Выберите открытый ключ ECDSA в формате PEM.");
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            if (key.KeySize < 256) throw new InvalidDataException("Размер ключа ECDSA должен быть не меньше 256 бит.");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public static ReleaseUpdate? Verify(ReadOnlySpan<byte> document, string keyPem, Version installed)
    {
        if (document.Length is 0 or > MaximumManifest) throw new InvalidDataException("Некорректный размер манифеста обновления.");
        try
        {
            var signed = JsonSerializer.Deserialize<SignedFile>(document, JsonSerializerOptions.Web);
            if (signed?.Payload is null || signed.Signature is null) throw new InvalidDataException("Манифест не подписан.");
            byte[] payload = Convert.FromBase64String(signed.Payload);
            byte[] signature = Convert.FromBase64String(signed.Signature);
            using var key = OpenKey(keyPem);
            if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                throw new InvalidDataException("Подпись манифеста обновления недействительна.");
            var release = JsonSerializer.Deserialize<Manifest>(payload, JsonSerializerOptions.Web);
            if (release?.Version is null || !Version.TryParse(release.Version, out Version? version) ||
                release.Installer is null || !IsHttps(release.Installer, out Uri? installer) || installer is null ||
                release.Size is <= 0 or > MaximumInstaller || release.Sha256 is not { Length: 64 } ||
                !release.Sha256.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Манифест обновления содержит недопустимые поля.");
            return version > installed ? new(version, installer, release.Size, release.Sha256) : null;
        }
        catch (Exception error) when (error is JsonException or FormatException or CryptographicException or ArgumentException)
        {
            throw new InvalidDataException("Не удалось проверить подписанный манифест обновления.", error);
        }
    }

    public static async Task<ReleaseUpdate?> Check(HttpClient client, Uri address, string key, Version current, CancellationToken token)
    {
        if (!IsHttps(address.AbsoluteUri, out _)) throw new InvalidDataException("Для манифеста обновления требуется HTTPS.");
        using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumManifest)
            throw new InvalidDataException("Манифест обновления слишком велик.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var data = new byte[MaximumManifest + 1];
        int length = await stream.ReadAtLeastAsync(data, data.Length, false, token);
        return Verify(data.AsSpan(0, length), key, current);
    }

    public static async Task Download(HttpClient client, ReleaseUpdate release, string destination, CancellationToken token)
    {
        using var response = await client.GetAsync(release.Installer, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("Размер установщика не совпадает с манифестом.");

        bool created = false;
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(token);
            long copied;
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                copied = await Importer.CopyBounded(source, output, release.Size, token);
            }
            await using var file = File.OpenRead(destination);
            if (copied != release.Size || file.ReadByte() != 'M' || file.ReadByte() != 'Z')
                throw new InvalidDataException("Файл обновления не является полным EXE-установщиком.");
            file.Position = 0;
            byte[] hash = await SHA256.HashDataAsync(file, token);
            if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(release.Sha256)))
                throw new InvalidDataException("Контрольная сумма установщика обновления не совпадает.");
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }
}
