using System.Globalization;
using System.Net;
using System.Text;
using Markdig;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public static class MarkdownHtmlRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    public static string RenderHtmlDocument(string markdown, MarkdownTheme theme, string? documentTitle = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var bodyHtml = Markdown.ToHtml(markdown ?? string.Empty, Pipeline);
        var title = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(documentTitle) ? "Markdown Document" : documentTitle);

        var katexDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Kerkenez",
            "tools",
            "katex");
        var katexCssPath = Path.Combine(katexDir, "katex.min.css");
        var katexJsPath = Path.Combine(katexDir, "katex.min.js");
        var katexAutoRenderPath = Path.Combine(katexDir, "auto-render.min.js");

        var localKatexHead = File.Exists(katexCssPath)
            ? $"<link rel=\"stylesheet\" href=\"{new Uri(katexCssPath).AbsoluteUri}\">"
            : string.Empty;
        var localKatexScripts = File.Exists(katexJsPath) && File.Exists(katexAutoRenderPath)
            ? $"<script src=\"{new Uri(katexJsPath).AbsoluteUri}\"></script>" +
              $"<script src=\"{new Uri(katexAutoRenderPath).AbsoluteUri}\"></script>" +
              "<script>document.addEventListener('DOMContentLoaded',function(){renderMathInElement(document.body);});</script>"
            : string.Empty;

        var css = BuildCss(theme);
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\">");
        sb.AppendLine($"  <title>{title}</title>");
        if (localKatexHead.Length > 0) sb.AppendLine("  " + localKatexHead);
        sb.AppendLine("  <style>");
        sb.AppendLine(css);
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <main class=\"md-content\">");
        sb.AppendLine(bodyHtml);
        sb.AppendLine("  </main>");
        if (localKatexScripts.Length > 0) sb.AppendLine("  " + localKatexScripts);
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    public static string BuildCss(MarkdownTheme t)
    {
        var lineHeight = t.LineHeight.ToString("0.##", CultureInfo.InvariantCulture);
        return $$"""
            @page {
              size: {{t.PageSize}};
              margin: {{t.MarginMm}}mm;
            }
            * { box-sizing: border-box; }
            html, body {
              margin: 0;
              padding: 0;
              background-color: {{t.PageBackground}};
              color: {{t.BodyText}};
              font-family: {{t.FontFamily}};
              font-size: {{t.FontSizePx}}px;
              line-height: {{lineHeight}};
              -webkit-print-color-adjust: exact;
              print-color-adjust: exact;
            }
            .md-content { width: 100%; }
            h1 { color: {{t.Heading1Color}}; font-size: 2em; margin: 0.6em 0 0.4em; border-bottom: 1px solid {{t.HorizontalRuleColor}}; padding-bottom: 0.25em; }
            h2 { color: {{t.Heading2Color}}; font-size: 1.5em; margin: 0.9em 0 0.35em; border-bottom: 1px solid {{t.HorizontalRuleColor}}; padding-bottom: 0.15em; }
            h3 { color: {{t.Heading3Color}}; font-size: 1.25em; margin: 0.8em 0 0.3em; }
            h4, h5, h6 { color: {{t.Heading4To6Color}}; margin: 0.7em 0 0.25em; }
            p { margin: 0 0 0.75em; }
            a { color: {{t.LinkColor}}; text-decoration: none; }
            code {
              font-family: {{t.MonoFontFamily}};
              font-size: 0.92em;
              color: {{t.InlineCodeText}};
              background-color: {{t.InlineCodeBackground}};
              padding: 0.12em 0.35em;
              border-radius: 4px;
            }
            pre {
              background-color: {{t.CodeBlockBackground}};
              color: {{t.CodeBlockText}};
              border: 1px solid {{t.TableBorderColor}};
              border-radius: 6px;
              padding: 12px 14px;
              overflow-x: auto;
              page-break-inside: avoid;
            }
            pre code {
              color: {{t.CodeBlockText}};
              background: transparent;
              padding: 0;
            }
            blockquote {
              margin: 0.8em 0;
              padding: 0.55em 1em;
              border-left: 4px solid {{t.BlockquoteBorder}};
              background-color: {{t.BlockquoteBackground}};
              color: {{t.BlockquoteText}};
              page-break-inside: avoid;
            }
            table {
              width: 100%;
              border-collapse: collapse;
              margin: 0.9em 0;
              page-break-inside: avoid;
            }
            th, td {
              border: 1px solid {{t.TableBorderColor}};
              padding: 6px 10px;
              text-align: left;
            }
            th {
              background-color: {{t.TableHeaderBackground}};
              color: {{t.TableHeaderText}};
              font-weight: 600;
            }
            tbody tr:nth-child(even) {
              background-color: {{t.TableStripeBackground}};
            }
            hr {
              border: 0;
              border-top: 1px solid {{t.HorizontalRuleColor}};
              margin: 1.2em 0;
            }
            img { max-width: 100%; height: auto; }
            """;
    }
}
