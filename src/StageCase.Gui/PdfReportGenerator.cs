using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;

namespace StageCase.Gui;

/// <summary>
/// 制式 PDF 測試報告（PdfSharpCore，MIT 授權）。
/// 中文字型 Noto Sans TC（SIL OFL 1.1）以內嵌資源隨 exe 打包並嵌入 PDF，
/// 在沒有中文字型的機器上開啟也不缺字。報告不含密碼明文。
/// </summary>
public static class PdfReportGenerator
{
    private const string FontFamily = "Noto Sans TC";
    private static bool _fontRegistered;

    private sealed class EmbeddedFontResolver : IFontResolver
    {
        public string DefaultFontName => FontFamily;
        public byte[] GetFont(string faceName)
        {
            var resource = faceName.Contains("Bold")
                ? "StageCase.Gui.Fonts.NotoSansTC-Bold.ttf"
                : "StageCase.Gui.Fonts.NotoSansTC-Regular.ttf";
            using var stream = typeof(PdfReportGenerator).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"找不到內嵌字型資源：{resource}");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
            => new(isBold ? "NotoSansTC-Bold" : "NotoSansTC-Regular");
    }

    private static readonly XColor Navy = XColor.FromArgb(22, 33, 58);
    private static readonly XColor Orange = XColor.FromArgb(249, 115, 22);
    private static readonly XColor Green = XColor.FromArgb(22, 163, 74);
    private static readonly XColor Red = XColor.FromArgb(220, 38, 38);
    private static readonly XColor Gray = XColor.FromArgb(91, 107, 130);
    private static readonly XColor LightBg = XColor.FromArgb(243, 245, 249);
    private static readonly XColor Dark = XColor.FromArgb(23, 32, 51);

    private sealed class PageWriter
    {
        public PdfDocument Doc { get; } = new();
        public List<(PdfPage Page, XGraphics Gfx)> Pages { get; } = new();
        public XGraphics Gfx { get; private set; } = null!;
        public double Y;
        public const double Margin = 42;
        public double Width => 595.28;   // A4
        public double Height => 841.89;
        public double ContentWidth => Width - Margin * 2;

        public PageWriter() => NewPage();

        public void NewPage()
        {
            var page = Doc.AddPage();
            page.Width = Width;
            page.Height = Height;
            Gfx = XGraphics.FromPdfPage(page);
            Pages.Add((page, Gfx));
            Y = Margin;
        }

        public void Ensure(double needed)
        {
            if (Y + needed > Height - Margin - 24) NewPage();
        }

        public XFont Font(double size, bool bold = false)
            => new(FontFamily, size, bold ? XFontStyle.Bold : XFontStyle.Regular);

        public void Text(string text, double size, XColor color, bool bold = false, double x = Margin, double? width = null)
        {
            Gfx.DrawString(text, Font(size, bold), new XSolidBrush(color),
                new XRect(x, Y, width ?? ContentWidth, size * 1.5), XStringFormats.TopLeft);
        }

        public void Wrapped(string text, double size, XColor color, bool bold = false, double x = Margin, double? width = null, double lineHeight = 0)
        {
            var w = width ?? ContentWidth;
            var font = Font(size, bold);
            var lh = lineHeight > 0 ? lineHeight : size * 1.45;
            foreach (var line in Wrap(text, font, w))
            {
                Ensure(lh);
                Gfx.DrawString(line, font, new XSolidBrush(color), new XRect(x, Y, w, lh), XStringFormats.TopLeft);
                Y += lh;
            }
        }

        public List<string> Wrap(string text, XFont font, double width)
        {
            var lines = new List<string>();
            foreach (var paragraph in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                if (paragraph.Length == 0) { lines.Add(""); continue; }
                var current = "";
                foreach (var ch in paragraph)
                {
                    var candidate = current + ch;
                    if (current.Length > 0 && Gfx.MeasureString(candidate, font).Width > width)
                    {
                        lines.Add(current);
                        current = ch.ToString();
                    }
                    else current = candidate;
                }
                lines.Add(current);
            }
            return lines;
        }

