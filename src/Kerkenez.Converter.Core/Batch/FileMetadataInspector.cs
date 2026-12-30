using System.Buffers.Binary;
using System.Globalization;

namespace Kerkenez.Converter.Core.Batch;

public sealed record FileMetadataInfo(
    string FullPath,
    string FileName,
    string DirectoryPath,
    string Extension,
    long SizeBytes,
    int? PixelWidth = null,
    int? PixelHeight = null);

public static class FileMetadataInspector
{
    public static FileMetadataInfo Inspect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        var full = Path.GetFullPath(filePath);
        var fileName = Path.GetFileName(full);
        var dir = Path.GetDirectoryName(full) ?? string.Empty;
        var ext = Path.GetExtension(full).ToLowerInvariant();
        long sizeBytes = 0;
        int? width = null;
        int? height = null;

        if (File.Exists(full))
        {
            try
            {
                var info = new FileInfo(full);
                sizeBytes = info.Length;
                if (sizeBytes >= 10 && IsHeaderInspectableImage(ext))
                {
                    (width, height) = TryReadImageDimensions(full, ext);
                }
            }
            catch
            {
                // Best-effort metadata inspection; never fail workspace addition.
            }
        }

        return new FileMetadataInfo(full, fileName, dir, ext, sizeBytes, width, height);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "-" + FormatBytes(-bytes);
        if (bytes < 1024) return $"{bytes} B";

        double kb = bytes / 1024d;
        if (kb < 1024) return $"{kb.ToString("0.#", CultureInfo.InvariantCulture)} KB";

        double mb = kb / 1024d;
        if (mb < 1024) return $"{mb.ToString("0.##", CultureInfo.InvariantCulture)} MB";

        double gb = mb / 1024d;
        return $"{gb.ToString("0.##", CultureInfo.InvariantCulture)} GB";
    }

    private static bool IsHeaderInspectableImage(string ext) =>
        ext is ".png" or ".gif" or ".bmp" or ".jpg" or ".jpeg";

    private static (int? Width, int? Height) TryReadImageDimensions(string path, string ext)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return ext switch
        {
            ".png" => ReadPngDimensions(stream),
            ".gif" => ReadGifDimensions(stream),
            ".bmp" => ReadBmpDimensions(stream),
            ".jpg" or ".jpeg" => ReadJpegDimensions(stream),
            _ => (null, null)
        };
    }

    private static (int? Width, int? Height) ReadPngDimensions(Stream stream)
    {
        Span<byte> buf = stackalloc byte[24];
        if (stream.Read(buf) < 24) return (null, null);

        // PNG signature + IHDR chunk length/type
        ReadOnlySpan<byte> sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (!buf[..8].SequenceEqual(sig)) return (null, null);
        if (buf[12] != (byte)'I' || buf[13] != (byte)'H' || buf[14] != (byte)'D' || buf[15] != (byte)'R')
        {
            return (null, null);
        }

        var w = BinaryPrimitives.ReadInt32BigEndian(buf.Slice(16, 4));
        var h = BinaryPrimitives.ReadInt32BigEndian(buf.Slice(20, 4));
        return w > 0 && h > 0 ? (w, h) : (null, null);
    }

    private static (int? Width, int? Height) ReadGifDimensions(Stream stream)
    {
        Span<byte> buf = stackalloc byte[10];
        if (stream.Read(buf) < 10) return (null, null);

        if (buf[0] != (byte)'G' || buf[1] != (byte)'I' || buf[2] != (byte)'F')
        {
            return (null, null);
        }

        var w = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(6, 2));
        var h = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(8, 2));
        return w > 0 && h > 0 ? (w, h) : (null, null);
    }

    private static (int? Width, int? Height) ReadBmpDimensions(Stream stream)
    {
        Span<byte> buf = stackalloc byte[26];
        var read = stream.Read(buf);
        if (read < 22 || buf[0] != (byte)'B' || buf[1] != (byte)'M') return (null, null);

        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(14, 4));
        if (headerSize == 12 && read >= 22)
        {
            // OS/2 BITMAPCOREHEADER
            var w = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(18, 2));
            var h = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(20, 2));
            return w > 0 && h > 0 ? (w, h) : (null, null);
        }

        if (headerSize >= 40 && read >= 26)
        {
            var w = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(18, 4));
            var h = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(22, 4)));
            return w > 0 && h > 0 ? (w, h) : (null, null);
        }

        return (null, null);
    }

    private static (int? Width, int? Height) ReadJpegDimensions(Stream stream)
    {
        if (stream.ReadByte() != 0xFF || stream.ReadByte() != 0xD8)
        {
            return (null, null);
        }

        Span<byte> buf = stackalloc byte[7];
        while (true)
        {
            var b = stream.ReadByte();
            if (b < 0) return (null, null);
            if (b != 0xFF) continue;

            // Skip fill bytes (0xFF)
            do
            {
                b = stream.ReadByte();
                if (b < 0) return (null, null);
            } while (b == 0xFF);

            if (b is 0xD8 or 0xD9) return (null, null); // SOI/EOI
            if (b is >= 0xD0 and <= 0xD7 || b == 0x01) continue; // RSTn / TEM (no length)

            var lenHi = stream.ReadByte();
            var lenLo = stream.ReadByte();
            if (lenHi < 0 || lenLo < 0) return (null, null);
            var segLen = (lenHi << 8) | lenLo;
            if (segLen < 2) return (null, null);

            // SOF0..SOF3, SOF5..SOF7, SOF9..SOF11, SOF13..SOF15
            var isSof = b is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7
                or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

            if (isSof && segLen >= 7)
            {
                if (stream.Read(buf) < 7) return (null, null);
                var h = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(1, 2));
                var w = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(3, 2));
                return w > 0 && h > 0 ? (w, h) : (null, null);
            }

            if (b == 0xDA) return (null, null); // Start of Scan; no SOF before image data.

            var toSkip = segLen - 2;
            if (stream.CanSeek)
            {
                stream.Seek(toSkip, SeekOrigin.Current);
            }
            else
            {
                for (var i = 0; i < toSkip; i++)
                {
                    if (stream.ReadByte() < 0) return (null, null);
                }
            }
        }
    }
}
