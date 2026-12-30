using System.Globalization;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using QRCoder;

namespace Kerkenez.Converter.Core.Tools.Utilities;

public sealed class QrCodeTool : IConversionTool
{
    public const string ToolId = "util-qr";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.NoFileInput,
        Title: "Offline QR Code Generator",
        Description: "Generates PNG or SVG QR codes locally for URLs, plain text, or Wi-Fi credentials with custom colors.",
        CliCommand: "util qr",
        CliAliases: ["makeqr"],
        SupportedExtensions: [],
        Options:
        [
            new ToolOptionDefinition("payload-type", "Payload type", "Plain text/URL or Wi-Fi credentials.", ToolOptionKind.Enum, "text", ["text", "wifi"], Choices:
            [
                new("text", "Text / URL", Details: "Link or message"),
                new("wifi", "Wi-Fi Network", Details: "SSID & password")
            ]),
            new ToolOptionDefinition("format", "Output format", "Raster PNG or vector SVG.", ToolOptionKind.Enum, "png", ["png", "svg"], Choices:
            [
                new("png", "PNG", Details: "Raster image"),
                new("svg", "SVG", Details: "Scalable vector")
            ]),
            new ToolOptionDefinition("ecc", "Error correction", "QR error correction level (L/M/Q/H).", ToolOptionKind.Enum, "M", ["L", "M", "Q", "H"], Choices:
            [
                new("L", "Low (L)", Details: "7% recovery"),
                new("M", "Medium (M)", Details: "15% recovery"),
                new("Q", "Quartile (Q)", Details: "25% recovery"),
                new("H", "High (H)", Details: "30% recovery")
            ]),
            new ToolOptionDefinition("pixels-per-module", "Module size (px)", "Pixel size per QR module.", ToolOptionKind.Integer, 16, MinValue: 4, MaxValue: 64),
            new ToolOptionDefinition("foreground", "Foreground color", "Hex color for QR modules.", ToolOptionKind.Color, "#000000"),
            new ToolOptionDefinition("background", "Background color", "Hex color for QR background.", ToolOptionKind.Color, "#FFFFFF"),
            new ToolOptionDefinition("quiet-zone", "Quiet zone", "Include standard white border margin.", ToolOptionKind.Boolean, true),
            new ToolOptionDefinition("wifi-ssid", "Wi-Fi SSID", "Network name (wifi payload type).", ToolOptionKind.String, VisibleWhenOptionKey: "payload-type", VisibleWhenOptionValue: "wifi"),
            new ToolOptionDefinition("wifi-password", "Wi-Fi password", "Network password (wifi payload type).", ToolOptionKind.String, VisibleWhenOptionKey: "payload-type", VisibleWhenOptionValue: "wifi"),
            new ToolOptionDefinition("wifi-auth", "Wi-Fi security", "Authentication type.", ToolOptionKind.Enum, "WPA", ["WPA", "WEP", "nopass"], Choices:
            [
                new("WPA", "WPA / WPA2", Details: "Recommended"),
                new("WEP", "WEP", Details: "Legacy"),
                new("nopass", "Open", Details: "No password")
            ], VisibleWhenOptionKey: "payload-type", VisibleWhenOptionValue: "wifi"),
            new ToolOptionDefinition("wifi-hidden", "Hidden network", "Mark Wi-Fi SSID as hidden.", ToolOptionKind.Boolean, false, VisibleWhenOptionKey: "payload-type", VisibleWhenOptionValue: "wifi")
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            return string.Empty;
        }

        var format = options.GetString("format", "png")!.ToLowerInvariant();
        var trimmed = outputDirectoryOrFile.Trim();
        var isDir = Directory.Exists(trimmed)
            || trimmed.EndsWith(Path.DirectorySeparatorChar)
            || trimmed.EndsWith(Path.AltDirectorySeparatorChar)
            || !Path.HasExtension(trimmed);

        return isDir ? Path.Combine(Path.GetFullPath(trimmed), $"qrcode.{format}") : Path.GetFullPath(trimmed);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payloadType = request.Options.GetString("payload-type", "text")!.ToLowerInvariant();
        var format = request.Options.GetString("format", "png")!.ToLowerInvariant();
        var eccStr = request.Options.GetString("ecc", "M")!.ToUpperInvariant();
        var ppm = request.Options.GetInt("pixels-per-module", 16);
        var fgHex = request.Options.GetString("foreground", "#000000")!;
        var bgHex = request.Options.GetString("background", "#FFFFFF")!;
        var quietZone = request.Options.GetBool("quiet-zone", true);

