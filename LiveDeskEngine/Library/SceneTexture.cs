using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using K4os.Compression.LZ4;

namespace LiveDeskEngine.Library;

internal static class SceneTexture
{
    private const int DataLimit = 64 * 1024 * 1024;

    public static (string Extension, int Width, int Height) Convert(byte[] texture, string outputBase, ref long remaining)
    {
        using var input = new BinaryReader(new MemoryStream(texture, writable: false));
        if (Tag(input) != "TEXV0005" || Tag(input) != "TEXI0001") throw Unsupported();
        int encoding = input.ReadInt32();
        int flags = input.ReadInt32();
        if ((flags & 32) != 0) throw Unsupported();
        int textureWidth = input.ReadInt32(), textureHeight = input.ReadInt32();
        int imageWidth = input.ReadInt32(), imageHeight = input.ReadInt32();
        input.ReadInt32();
        string container = Tag(input);
        if (input.ReadInt32() != 1) throw Unsupported();
        bool embedded = false;
        switch (container)
        {
            case "TEXB0001":
            case "TEXB0002":
                break;
            case "TEXB0003":
                embedded = input.ReadInt32() >= 0;
                break;
            case "TEXB0004":
                int format = input.ReadInt32();
                if (input.ReadInt32() == 1) throw Unsupported();
                // A negative format marks a regular compressed GPU texture payload,
                // while non-negative formats identify an embedded image stream.
                embedded = format >= 0;
                break;
            default:
                throw Unsupported();
        }

        if (input.ReadInt32() is < 1 or > 32) throw Unsupported();
        int width = input.ReadInt32(), height = input.ReadInt32();
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || (long)width * height * 4 > DataLimit)
            throw new InvalidDataException("Scene texture dimensions exceed the limit.");

        int rowWidth = imageWidth > 0 && imageWidth <= width && textureWidth == width ? imageWidth : width;
        int rowCount = imageHeight > 0 && imageHeight <= height && textureHeight == height ? imageHeight : height;
        bool compressed = false;
        int unpacked = 0;
        if (container != "TEXB0001")
        {
            int compression = input.ReadInt32();
            if (compression is < 0 or > 1) throw Unsupported();
            compressed = compression == 1;
            unpacked = input.ReadInt32();
        }
        int length = input.ReadInt32();
        if (length <= 0 || length > Math.Min(DataLimit, input.BaseStream.Length - input.BaseStream.Position))
            throw new InvalidDataException("Invalid scene texture size.");

        int expected = embedded ? 0 : encoding switch
        {
            0 => width * height * 4,
            8 => width * height * 2,
            9 => width * height,
            4 or 6 => ((width + 3) / 4) * ((height + 3) / 4) * 16,
            7 => ((width + 3) / 4) * ((height + 3) / 4) * 8,
            _ => throw Unsupported()
        };
        int decodedSize = compressed ? unpacked : length;
        if (decodedSize is < 1 or > DataLimit || (!embedded && decodedSize != expected))
            throw new InvalidDataException("Invalid decoded scene texture size.");
        if (remaining < (embedded ? decodedSize : (long)rowWidth * rowCount * 4))
            throw new InvalidDataException("Decoded scene textures exceed the size limit.");

        byte[] data = input.ReadBytes(length);
        if (compressed)
        {
            var output = new byte[decodedSize];
            if (LZ4Codec.Decode(data.AsSpan(), output.AsSpan()) != decodedSize)
                throw new InvalidDataException("Invalid LZ4 scene texture.");
            data = output;
        }
        if (embedded)
        {
            string extension = ImageExtension(data) ?? throw Unsupported();
            if ((flags & 4) != 0 && extension is not (".gif" or ".png")) throw Unsupported();
            AccountImage(data, ref remaining);
            File.WriteAllBytes(outputBase + extension, data);
            return (extension, width, height);
        }

