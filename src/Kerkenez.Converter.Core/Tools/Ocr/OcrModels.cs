namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed record OcrWordBox(
    string Text,
    double X,
    double Y,
    double Width,
    double Height);

public sealed record OcrLineResult(
    string Text,
    IReadOnlyList<OcrWordBox> Words);

public sealed record OcrPageResult(
    string FullText,
    string LanguageTag,
    int ImageWidth,
    int ImageHeight,
    IReadOnlyList<OcrLineResult> Lines);