        public void FinishFooters(string generatedAt)
        {
            for (int i = 0; i < Pages.Count; i++)
            {
                var gfx = Pages[i].Gfx;
                gfx.DrawLine(new XPen(XColor.FromArgb(203, 213, 225), 0.7),
                    Margin, Height - Margin - 14, Width - Margin, Height - Margin - 14);
                gfx.DrawString($"StageCase 測試報告 · 產生時間 {generatedAt}",
                    Font(8.5), new XSolidBrush(Gray),
                    new XRect(Margin, Height - Margin - 10, ContentWidth * 0.7, 14), XStringFormats.TopLeft);
                gfx.DrawString($"第 {i + 1} / {Pages.Count} 頁",
                    Font(8.5), new XSolidBrush(Gray),
                    new XRect(Width - Margin - 120, Height - Margin - 10, 120, 14), XStringFormats.TopRight);
            }
        }
    }

    public static string DefaultReportsDirectory()
    {
        var processPath = Environment.ProcessPath ?? "";
        var exeDir = Path.GetFileNameWithoutExtension(processPath).Contains("StageCase", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(processPath)!
            : AppContext.BaseDirectory;
        var primary = Path.Combine(exeDir, "reports");
        try
        {
            Directory.CreateDirectory(primary);
            var probe = Path.Combine(primary, ".write-probe");
            File.WriteAllText(probe, "ok"); File.Delete(probe);
            return primary;
        }
        catch
        {
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StageCase", "reports");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public static string SuggestFileName(BatchRun batch)
    {
        var safe = string.Join("-", batch.SpaceName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (safe.Length == 0) safe = "Space";
        var stamp = DateTime.TryParse(batch.StartedAt, out var dt) ? dt.ToString("yyyyMMdd-HHmm") : DateTime.Now.ToString("yyyyMMdd-HHmm");
        return $"StageCase-{safe}-{stamp}.pdf";
    }

    public static void Generate(Db db, BatchRun batch, string outputPath)
    {
        if (!_fontRegistered)
        {
            GlobalFontSettings.FontResolver = new EmbeddedFontResolver();
            _fontRegistered = true;
        }
        var items = db.QueryBatchItems(batch.Id);
        var generatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var w = new PageWriter();
        var gfx = () => w.Gfx;

        // ---- 封面標題區 ----
        gfx().DrawRectangle(new XSolidBrush(Navy), 0, 0, w.Width, 118);
        gfx().DrawRectangle(new XSolidBrush(Orange), 0, 118, w.Width, 5);
        w.Y = 30;
        w.Text("StageCase 測試報告", 26, XColors.White, bold: true);
        w.Y += 42;
        w.Text($"Space：{batch.SpaceName}    Domain：{batch.Domain}", 13, XColor.FromArgb(191, 219, 254));
        w.Y = 140;
        w.Wrapped($"執行時間：{batch.StartedAt} ～ {batch.FinishedAt ?? "-"}    總耗時：{FormatDuration(batch.DurationMs)}    狀態：{batch.Status}",
            11.5, Gray);
        w.Y += 8;

        // ---- 摘要 ----
        var total = Math.Max(1, batch.TotalCases);
        var passRate = batch.PassedCases * 100.0 / total;
        w.Ensure(150);
        w.Text("執行摘要", 16, Dark, bold: true); w.Y += 28;
        var boxes = new[]
        {
            ("總案例", batch.TotalCases.ToString(), Navy),
            ("通過", batch.PassedCases.ToString(), Green),
            ("失敗", batch.FailedCases.ToString(), Red),
            ("已取消", batch.CancelledCases.ToString(), Gray),
            ("待確認", batch.PendingCases.ToString(), Orange),
            ("通過率", $"{passRate:0.#}%", Orange),
        };
        var boxW = (w.ContentWidth - (boxes.Length - 1) * 10) / boxes.Length;
        for (int i = 0; i < boxes.Length; i++)
        {
            var x = PageWriter.Margin + i * (boxW + 10);
            gfx().DrawRoundedRectangle(new XSolidBrush(LightBg), x, w.Y, boxW, 62, 8, 8);
            gfx().DrawString(boxes[i].Item2, w.Font(20, true), new XSolidBrush(boxes[i].Item3),
                new XRect(x, w.Y + 8, boxW, 30), XStringFormats.TopCenter);
            gfx().DrawString(boxes[i].Item1, w.Font(10.5), new XSolidBrush(Gray),
                new XRect(x, w.Y + 38, boxW, 18), XStringFormats.TopCenter);
        }
        w.Y += 78;

        // 通過率長條圖（向量繪製）
        w.Text("結果分佈", 12, Dark, bold: true); w.Y += 22;
        var barX = PageWriter.Margin + 70;
        var barW = w.ContentWidth - 150;
        var maxCount = new[] { 1, batch.PassedCases, batch.FailedCases, batch.CancelledCases, batch.PendingCases }.Max();
        foreach (var (label, count, color) in new[]
        {
            ("通過", batch.PassedCases, Green), ("失敗", batch.FailedCases, Red), ("已取消", batch.CancelledCases, Gray), ("待確認", batch.PendingCases, Orange)
        })
        {
            w.Ensure(24);
            gfx().DrawString(label, w.Font(11), new XSolidBrush(Dark),
                new XRect(PageWriter.Margin, w.Y, 60, 18), XStringFormats.TopLeft);
            gfx().DrawRoundedRectangle(new XSolidBrush(XColor.FromArgb(226, 232, 240)), barX, w.Y + 2, barW, 13, 4, 4);
            if (count > 0)
                gfx().DrawRoundedRectangle(new XSolidBrush(color), barX, w.Y + 2, Math.Max(10, barW * count / maxCount), 13, 4, 4);
            gfx().DrawString(count.ToString(), w.Font(11, true), new XSolidBrush(color),
                new XRect(barX + barW + 10, w.Y, 50, 18), XStringFormats.TopLeft);
            w.Y += 24;
        }
        w.Y += 14;

        // ---- 案例結果總表 ----
        var caseGroups = GroupCases(items);
        w.Ensure(80);
        w.Text("案例結果總表", 16, Dark, bold: true); w.Y += 28;
        var colX = new[] { PageWriter.Margin, PageWriter.Margin + 250, PageWriter.Margin + 380, PageWriter.Margin + 450 };
        void TableHeader()
        {
            gfx().DrawRectangle(new XSolidBrush(Navy), PageWriter.Margin, w.Y, w.ContentWidth, 24);
            var headers = new[] { "案例", "帳號組", "結果", "耗時" };
            for (int i = 0; i < headers.Length; i++)
                gfx().DrawString(headers[i], w.Font(11, true), new XSolidBrush(XColors.White),
                    new XRect(colX[i] + 8, w.Y + 4, 220, 18), XStringFormats.TopLeft);
            w.Y += 24;
        }
        TableHeader();
        var rowIndex = 0;
        foreach (var group in caseGroups)
        {
            var titleLines = w.Wrap(group.Title, w.Font(11), 232);
            var credLines = w.Wrap(group.CredentialLabel.Length > 0 ? group.CredentialLabel : "-", w.Font(11), 112);
            var rowH = Math.Max(titleLines.Count, credLines.Count) * 16 + 10;
            if (w.Y + rowH > w.Height - PageWriter.Margin - 24) { w.NewPage(); TableHeader(); }
            if (rowIndex % 2 == 1)
                gfx().DrawRectangle(new XSolidBrush(LightBg), PageWriter.Margin, w.Y, w.ContentWidth, rowH);
            var startY = w.Y + 5;
            for (int i = 0; i < titleLines.Count; i++)
                gfx().DrawString(titleLines[i], w.Font(11), new XSolidBrush(Dark),
                    new XRect(colX[0] + 8, startY + i * 16, 232, 16), XStringFormats.TopLeft);
            for (int i = 0; i < credLines.Count; i++)
                gfx().DrawString(credLines[i], w.Font(11), new XSolidBrush(Gray),
                    new XRect(colX[1] + 8, startY + i * 16, 112, 16), XStringFormats.TopLeft);
            gfx().DrawString(group.Result, w.Font(11, true), new XSolidBrush(ResultColor(group.Result)),
                new XRect(colX[2] + 8, startY, 70, 16), XStringFormats.TopLeft);
            gfx().DrawString(FormatDuration(group.DurationMs), w.Font(11), new XSolidBrush(Dark),
                new XRect(colX[3] + 8, startY, 80, 16), XStringFormats.TopLeft);
            w.Y += rowH;
            rowIndex++;
        }
        w.Y += 18;

        // ---- 案例明細 ----
        w.Ensure(60);
        w.Text("案例明細", 16, Dark, bold: true); w.Y += 28;
        foreach (var group in caseGroups)
        {
            w.Ensure(70);
            gfx().DrawRoundedRectangle(new XSolidBrush(LightBg), PageWriter.Margin, w.Y, w.ContentWidth, 34, 8, 8);
            gfx().DrawString(group.Title, w.Font(13, true), new XSolidBrush(Dark),
                new XRect(PageWriter.Margin + 12, w.Y + 7, w.ContentWidth - 130, 22), XStringFormats.TopLeft);
            gfx().DrawString(group.Result, w.Font(12, true), new XSolidBrush(ResultColor(group.Result)),
                new XRect(w.Width - PageWriter.Margin - 110, w.Y + 8, 98, 20), XStringFormats.TopRight);
            w.Y += 44;
            if (group.CredentialLabel.Length > 0)
                w.Wrapped($"帳號組：{group.CredentialLabel}", 10.5, Gray);
            foreach (var item in group.Items)
            {
                w.Ensure(40);
                w.Wrapped($"腳本：{(item.ScriptName.Length > 0 ? item.ScriptName : "-")}　結果：{item.Result}　耗時：{FormatDuration(item.DurationMs)}",
                    11.5, Dark, bold: true);
                if (!string.IsNullOrEmpty(item.Note))
                    w.Wrapped(item.Note, 10.5, Gray, x: PageWriter.Margin + 14, width: w.ContentWidth - 14);
                if (item.RunId.HasValue && db.GetRun(item.RunId.Value) is { } run)
                {
                    foreach (var step in run.Steps ?? new())
                    {
                        w.Wrapped($"[{step.StepOrder}] $ {step.Command}  →  {step.Status}（exit code {(step.ExitCode?.ToString() ?? "-")}，{step.DurationMs} ms）",
                            10, step.Status == "通過" ? Dark : Red, x: PageWriter.Margin + 14, width: w.ContentWidth - 14);
                        if (step.Status != "通過")
                        {
                            var excerpt = Truncate(string.Join("\n",
                                new[] { step.Stdout, step.Stderr }.Where(t => !string.IsNullOrWhiteSpace(t))), 600);
                            if (excerpt.Length > 0)
                                w.Wrapped(excerpt, 9.5, Gray, x: PageWriter.Margin + 28, width: w.ContentWidth - 28);
                        }
                    }
                }
                w.Y += 6;
            }
            w.Y += 10;
        }

        w.FinishFooters(generatedAt);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        w.Doc.Save(outputPath);
    }

    private sealed record CaseGroup(string Title, string CredentialLabel, string Result, long DurationMs, List<BatchRunItem> Items);

    private static List<CaseGroup> GroupCases(List<BatchRunItem> items)
    {
        var groups = new List<CaseGroup>();
        foreach (var item in items)
        {
            var key = item.TestCaseId?.ToString() ?? item.CaseTitle;
            var existing = groups.LastOrDefault(g =>
                (g.Items[0].TestCaseId?.ToString() ?? g.Title) == key && g.Title == item.CaseTitle);
            if (existing is null)
            {
                existing = new CaseGroup(item.CaseTitle, item.CredentialLabel, item.Result, 0, new List<BatchRunItem>());
                groups.Add(existing);
            }
            existing.Items.Add(item);
        }
        return groups.Select(g =>
        {
            var result = g.Items.Any(i => i.Result == "已取消") ? "已取消"
                : g.Items.Any(i => i.Result == "失敗") ? "失敗"
                : g.Items.Any(i => i.Result == "待確認") ? "待確認"
                : "通過";
            return g with { Result = result, DurationMs = g.Items.Sum(i => i.DurationMs) };
        }).ToList();
    }

    private static XColor ResultColor(string result) => result switch
    {
        "通過" => Green,
        "失敗" => Red,
        "待確認" => Orange,
        _ => Gray
    };

    private static string FormatDuration(long ms)
        => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} 秒";

    private static string Truncate(string s, int max)
        => s.Length <= max ? s.Trim() : s[..max].Trim() + "…（節錄）";
}