        if ((flags & 4) != 0) throw Unsupported();
        ReadOnlySpan<byte> rgba = data;
        if (encoding is 8 or 9)
        {
            int channels = encoding == 8 ? 2 : 1;
            var expanded = new byte[width * height * 4];
            for (int i = 0, index = 0; i < expanded.Length; i += 4, index += channels)
            {
                expanded[i] = data[index];
                expanded[i + 1] = channels == 2 ? data[index + 1] : data[index];
                expanded[i + 2] = channels == 2 ? (byte)0 : data[index];
                expanded[i + 3] = 255;
            }
            rgba = expanded;
        }
        else if (encoding != 0)
        {
            var format = encoding switch
            {
                4 => CompressionFormat.Bc3,
                6 => CompressionFormat.Bc2,
                _ => CompressionFormat.Bc1WithAlpha
            };
            rgba = MemoryMarshal.AsBytes(new BcDecoder().DecodeRaw(data, width, height, format).AsSpan());
        }
        remaining -= (long)rowWidth * rowCount * 4;
        using var destination = File.Create(outputBase + ".png");
        WritePng(destination, rgba, width, rowWidth, rowCount);
        return (".png", rowWidth, rowCount);
    }

    public static string? ImageExtension(ReadOnlySpan<byte> image)
    {
        if (image.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return ".png";
        if (image.StartsWith(new byte[] { 255, 216, 255 })) return ".jpg";
        if (image.StartsWith("GIF87a"u8) || image.StartsWith("GIF89a"u8)) return ".gif";
        if (image.Length >= 12 && image.StartsWith("RIFF"u8) && image[8..].StartsWith("WEBP"u8)) return ".webp";
        return null;
    }

    internal static void ValidateStandalone(ReadOnlySpan<byte> image, string extension)
    {
        if (extension == ".bmp")
        {
            ValidateBitmap(image);
            return;
        }
        if (ImageExtension(image) != (extension == ".jpeg" ? ".jpg" : extension))
            throw new InvalidDataException("Формат изображения не соответствует расширению файла.");
        long budget = 256L * 1024 * 1024;
        AccountImage(image, ref budget);
    }

    private static void ValidateBitmap(ReadOnlySpan<byte> image)
    {
        if (image.Length < 26 || !image.StartsWith("BM"u8))
            throw new InvalidDataException("Invalid BMP header.");
        uint dibSize = BinaryPrimitives.ReadUInt32LittleEndian(image[14..]);
        uint pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(image[10..]);
        if (dibSize > image.Length - 14 || pixelOffset < 14 + dibSize || pixelOffset >= image.Length)
            throw new InvalidDataException("Invalid BMP pixel offset.");

        int width;
        long height;
        if (dibSize == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(image[18..]);
            height = BinaryPrimitives.ReadUInt16LittleEndian(image[20..]);
        }
        else if (dibSize is 16 or >= 40)
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(image[18..]);
            height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(image[22..]));
        }
        else throw new InvalidDataException("Unsupported BMP header.");

        if (width is <= 0 or > 8192 || height is <= 0 or > 8192 || width * height * 4 > DataLimit)
            throw new InvalidDataException("BMP dimensions exceed the limit.");
    }

    // Decoded-size accounting is an estimate and excludes decoder overhead.
    internal static void AccountImage(ReadOnlySpan<byte> image, ref long remaining)
    {
        long cost = image.Length;
        if (image.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            if (image.Length < 24 || BinaryPrimitives.ReadUInt32BigEndian(image[8..]) != 13 ||
                !image.Slice(12, 4).SequenceEqual("IHDR"u8))
                throw new InvalidDataException("Invalid PNG header in scene image.");
            uint width = BinaryPrimitives.ReadUInt32BigEndian(image[16..]);
            uint height = BinaryPrimitives.ReadUInt32BigEndian(image[20..]);
            if (width is 0 or > 8192 || height is 0 or > 8192 || (long)width * height * 4 > DataLimit)
                throw new InvalidDataException("Scene PNG dimensions exceed the limit.");
            // Allow for 16-bit RGBA as well as ordinary 8-bit images.
            long canvasCost = (long)width * height * 8;
            cost = Math.Max(cost, PngDecodedCost(image, width, height, canvasCost));
        }
        else if (image.StartsWith("GIF87a"u8) || image.StartsWith("GIF89a"u8))
        {
            if (image.Length < 13) throw new InvalidDataException("Invalid GIF header in scene image.");
            uint width = BinaryPrimitives.ReadUInt16LittleEndian(image[6..]);
            uint height = BinaryPrimitives.ReadUInt16LittleEndian(image[8..]);
            if (width is 0 or > 8192 || height is 0 or > 8192 || (long)width * height * 4 > DataLimit)
                throw new InvalidDataException("Scene GIF dimensions exceed the limit.");
            int frames = CountGifFrames(image, width, height);
            cost = Math.Max(cost, (long)width * height * 4 * frames);
        }
        else if (image.StartsWith(new byte[] { 255, 216, 255 }))
        {
            var (width, height) = JpegDimensions(image);
            if (width is 0 or > 8192 || height is 0 or > 8192 || (long)width * height * 4 > DataLimit)
                throw new InvalidDataException("Scene JPEG dimensions exceed the limit.");
            cost = Math.Max(cost, (long)width * height * 8);
        }
        else if (image.Length >= 12 && image.StartsWith("RIFF"u8) && image[8..].StartsWith("WEBP"u8))
        {
            cost = Math.Max(cost, WebpDecodedCost(image));
        }
        if (cost > remaining) throw new InvalidDataException("Scene images exceed the size limit.");
        remaining -= cost;
    }

    private static long PngDecodedCost(ReadOnlySpan<byte> image, uint width, uint height, long canvasCost)
    {
        int offset = 8;
        uint declaredFrames = 0, frames = 0;
        bool seenImageData = false;
        bool separateDefaultImage = false;
        while (image.Length - offset >= 12)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(image[offset..]);
            if (size > image.Length - offset - 12) throw new InvalidDataException("Truncated PNG chunk.");
            var tag = image.Slice(offset + 4, 4);
            var data = image.Slice(offset + 8, (int)size);
            if (tag.SequenceEqual("acTL"u8))
            {
                if (size != 8 || declaredFrames != 0 || seenImageData)
                    throw new InvalidDataException("Invalid APNG animation control.");
                declaredFrames = BinaryPrimitives.ReadUInt32BigEndian(data);
                if (declaredFrames is 0 or > 1024 || canvasCost * declaredFrames > 256L * 1024 * 1024)
                    throw new InvalidDataException("APNG animation exceeds the frame budget.");
            }
            else if (tag.SequenceEqual("fcTL"u8))
            {
                if (size != 26 || declaredFrames == 0 || ++frames > declaredFrames)
                    throw new InvalidDataException("Invalid APNG frame control.");
                uint frameWidth = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                uint frameHeight = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
                uint left = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
                uint top = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
                if (frameWidth == 0 || frameHeight == 0 || (ulong)left + frameWidth > width ||
                    (ulong)top + frameHeight > height)
                    throw new InvalidDataException("APNG frame exceeds its canvas.");
                if (frames == 1) separateDefaultImage = seenImageData;
            }
            else if (tag.SequenceEqual("IDAT"u8)) seenImageData = true;
            else if (tag.SequenceEqual("IEND"u8))
            {
                if (!seenImageData || frames != declaredFrames)
                    throw new InvalidDataException("PNG image data or APNG frames are missing.");
                long totalCost = canvasCost * Math.Max(1L, frames + (separateDefaultImage ? 1L : 0L));
                if (totalCost > 256L * 1024 * 1024)
                    throw new InvalidDataException("APNG animation exceeds the frame budget.");
                return totalCost;
            }
            offset += (int)size + 12;
        }
        throw new InvalidDataException("PNG end marker is missing.");
    }

    private static long WebpDecodedCost(ReadOnlySpan<byte> image)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(image[4..]) != image.Length - 8)
            throw new InvalidDataException("Invalid WebP container size.");

        int width = 0, height = 0, frames = 0;
        bool extended = false, animated = false, hasImage = false;
        int offset = 12;
        while (offset < image.Length)
        {
            if (image.Length - offset < 8) throw new InvalidDataException("Truncated WebP chunk.");
            var tag = image.Slice(offset, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(image[(offset + 4)..]);
            int start = offset + 8;
            long end = start + (long)size + (size & 1);
            if (end > image.Length) throw new InvalidDataException("Truncated WebP chunk.");
            var data = image.Slice(start, (int)size);

            if (tag.SequenceEqual("VP8X"u8))
            {
                if (offset != 12 || data.Length != 10) throw new InvalidDataException("Invalid WebP extended header.");
                extended = true;
                animated = (data[0] & 2) != 0;
                width = ReadUInt24(data[4..]) + 1;
                height = ReadUInt24(data[7..]) + 1;
                CheckWebpDimensions(width, height);
            }
            else if (tag.SequenceEqual("VP8 "u8) || tag.SequenceEqual("VP8L"u8))
            {
                var (imageWidth, imageHeight) = WebpBitstreamDimensions(tag, data);
                CheckWebpDimensions(imageWidth, imageHeight);
                if (hasImage || animated || (extended && (width != imageWidth || height != imageHeight)))
                    throw new InvalidDataException("WebP image does not match its canvas.");
                hasImage = true;
                width = imageWidth;
                height = imageHeight;
            }
            else if (tag.SequenceEqual("ANMF"u8))
            {
                if (!animated || data.Length < 16) throw new InvalidDataException("Invalid WebP animation frame.");
                int left = 2 * ReadUInt24(data), top = 2 * ReadUInt24(data[3..]);
                int frameWidth = ReadUInt24(data[6..]) + 1, frameHeight = ReadUInt24(data[9..]) + 1;
                if (left + frameWidth > width || top + frameHeight > height)
                    throw new InvalidDataException("WebP animation frame exceeds its canvas.");
                ValidateWebpFrame(data[16..], frameWidth, frameHeight);
                if (++frames > 1024 || (long)width * height * 4 * frames > 256L * 1024 * 1024)
                    throw new InvalidDataException("WebP animation exceeds the frame budget.");
            }
            offset = (int)end;
        }
        if (animated ? frames == 0 : !hasImage) throw new InvalidDataException("WebP contains no image frames.");
        return (long)width * height * 4 * Math.Max(1, frames);
    }

    private static void ValidateWebpFrame(ReadOnlySpan<byte> frame, int frameWidth, int frameHeight)
    {
        bool foundImage = false;
        while (!frame.IsEmpty)
        {
            if (frame.Length < 8) throw new InvalidDataException("Truncated WebP frame chunk.");
            var tag = frame[..4];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(frame[4..]);
            long end = 8L + size + (size & 1);
            if (end > frame.Length) throw new InvalidDataException("Truncated WebP frame chunk.");
            if (tag.SequenceEqual("VP8 "u8) || tag.SequenceEqual("VP8L"u8))
            {
                if (foundImage || WebpBitstreamDimensions(tag, frame.Slice(8, (int)size)) != (frameWidth, frameHeight))
                    throw new InvalidDataException("WebP image does not match its frame.");
                foundImage = true;
            }
            frame = frame[(int)end..];
        }
        if (!foundImage) throw new InvalidDataException("WebP animation frame contains no image.");
    }

    private static (int Width, int Height) WebpBitstreamDimensions(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data)
    {
        if (tag.SequenceEqual("VP8L"u8) && data.Length >= 5 && data[0] == 0x2f)
        {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            return (1 + (int)(bits & 0x3fff), 1 + (int)((bits >> 14) & 0x3fff));
        }
        if (tag.SequenceEqual("VP8 "u8) && data.Length >= 10 && (data[0] & 1) == 0 &&
            data[3] == 0x9d && data[4] == 0x01 && data[5] == 0x2a)
            return (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3fff,
                BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3fff);
        throw new InvalidDataException("Invalid WebP image header.");
    }

    private static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | data[1] << 8 | data[2] << 16;

    private static void CheckWebpDimensions(int width, int height)
    {
        if (width is 0 or > 8192 || height is 0 or > 8192 || (long)width * height * 4 > DataLimit)
            throw new InvalidDataException("Scene WebP dimensions exceed the limit.");
    }

    private static (int Width, int Height) JpegDimensions(ReadOnlySpan<byte> image)
    {
        int offset = 2;
        while (offset < image.Length)
        {
            if (image[offset++] != 0xff) throw new InvalidDataException("Invalid JPEG marker.");
            while (offset < image.Length && image[offset] == 0xff) offset++;
            if (offset >= image.Length) break;
            byte marker = image[offset++];
            if (marker is 0xd9 or 0xda or 0x00) break;
            if (marker is 0xd8 or 0x01 or >= 0xd0 and <= 0xd7) continue;
            if (image.Length - offset < 2) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(image[offset..]);
            if (length < 2 || length > image.Length - offset) break;
            if (marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc))
            {
                if (length < 8) break;
                int components = image[offset + 7];
                if (components == 0 || length != 8 + 3 * components) break;
                return (BinaryPrimitives.ReadUInt16BigEndian(image[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(image[(offset + 3)..]));
            }
            offset += length;
        }
        throw new InvalidDataException("Invalid or unsupported JPEG frame header in scene image.");
    }

    private static int CountGifFrames(ReadOnlySpan<byte> image, uint canvasWidth, uint canvasHeight)
    {
        int offset = 13, frames = 0;
        if ((image[10] & 0x80) != 0) offset += 3 << ((image[10] & 7) + 1);
        if (offset > image.Length) throw new InvalidDataException("Truncated GIF color table.");
        while (offset < image.Length)
        {
            byte kind = image[offset++];
            if (kind == 0x3b)
            {
                if (frames == 0) throw new InvalidDataException("GIF contains no image frames.");
                return frames;
            }
            if (kind == 0x21)
            {
                if (offset >= image.Length) throw new InvalidDataException("Truncated GIF extension.");
                offset++; // Extension label; all following data are length-prefixed sub-blocks.
                SkipGifBlocks(image, ref offset);
                continue;
            }
            if (kind != 0x2c || image.Length - offset < 9) throw new InvalidDataException("Invalid GIF frame descriptor.");
            uint left = BinaryPrimitives.ReadUInt16LittleEndian(image[offset..]);
            uint top = BinaryPrimitives.ReadUInt16LittleEndian(image[(offset + 2)..]);
            uint width = BinaryPrimitives.ReadUInt16LittleEndian(image[(offset + 4)..]);
            uint height = BinaryPrimitives.ReadUInt16LittleEndian(image[(offset + 6)..]);
            byte flags = image[offset + 8];
            offset += 9;
            if (width == 0 || height == 0 || left + width > canvasWidth || top + height > canvasHeight)
                throw new InvalidDataException("GIF frame exceeds its logical canvas.");
            if (++frames > 1024 || (long)canvasWidth * canvasHeight * 4 * frames > 256L * 1024 * 1024)
                throw new InvalidDataException("GIF animation exceeds the frame budget.");
            if ((flags & 0x80) != 0) offset += 3 << ((flags & 7) + 1);
            if (offset >= image.Length) throw new InvalidDataException("Truncated GIF image data.");
            offset++; // LZW minimum code size.
            SkipGifBlocks(image, ref offset);
        }
        throw new InvalidDataException("GIF trailer is missing.");
    }

    private static void SkipGifBlocks(ReadOnlySpan<byte> image, ref int offset)
    {
        while (offset < image.Length)
        {
            int size = image[offset++];
            if (size == 0) return;
            if (size > image.Length - offset) throw new InvalidDataException("Truncated GIF data block.");
            offset += size;
        }
        throw new InvalidDataException("Truncated GIF data blocks.");
    }

    private static string Tag(BinaryReader input)
    {
        byte[] tag = input.ReadBytes(9);
        if (tag.Length != 9 || tag[8] != 0) throw Unsupported();
        return Encoding.ASCII.GetString(tag, 0, 8);
    }

    private static InvalidDataException Unsupported() => new("Формат текстуры сцены не поддерживается. / Unsupported scene texture.");

    private static void WritePng(Stream output, ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(output, "IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var deflater = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int row = 0; row < height; row++)
            {
                deflater.WriteByte(0);
                deflater.Write(rgba.Slice(row * stride * 4, width * 4));
            }
        }
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND"u8, []);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        uint crc = Crc32.Append(Crc32.Append(uint.MaxValue, type), data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        output.Write(number);
    }
}
