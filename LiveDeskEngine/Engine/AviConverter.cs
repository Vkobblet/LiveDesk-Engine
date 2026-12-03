using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace LiveDeskEngine.Engine;

internal static class AviConverter
{
    public static async Task Convert(string input, string output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using (File.Create(output)) { }
        var source = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(input));
        var target = await StorageFile.GetFileFromPathAsync(output);
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var settings = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        var preparation = await transcoder.PrepareFileTranscodeAsync(source, target, settings);
        if (!preparation.CanTranscode)
            throw new InvalidDataException("Windows не смогла преобразовать AVI. Проверьте кодек или используйте MP4.");
        token.ThrowIfCancellationRequested();
        var operation = preparation.TranscodeAsync();
        using var cancellation = token.Register(() => operation.Cancel());
        await operation;
        token.ThrowIfCancellationRequested();
    }
}
