using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace SextaFeira.Companion;

/// <summary>
/// Transforma Markdown em Word, Excel, PDF e outros. O texto vem de um modelo que leu páginas da internet: HTML vira texto, imagens
/// de fora são ignoradas (abrir uma avisaria o site) e só links http(s) continuam links.
/// </summary>
public sealed partial class Paper
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoLinks().DisableHtml().Build();
    private static readonly CultureInfo PtBr = new("pt-BR");

    private readonly string _markdown;
    private readonly MarkdownDocument _doc;

    public Paper(string markdown)
    {
        _markdown = markdown;
        _doc = Markdown.Parse(markdown, Pipeline);
        foreach (var link in _doc.Descendants<LinkInline>().ToList())
        {
            if (link.IsImage) link.ReplaceBy(new LiteralInline(string.Concat(link.Descendants<LiteralInline>().Select(l => l.Content.ToString()))), false);
            else if (!IsWeb(link.Url)) link.Url = "";
        }
        foreach (var auto in _doc.Descendants<AutolinkInline>().Where(a => !IsWeb(a.Url)).ToList()) auto.ReplaceBy(new LiteralInline(auto.Url));
    }

    private static bool IsWeb(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http";

    public string Title => _doc.Descendants<HeadingBlock>().FirstOrDefault() is { Inline: { } line } ? Plain(line).Trim() : "";
    public bool HasTable => _doc.Descendants<Table>().Any();

    /// <summary>Nulo se este computador não consegue gerar o formato (PDF sem navegador, planilha sem tabela).</summary>
    public async Task<byte[]?> ToAsync(string format, CancellationToken ct) => format switch
    {
        "md" => Encoding.UTF8.GetBytes(_markdown),
        "txt" => Encoding.UTF8.GetBytes(Markdown.ToPlainText(_markdown, Pipeline).ReplaceLineEndings()),
        "html" => Encoding.UTF8.GetBytes(Html()),
        "docx" => Docx(),
        "xlsx" => HasTable ? Xlsx() : null,
        "csv" => HasTable ? Csv() : null,
        "pdf" => await PdfAsync(ct),
        _ => null,
    };

    private static string Plain(ContainerInline inline) => string.Concat(inline.Descendants().Select(i => i switch
    {
        LiteralInline l => l.Content.ToString(), CodeInline c => c.Content, LineBreakInline => " ", AutolinkInline a => a.Url, HtmlEntityInline e => e.Transcoded.ToString(), _ => "",
    }));

    // ── HTML e PDF ───────────────────────────────────────────────────────────

    internal string Html() => $$"""
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
        <title>{{WebUtility.HtmlEncode(Title)}}</title><style>
        @page { margin: 22mm 20mm } body { font: 11.5pt/1.55 Georgia, 'Times New Roman', serif; color: #1c1c1c; max-width: 44em; margin: 0 auto; padding: 1.5em; overflow-wrap: anywhere }
        @media print { body { padding: 0; max-width: none } } h1, h2, h3 { font-family: 'Segoe UI', Helvetica, Arial, sans-serif; line-height: 1.25; break-after: avoid } h1 { font-size: 21pt } h2 { font-size: 15pt; margin-top: 1.6em } h3 { font-size: 12.5pt }
        a { color: #14507a } table { border-collapse: collapse; width: 100%; margin: 1em 0; font-size: 10.5pt } th, td { border: 1px solid #b8b8b8; padding: 5px 8px; text-align: left; vertical-align: top } th { background: #eee } tr { break-inside: avoid }
        pre { background: #f4f4f4; padding: 10px; white-space: pre-wrap } blockquote { margin: 1em 0; padding-left: 1em; border-left: 3px solid #bbb }
        </style></head><body>{{_doc.ToHtml(Pipeline)}}</body></html>
        """;

    private async Task<byte[]?> PdfAsync(CancellationToken ct)
    {
        if (Browser() is not { } browser) return null;
        var folder = Directory.CreateTempSubdirectory("sexta-pdf-").FullName;
        try
        {
            var (page, pdf) = (Path.Combine(folder, "pagina.html"), Path.Combine(folder, "saida.pdf"));
            await File.WriteAllTextAsync(page, Html(), ct);
            await Shell.RunAsync(browser, ["--headless", "--disable-gpu", "--no-first-run", "--disable-extensions", "--no-pdf-header-footer",
                $"--user-data-dir={Path.Combine(folder, "perfil")}", $"--print-to-pdf={pdf}", new Uri(page).AbsoluteUri], folder, ct, TimeSpan.FromSeconds(60));
            return File.Exists(pdf) ? await File.ReadAllBytesAsync(pdf, ct) : null;
        }
        finally { Scratch.Drop(folder); }
    }

    /// <summary>Todo Windows traz o Edge; nos outros, um Chrome ou Chromium.</summary>
    private static string? Browser()
    {
        if (OperatingSystem.IsWindows())
            return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }.Select(Environment.GetFolderPath)
                .SelectMany(d => new[] { Path.Combine(d, "Microsoft", "Edge", "Application", "msedge.exe"), Path.Combine(d, "Google", "Chrome", "Application", "chrome.exe") }).FirstOrDefault(File.Exists);
        if (OperatingSystem.IsMacOS())
            return new[] { "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge", "/Applications/Chromium.app/Contents/MacOS/Chromium" }.FirstOrDefault(File.Exists);
        return new[] { "google-chrome", "chromium", "chromium-browser", "microsoft-edge" }.Select(Shell.Find).FirstOrDefault(f => f != null);
    }

    // ── Word ─────────────────────────────────────────────────────────────────

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        Pack = "http://schemas.openxmlformats.org/package/2006/relationships", Types = "http://schemas.openxmlformats.org/package/2006/content-types", S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.", SheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

    private static XAttribute Val(object v) => new(W + "val", v);
    private static XElement El(string name, params object?[] content) => new(W + name, content);

    private byte[] Docx()
    {
        var (links, lists) = (new List<string>(), new List<int>()); // lists: início de cada lista numerada; cada uma recomeça a contagem
        var body = El("body", _doc.SelectMany(b => Block(b, 0, null, links, lists)),
            El("sectPr", El("pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)), El("pgMar", new[] { "top", "right", "bottom", "left" }.Select(s => new XAttribute(W + s, 1304)), new XAttribute(W + "header", 708), new XAttribute(W + "footer", 708), new XAttribute(W + "gutter", 0))));

        XElement Level(int i, bool numbered) => El("lvl", new XAttribute(W + "ilvl", i), El("start", Val(1)), El("numFmt", Val(numbered ? "decimal" : "bullet")), El("lvlText", Val(numbered ? $"%{i + 1}." : "•")), El("lvlJc", Val("left")),
            El("pPr", El("ind", new XAttribute(W + "left", 720 * (i + 1)), new XAttribute(W + "hanging", 360))));
        XElement Abstract(int id, bool numbered) => El("abstractNum", new XAttribute(W + "abstractNumId", id), El("multiLevelType", Val("hybridMultilevel")), Enumerable.Range(0, 9).Select(i => Level(i, numbered)));
        var numbering = El("numbering", Abstract(0, false), Abstract(1, true), El("num", new XAttribute(W + "numId", 1), El("abstractNumId", Val(0))),
            lists.Select((start, i) => El("num", new XAttribute(W + "numId", i + 2), El("abstractNumId", Val(1)), Enumerable.Range(0, 9).Select(l => El("lvlOverride", new XAttribute(W + "ilvl", l), El("startOverride", Val(l == 0 ? start : 1)))))));

        return Zip(
            ("[Content_Types].xml", ContentTypes(("/word/document.xml", WordType + "document.main+xml"), ("/word/styles.xml", WordType + "styles+xml"), ("/word/numbering.xml", WordType + "numbering+xml"))),
            ("_rels/.rels", Rels([("rId1", "officeDocument", "word/document.xml", false)])),
            ("word/_rels/document.xml.rels", Rels([("rId1", "styles", "styles.xml", false), ("rId2", "numbering", "numbering.xml", false), .. links.Select((l, i) => ($"link{i}", "hyperlink", l, true))])),
            ("word/styles.xml", Styles()), ("word/numbering.xml", numbering),
            ("word/document.xml", new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R), body)));
    }

    private static XElement Styles()
    {
        XElement Fonts(string f) => El("rFonts", new XAttribute(W + "ascii", f), new XAttribute(W + "hAnsi", f), new XAttribute(W + "cs", f));
        XElement Heading(int n, int size) => El("style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", $"Heading{n}"), El("name", Val($"heading {n}")), El("basedOn", Val("Normal")), El("next", Val("Normal")), El("qFormat"),
            El("pPr", El("keepNext"), El("spacing", new XAttribute(W + "before", n == 1 ? 0 : 320), new XAttribute(W + "after", 120)), El("outlineLvl", Val(n - 1))), El("rPr", El("b"), El("sz", Val(size))));
        return El("styles", new XAttribute(XNamespace.Xmlns + "w", W),
            El("docDefaults", El("rPrDefault", El("rPr", Fonts("Calibri"), El("sz", Val(22)), El("lang", Val("pt-BR")))), El("pPrDefault", El("pPr", El("spacing", new XAttribute(W + "after", 140), new XAttribute(W + "line", 276), new XAttribute(W + "lineRule", "auto"))))),
            El("style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "default", 1), new XAttribute(W + "styleId", "Normal"), El("name", Val("Normal")), El("qFormat")),
            Heading(1, 40), Heading(2, 30), Heading(3, 25), Heading(4, 23));
    }

    private static IEnumerable<XElement> Block(Block block, int level, int? list, List<string> links, List<int> lists)
    {
        switch (block)
        {
            case HeadingBlock h: yield return Para(h.Inline, El("pStyle", Val($"Heading{Math.Min(h.Level, 4)}"))); break;
            case ParagraphBlock p: yield return Para(p.Inline, list is { } id ? El("numPr", El("ilvl", Val(Math.Min(level, 8))), El("numId", Val(id))) : null); break;
            case ListBlock l:
                var number = 1;
                if (l.IsOrdered) { lists.Add(int.TryParse(l.OrderedStart, out var start) ? start : 1); number = lists.Count + 1; }
                foreach (var item in l.OfType<ListItemBlock>())
                {
                    var first = true; // só o primeiro parágrafo do item leva o marcador
                    foreach (var child in item)
                    {
                        foreach (var x in child is ListBlock ? Block(child, level + 1, null, links, lists) : Block(child, level, first ? number : null, links, lists)) yield return x;
                        first = false;
                    }
                }
                break;
            case QuoteBlock q:
                foreach (var x in q.SelectMany(b => Block(b, level, null, links, lists)))
                {
                    if (x.Element(W + "pPr") is { } props) props.Add(El("ind", new XAttribute(W + "left", 480))); else x.AddFirst(El("pPr", El("ind", new XAttribute(W + "left", 480))));
                    yield return x;
                }
                break;
            case CodeBlock c:
                foreach (var line in c.Lines.ToString().Split('\n')) yield return El("p", El("pPr", El("spacing", new XAttribute(W + "after", 0))), Run(line, false, false, true));
                break;
            case ThematicBreakBlock: yield return El("p", El("pPr", El("pBdr", El("bottom", Val("single"), new XAttribute(W + "sz", 6), new XAttribute(W + "space", 1), new XAttribute(W + "color", "999999"))))); break;
            case Table t:
                var columns = t.OfType<TableRow>().Max(r => r.Count);
                yield return El("tbl",
                    El("tblPr", El("tblW", new XAttribute(W + "w", 5000), new XAttribute(W + "type", "pct")), El("tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(s => El(s, Val("single"), new XAttribute(W + "sz", 4), new XAttribute(W + "space", 0), new XAttribute(W + "color", "B0B0B0"))))),
                    El("tblGrid", Enumerable.Range(0, columns).Select(_ => El("gridCol", new XAttribute(W + "w", 9298 / columns)))),
                    t.OfType<TableRow>().Select(r => El("tr", El("trPr", El("cantSplit"), r.IsHeader ? El("tblHeader") : null), Enumerable.Range(0, columns).Select(i =>
                        El("tc", El("tcPr", El("tcW", new XAttribute(W + "w", 9298 / columns), new XAttribute(W + "type", "dxa")), r.IsHeader ? El("shd", Val("clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", "EEEEEE")) : null),
                            Para(i < r.Count && ((TableCell)r[i]).OfType<ParagraphBlock>().FirstOrDefault()?.Inline is { } cell ? cell : null, null, r.IsHeader))))));
                yield return El("p"); // o Word exige um parágrafo depois da tabela
                break;
            case ContainerBlock box: foreach (var x in box.SelectMany(b => Block(b, level, list, links, lists))) yield return x; break;
        }

        XElement Para(ContainerInline? inline, XElement? props, bool bold = false) => El("p", props == null ? null : El("pPr", props), inline == null ? null : Runs(inline, bold, false, links));
    }

    private static IEnumerable<XElement> Runs(ContainerInline box, bool bold, bool italic, List<string> links)
    {
        foreach (var i in box)
            switch (i)
            {
                case LiteralInline l: yield return Run(l.Content.ToString(), bold, italic); break;
                case CodeInline c: yield return Run(c.Content, bold, italic, true); break;
                case HtmlEntityInline e: yield return Run(e.Transcoded.ToString(), bold, italic); break;
                case LineBreakInline b: yield return b.IsHard ? El("r", El("br")) : Run(" ", bold, italic); break;
                case AutolinkInline a: links.Add(a.Url); yield return Link(links.Count - 1, [Run(a.Url, bold, italic, link: true)]); break;
                case EmphasisInline em: foreach (var r in Runs(em, bold || em.DelimiterCount >= 2, italic || em.DelimiterCount % 2 == 1, links)) yield return r; break;
                case LinkInline { Url: { Length: > 0 } url } l:
                    links.Add(url);
                    var id = links.Count - 1;
                    yield return Link(id, l.OfType<LiteralInline>().Any() || l.Any() ? [Run(Plain(l), bold, italic, link: true)] : [Run(url, bold, italic, link: true)]);
                    break;
                case ContainerInline c: foreach (var r in Runs(c, bold, italic, links)) yield return r; break;
            }
    }

    private static XElement Link(int id, IEnumerable<XElement> runs) => El("hyperlink", new XAttribute(R + "id", $"link{id}"), runs);

    private static XElement Run(string text, bool bold, bool italic, bool code = false, bool link = false) => El("r",
        El("rPr", code ? El("rFonts", new XAttribute(W + "ascii", "Consolas"), new XAttribute(W + "hAnsi", "Consolas")) : null, bold ? El("b") : null, italic ? El("i") : null, link ? El("color", Val("14507A")) : null, link ? El("u", Val("single")) : null),
        El("t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(text)));

    // ── Planilhas ────────────────────────────────────────────────────────────

    private List<List<string>> Rows(Table t) => t.OfType<TableRow>().Select(r => r.OfType<TableCell>().Select(c => Clean(c.OfType<ParagraphBlock>().FirstOrDefault()?.Inline is { } i ? Plain(i).Trim() : "")).ToList()).ToList();

    [GeneratedRegex(@"^-?(?:0|[1-9]\d{0,2}(?:\.\d{3})+|[1-9]\d*)(?:,\d+)?$")] private static partial Regex Number();

    private byte[] Xlsx()
    {
        var tables = _doc.Descendants<Table>().Select(Rows).ToList();
        // Tudo entra como texto ou número, nunca como fórmula: "=..." vindo de uma página não executa nada.
        XElement Cell(string v) => Number().IsMatch(v) && v.Length <= 15
            ? new XElement(S + "c", new XElement(S + "v", decimal.Parse(v, NumberStyles.Number, PtBr).ToString(CultureInfo.InvariantCulture)))
            : new XElement(S + "c", new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), v)));
        XElement Sheet(List<List<string>> rows) => new(S + "worksheet",
            new XElement(S + "cols", Enumerable.Range(0, rows.Max(r => r.Count)).Select(i => new XElement(S + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("customWidth", 1),
                new XAttribute("width", Math.Clamp(rows.Max(r => i < r.Count ? r[i].Length : 0) + 2, 8, 60))))),
            new XElement(S + "sheetData", rows.Select(r => new XElement(S + "row", r.Select(Cell)))));
        var ids = Enumerable.Range(1, tables.Count).ToList();
        return Zip([
            ("[Content_Types].xml", ContentTypes([("/xl/workbook.xml", SheetType + "sheet.main+xml"), .. ids.Select(i => ($"/xl/worksheets/sheet{i}.xml", SheetType + "worksheet+xml"))])),
            ("_rels/.rels", Rels([("rId1", "officeDocument", "xl/workbook.xml", false)])),
            ("xl/_rels/workbook.xml.rels", Rels([.. ids.Select(i => ($"rId{i}", "worksheet", $"worksheets/sheet{i}.xml", false))])),
            ("xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R), new XElement(S + "sheets", ids.Select(i => new XElement(S + "sheet", new XAttribute("name", $"Tabela {i}"), new XAttribute("sheetId", i), new XAttribute(R + "id", $"rId{i}")))))),
            .. tables.Select((t, i) => ($"xl/worksheets/sheet{i + 1}.xml", Sheet(t)))]);
    }

    private byte[] Csv()
    {
        // Ponto e vírgula e BOM: é assim que o Excel em português abre certo. O apóstrofo impede que um texto vire fórmula.
        static string Field(string v)
        {
            if (v.Length > 0 && "=+-@\t".Contains(v[0]) && !Number().IsMatch(v)) v = "'" + v;
            return v.IndexOfAny([';', '"', '\n']) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(string.Join("\r\n", Rows(_doc.Descendants<Table>().First()).Select(r => string.Join(';', r.Select(Field)))) + "\r\n")];
    }

    // ── Pacote do Office ─────────────────────────────────────────────────────

    private static string Clean(string s) => new(s.Where((c, i) => System.Xml.XmlConvert.IsXmlChar(c)
        || char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) || char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(s[i - 1])).ToArray());

    private static XElement ContentTypes(params (string Part, string Type)[] parts) => new(Types + "Types",
        new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
        new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
        parts.Select(p => new XElement(Types + "Override", new XAttribute("PartName", p.Part), new XAttribute("ContentType", p.Type))));

    private static XElement Rels((string Id, string Type, string Target, bool External)[] items) => new(Pack + "Relationships", items.Select(r =>
        new XElement(Pack + "Relationship", new XAttribute("Id", r.Id), new XAttribute("Type", Office + r.Type), new XAttribute("Target", r.Target), r.External ? new XAttribute("TargetMode", "External") : null)));

    private static byte[] Zip(params (string Name, XElement Content)[] parts)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (var (name, content) in parts)
            {
                using var stream = zip.CreateEntry(name).Open();
                new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), content).Save(stream, SaveOptions.DisableFormatting);
            }
        return memory.ToArray();
    }
}

/// <summary>Pastas de rascunho criadas pelo próprio ajudante.</summary>
public static class Scratch
{
    public static void Drop(string folder)
    {
        // O navegador ainda pode segurar um arquivo por um instante. Se não der, o sistema limpa a pasta temporária depois.
        for (var i = 0; i < 5; i++)
        {
            try { Directory.Delete(folder, true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }
}