        string payload;
        if (payloadType == "wifi")
        {
            var ssid = request.Options.GetString("wifi-ssid");
            if (string.IsNullOrWhiteSpace(ssid)) ssid = request.TextInput;
            if (string.IsNullOrWhiteSpace(ssid))
            {
                return new ConversionResult(false, [], 0, 0, ErrorMessage: "Wi-Fi SSID is required (pass --wifi-ssid or --text).");
            }
            var password = request.Options.GetString("wifi-password") ?? string.Empty;
            var auth = request.Options.GetString("wifi-auth", "WPA")!;
            var hidden = request.Options.GetBool("wifi-hidden", false);
            payload = $"WIFI:T:{auth};S:{EscapeWifi(ssid)};P:{EscapeWifi(password)};H:{(hidden ? "true" : "false")};;";
        }
        else
        {
            payload = request.TextInput ?? string.Empty;
            if (string.IsNullOrWhiteSpace(payload))
            {
                return new ConversionResult(false, [], 0, 0, ErrorMessage: "QR text or URL input cannot be empty (pass --text or --stdin).");
            }
        }

        var inputBytes = Encoding.UTF8.GetByteCount(payload);
        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                string.IsNullOrWhiteSpace(request.OutputPath) ? [] : [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would generate {format.ToUpperInvariant()} QR code ({payload.Length} chars, ECC {eccStr}).");
        }

        var eccLevel = eccStr switch
        {
            "L" => QRCodeGenerator.ECCLevel.L,
            "Q" => QRCodeGenerator.ECCLevel.Q,
            "H" => QRCodeGenerator.ECCLevel.H,
            _ => QRCodeGenerator.ECCLevel.M
        };

        using var qrGen = new QRCodeGenerator();
        using var qrData = qrGen.CreateQrCode(payload, eccLevel);

        var metadata = new Dictionary<string, string>
        {
            ["format"] = format,
            ["ecc"] = eccStr,
            ["payload"] = payload
        };

        byte[] outputData;
        if (format == "svg")
        {
            var svgCode = new SvgQRCode(qrData);
            var svg = svgCode.GetGraphic(ppm, fgHex, bgHex, quietZone);
            outputData = Encoding.UTF8.GetBytes(svg);
            if (string.IsNullOrWhiteSpace(request.OutputPath))
            {
                metadata["svg"] = svg;
            }
        }
        else
        {
            var darkRgba = ParseHexRgba(fgHex, [0, 0, 0, 255]);
            var lightRgba = ParseHexRgba(bgHex, [255, 255, 255, 255]);
            var pngCode = new PngByteQRCode(qrData);
            outputData = pngCode.GetGraphic(ppm, darkRgba, lightRgba, quietZone);
            if (string.IsNullOrWhiteSpace(request.OutputPath))
            {
                metadata["pngBase64"] = Convert.ToBase64String(outputData);
            }
        }

        var outputPaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.OutputPath))
        {
            ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
            await File.WriteAllBytesAsync(request.OutputPath, outputData, cancellationToken).ConfigureAwait(false);
            outputPaths.Add(request.OutputPath);
        }

        progress?.Report(new ConversionProgress(1d, "QR code generated"));
        return new ConversionResult(
            true,
            outputPaths,
            inputBytes,
            outputData.Length,
            outputPaths.Count > 0
                ? $"Generated {format.ToUpperInvariant()} QR code -> '{Path.GetFileName(request.OutputPath)}'."
                : $"Generated {format.ToUpperInvariant()} QR code ({outputData.Length} bytes).",
            Metadata: metadata);
    }

    private static string EscapeWifi(string input) =>
        input
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace(":", "\\:")
            .Replace("\"", "\\\"");

    private static byte[] ParseHexRgba(string hex, byte[] fallback)
    {
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 3)
        {
            clean = $"{clean[0]}{clean[0]}{clean[1]}{clean[1]}{clean[2]}{clean[2]}";
        }

        if (clean.Length == 6 &&
            byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return [r, g, b, 255];
        }

        if (clean.Length == 8 &&
            byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r8) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g8) &&
            byte.TryParse(clean[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b8))
        {
            return [r8, g8, b8, a];
        }

        return fallback;
    }
}
