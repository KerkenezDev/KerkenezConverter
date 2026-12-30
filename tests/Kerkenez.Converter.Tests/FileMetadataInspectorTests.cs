using System.Buffers.Binary;
using System.IO;
using Kerkenez.Converter.Core.Batch;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class FileMetadataInspectorTests : IDisposable
{
    private readonly string _root;

    public FileMetadataInspectorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Inspect_ReadsPngDimensions()
    {
        var path = Path.Combine(_root, "sample.png");
        var bytes = new byte[24];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        bytes[12] = (byte)'I'; bytes[13] = (byte)'H'; bytes[14] = (byte)'D'; bytes[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), 1920);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), 1080);
        File.WriteAllBytes(path, bytes);

        var meta = FileMetadataInspector.Inspect(path);
        Assert.Equal(1920, meta.PixelWidth);
        Assert.Equal(1080, meta.PixelHeight);
        Assert.Equal(24, meta.SizeBytes);
    }

    [Fact]
    public void Inspect_ReadsGifDimensions()
    {
        var path = Path.Combine(_root, "sample.gif");
        var bytes = new byte[10];
        bytes[0] = (byte)'G'; bytes[1] = (byte)'I'; bytes[2] = (byte)'F';
        bytes[3] = (byte)'8'; bytes[4] = (byte)'9'; bytes[5] = (byte)'a';
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6, 2), 640);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8, 2), 480);
        File.WriteAllBytes(path, bytes);

        var meta = FileMetadataInspector.Inspect(path);
        Assert.Equal(640, meta.PixelWidth);
        Assert.Equal(480, meta.PixelHeight);
    }

    [Fact]
    public void Inspect_ReadsBmpDimensions()
    {
        var path = Path.Combine(_root, "sample.bmp");
        var bytes = new byte[26];
        bytes[0] = (byte)'B'; bytes[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18, 4), 800);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22, 4), -600); // top-down BMP
        File.WriteAllBytes(path, bytes);

        var meta = FileMetadataInspector.Inspect(path);
        Assert.Equal(800, meta.PixelWidth);
        Assert.Equal(600, meta.PixelHeight);
    }

    [Fact]
    public void Inspect_ReadsJpegSof0Dimensions()
    {
        var path = Path.Combine(_root, "sample.jpg");
        // SOI + APP0 (length 4) + SOF0 (length 11: prec + H + W + ...)
        byte[] bytes =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00,
            0xFF, 0xC0, 0x00, 0x0B, 0x08,
            0x02, 0xD0, // height = 720
            0x05, 0x00, // width = 1280
            0x01, 0x01, 0x11, 0x00
        ];
        File.WriteAllBytes(path, bytes);

        var meta = FileMetadataInspector.Inspect(path);
        Assert.Equal(1280, meta.PixelWidth);
        Assert.Equal(720, meta.PixelHeight);
    }

    [Fact]
    public void Inspect_NonImageFile_ReturnsNullDimensions_AndFormatBytesWorks()
    {
        var path = Path.Combine(_root, "notes.txt");
        File.WriteAllText(path, "hello");

        var meta = FileMetadataInspector.Inspect(path);
        Assert.Null(meta.PixelWidth);
        Assert.Null(meta.PixelHeight);
        Assert.Equal(".txt", meta.Extension);

        Assert.Equal("0 B", FileMetadataInspector.FormatBytes(0));
        Assert.Equal("512 B", FileMetadataInspector.FormatBytes(512));
        Assert.Equal("1.5 KB", FileMetadataInspector.FormatBytes(1536));
        Assert.Equal("2 MB", FileMetadataInspector.FormatBytes(2 * 1024 * 1024));
        Assert.Equal("1.25 GB", FileMetadataInspector.FormatBytes((long)(1.25 * 1024 * 1024 * 1024)));
    }
}
