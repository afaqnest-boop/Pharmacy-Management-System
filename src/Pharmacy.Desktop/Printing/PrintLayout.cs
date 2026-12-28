using System.Drawing.Text;
using System.Text.RegularExpressions;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

/// <summary>
/// Turns a <see cref="PrintSheet"/> into pages. Every line break and position is worked out here once, in hundredths of
/// an inch and away from any device, so the preview and each printer draw exactly the same thing.
/// </summary>
public sealed partial class PrintLayout : IDisposable
{
    private const float CellPad = 5f;
    private const float RunningHeaderHeight = 34f;
    private const float FooterHeight = 26f;

    // One part of the page that is never split. A table row knows its table so the header can be repeated.
    private sealed record Part(float Height, Action<Graphics, float> Draw, Part? RepeatedHeader = null, bool KeepWithNext = false);
    private sealed record Paragraph(IReadOnlyList<string> Lines, Font Font, float LineHeight)
    {
        public float Height => Lines.Count * LineHeight;
    }

    private enum Side { Right, Center, Left }

    private readonly PrintSheet _sheet;
    private readonly float _width;
    private readonly Bitmap _surface = new(1, 1);
    private readonly Graphics _measure;
    private readonly Dictionary<(float Size, bool Bold), Font> _fonts = [];
    private readonly StringFormat[] _formats;
    private readonly List<List<(Part Part, float Top)>> _pages = [];
    private readonly Brush _ink, _muted, _accent, _tint;
    private readonly Pen _hairline, _rule, _frame, _dots;
    private readonly string _printedAt;

    public int PageCount => _pages.Count;
    /// <summary>Height taken by the content of the longest page.</summary>
    public float ContentHeight { get; }

    /// <summary>Told each line of text and where it goes, relative to the corner of the page's content.</summary>
    public Action<string, RectangleF>? DrawnForTests { get; set; }

    private bool Thermal => _sheet.IsThermal;
    private float Body => Thermal ? 8.5f : _sheet.Paper == PrintPaper.A5 ? 8.5f : 9f;

    public PrintLayout(PrintSheet sheet, float width, float pageHeight)
    {
        _sheet = sheet;
        _width = width;
        _surface.SetResolution(600, 600);
        _measure = Graphics.FromImage(_surface);
        _measure.PageUnit = GraphicsUnit.Inch;
        _measure.PageScale = 0.01f;
        _measure.TextRenderingHint = TextRenderingHint.AntiAlias;
        _formats = [Format(StringAlignment.Near), Format(StringAlignment.Center), Format(StringAlignment.Far)];

        // A thermal head prints black or nothing: greys come out as scattered dots.
        _ink = new SolidBrush(Thermal ? Color.Black : AppTheme.TextPrimary);
        _muted = new SolidBrush(Thermal ? Color.Black : AppTheme.TextMuted);
        _accent = new SolidBrush(Thermal ? Color.Black : AppTheme.PrimaryDark);
        _tint = new SolidBrush(Thermal ? Color.White : AppTheme.CanvasBg);
        _hairline = new Pen(Thermal ? Color.Black : Color.FromArgb(203, 213, 225), Thermal ? 1f : 0.6f);
        _rule = new Pen(Thermal ? Color.Black : AppTheme.PrimaryDark, 1.6f);
        _frame = new Pen(Thermal ? Color.Black : AppTheme.PrimaryDark, Thermal ? 1.8f : 1f);
        _dots = new Pen(Color.Black, 1f) { DashPattern = [1.5f, 3f] };
        _printedAt = $"طُبع في {DateTime.Now:yyyy/MM/dd HH:mm}" +
            (string.IsNullOrWhiteSpace(sheet.Context.PrintedBy) ? "" : $" · {sheet.Context.PrintedBy}");

        Paginate(Parts(pageHeight).ToList(), pageHeight - (Thermal ? 0 : FooterHeight));
        ContentHeight = _pages.Max(p => p.Count == 0 ? 0 : p[^1].Top + p[^1].Part.Height);
    }

    /// <summary>Draws one page with its content starting at the given corner. Smooth edges are for screens only: a printer would dither them.</summary>
    public void Draw(Graphics g, int page, float left, float top, float pageHeight, bool smooth)
    {
        var state = g.Save();
        g.TranslateTransform(left, top);
        if (smooth)
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (page > 0 && !Thermal)
            DrawRunningHeader(g);
        foreach (var (part, y) in _pages[page])
            part.Draw(g, y);
        if (!Thermal)
            DrawFooter(g, page, pageHeight - FooterHeight);
        g.Restore(state);
    }

    public void Dispose()
    {
        foreach (var item in new IDisposable[] { _measure, _surface, _ink, _muted, _accent, _tint, _hairline, _rule, _frame, _dots })
            item.Dispose();
        foreach (var font in _fonts.Values)
            font.Dispose();
        foreach (var format in _formats)
            format.Dispose();
    }

    // ── Pages ───────────────────────────────────────────────────────────────

    private void Paginate(List<Part> parts, float bottom)
    {
        var firstTop = 0f;
        var nextTop = Thermal ? 0f : RunningHeaderHeight;
        var page = new List<(Part, float)>();
        _pages.Add(page);
        var y = firstTop;
        for (var i = 0; i < parts.Count; i++)
        {
            var needed = parts[i].Height;
            for (var j = i; parts[j].KeepWithNext && j + 1 < parts.Count; j++)
                needed += parts[j + 1].Height;
            var start = _pages.Count == 1 ? firstTop : nextTop;
            if (page.Count > 0 && y + needed > bottom + 0.5f && y > start)
            {
                page = [];
                _pages.Add(page);
                y = nextTop;
                if (parts[i].RepeatedHeader is { } header)
                {
                    page.Add((header, y));
                    y += header.Height;
                }
            }
            page.Add((parts[i], y));
            y += parts[i].Height;
        }
    }

    private void DrawRunningHeader(Graphics g)
    {
        var name = Fit(_sheet.Context.Settings.PharmacyName, 9f, true, _width * 0.45f, maxLines: 1);
        var title = Fit(_sheet.DocumentName, 9f, false, _width * 0.5f, maxLines: 1);
        Write(g, name, _width * 0.55f, 0, _width * 0.45f, Side.Right, _ink);
        Write(g, title, 0, 0, _width * 0.5f, Side.Left, _muted);
        g.DrawLine(_hairline, 0, 24, _width, 24);
    }

    private void DrawFooter(Graphics g, int page, float y)
    {
        g.DrawLine(_hairline, 0, y + 6, _width, y + 6);
        Write(g, Fit(_printedAt, 7.5f, false, _width * 0.7f, maxLines: 1), _width * 0.3f, y + 9, _width * 0.7f, Side.Right, _muted);
        Write(g, Fit($"صفحة {page + 1} من {PageCount}", 7.5f, false, _width * 0.3f), 0, y + 9, _width * 0.3f, Side.Left, _muted);
    }

    private IEnumerable<Part> Parts(float pageHeight)
    {
        yield return Thermal ? ThermalHeading() : Heading();
        if (!string.IsNullOrWhiteSpace(_sheet.Banner))
            yield return Banner(_sheet.Banner, _sheet.BannerDetail);
        foreach (var block in _sheet.Blocks)
        {
            var parts = block switch
            {
                PrintFields fields => [Fields(fields)],
                PrintTotals totals => [Totals(totals, _width, 0)],
                PrintSplit split when Thermal => [Totals(split.Totals, _width, 0), Fields(split.Details)],
                PrintSplit split => [Split(split)],
                PrintFigures figures => FigureRows(figures),
                PrintNote note => [Note(note)],
                PrintSignatures signatures => [Signatures(signatures)],
                PrintTable table => Thermal ? StackedTable(table) : Table(table, pageHeight),
                _ => throw new NotSupportedException(block.GetType().Name)
            };
            foreach (var part in parts)
                if (part.Height > 0)
                    yield return part;
        }
        if (!string.IsNullOrWhiteSpace(_sheet.ClosingMessage))
            yield return Closing(_sheet.ClosingMessage);
    }

    // ── Parts ───────────────────────────────────────────────────────────────

    private Part Heading()
    {
        const float emblem = 30f;
        var settings = _sheet.Context.Settings;
        var a5 = _sheet.Paper == PrintPaper.A5;
        var titleWidth = _width * 0.42f;
        var nameWidth = _width - titleWidth - emblem - 20;
        var name = Fit(settings.PharmacyName, a5 ? 13f : 15f, true, nameWidth);
        var contact = Fit(Contact(), 8.5f, false, nameWidth);
        var title = Fit(_sheet.Title, a5 ? 13f : 14f, true, titleWidth);
        var number = Fit(_sheet.Number ?? "", 9.5f, false, titleWidth);
        var height = Math.Max(Math.Max(name.Height + contact.Height, title.Height + number.Height), emblem) + 8;
        return new Part(height + 14, (g, y) =>
        {
            DrawEmblem(g, _width - emblem, y + 2, emblem);
            var x = _width - emblem - 10 - nameWidth;
            Write(g, name, x, y, nameWidth, Side.Right, _ink);
            Write(g, contact, x, y + name.Height, nameWidth, Side.Right, _muted);
            Write(g, title, 0, y, titleWidth, Side.Left, _accent);
            Write(g, number, 0, y + title.Height, titleWidth, Side.Left, _ink);
            g.DrawLine(_rule, 0, y + height, _width, y + height);
        });
    }

    private void DrawEmblem(Graphics g, float x, float y, float size)
    {
        using var box = Rounded(x, y, size, size, 6);
        using var pen = new Pen(AppTheme.PrimaryDark, 1.6f);
        g.DrawPath(pen, box);
        var arm = size * 0.18f;
        var length = size * 0.56f;
        g.FillRectangle(_accent, x + (size - arm) / 2, y + (size - length) / 2, arm, length);
        g.FillRectangle(_accent, x + (size - length) / 2, y + (size - arm) / 2, length, arm);
    }

    private Part ThermalHeading()
    {
        var name = Fit(_sheet.Context.Settings.PharmacyName, 13f, true, _width);
        var contact = Fit(Contact(), 8f, false, _width);
        var title = Fit(_sheet.Title, 11f, true, _width - 12);
        var number = Fit(_sheet.Number ?? "", 9.5f, true, _width - 12);
        var box = title.Height + number.Height + 6;
        return new Part(name.Height + contact.Height + box + 16, (g, y) =>
        {
            Write(g, name, 0, y, _width, Side.Center, _ink);
            y += name.Height;
            Write(g, contact, 0, y, _width, Side.Center, _ink);
            y += contact.Height + 6;
            g.DrawLine(_rule, 0, y, _width, y);
            Write(g, title, 6, y + 3, _width - 12, Side.Center, _ink);
            Write(g, number, 6, y + 3 + title.Height, _width - 12, Side.Center, _ink);
            g.DrawLine(_rule, 0, y + box, _width, y + box);
        });
    }

    private string Contact()
    {
        var settings = _sheet.Context.Settings;
        return string.Join(_sheet.Paper is PrintPaper.A4 or PrintPaper.A4Landscape ? "  ·  " : "\n", new[]
        {
            settings.Address,
            string.IsNullOrWhiteSpace(settings.Phone) ? "" : $"هاتف: {settings.Phone}"
        }.Where(t => !string.IsNullOrWhiteSpace(t)));
    }

    private Part Banner(string text, string? detail)
    {
        var heading = Fit(text, 12f, true, _width - 16);
        var body = Fit(detail ?? "", Body, false, _width - 16);
        var height = heading.Height + body.Height + 10;
        return new Part(height + 10, (g, y) =>
        {
            g.DrawRectangle(_frame, 1, y, _width - 2, height);
            Write(g, heading, 8, y + 5, _width - 16, Side.Center, _ink);
            Write(g, body, 8, y + 5 + heading.Height, _width - 16, Side.Center, _ink);
        });
    }

    private Part Fields(PrintFields fields)
    {
        var items = fields.Items.Where(f => f.HasValue).ToList();
        if (items.Count == 0)
            return new Part(0, (_, _) => { });
        if (Thermal)
        {
            var column = FieldColumn(items, _width);
            return new Part(column.Height + 8, (g, y) => column.Draw(g, 0, y));
        }

        // Two columns, read right to left and then down.
        const float gap = 24f;
        var width = (_width - gap) / 2;
        var rows = items.Chunk(2).Select(pair => pair.Select(f => FieldColumn([f], width)).ToArray()).ToList();
        return new Part(rows.Sum(r => r.Max(c => c.Height)) + 12, (g, y) =>
        {
            foreach (var row in rows)
            {
                for (var i = 0; i < row.Length; i++)
                    row[i].Draw(g, i == 0 ? width + gap : 0, y);
                y += row.Max(c => c.Height);
            }
        });
    }

    /// <summary>Labels on the right with their values beside them.</summary>
    private (float Height, Action<Graphics, float, float> Draw) FieldColumn(IReadOnlyList<PrintField> items, float width)
    {
        var rows = items.Select(f =>
        {
            var label = Fit(f.Label + ":", Body, false, width * 0.5f);
            var labelWidth = label.Lines.Max(l => Width(l, label.Font)) + 6;
            return (Label: label, LabelWidth: labelWidth, Value: Fit(f.Value!, Body, true, width - labelWidth), f.Strong);
        }).ToList();
        return (rows.Sum(r => Math.Max(r.Label.Height, r.Value.Height) + 1), (g, x, y) =>
        {
            foreach (var (label, labelWidth, value, strong) in rows)
            {
                Write(g, label, x, y, width, Side.Right, _muted);
                Write(g, value, x, y, width - labelWidth, Thermal ? Side.Left : Side.Right, strong ? _accent : _ink);
                y += Math.Max(label.Height, value.Height) + 1;
            }
        });
    }

    private Part Split(PrintSplit split)
    {
        var totalsWidth = _width * 0.5f;
        var detailsWidth = _width - totalsWidth - 24;
        var totals = Totals(split.Totals, totalsWidth, 0);
        var items = split.Details.Items.Where(f => f.HasValue).ToList();
        var details = items.Count == 0 ? (0f, (_, _, _) => { }) : FieldColumn(items, detailsWidth);
        return new Part(Math.Max(totals.Height, details.Item1 + 8), (g, y) =>
        {
            totals.Draw(g, y);
            details.Item2(g, totalsWidth + 24, y + 4);
        });
    }

    private Part Totals(PrintTotals totals, float width, float x)
    {
        var rows = new List<(float Height, Action<Graphics, float> Draw)>();
        var inset = Thermal ? 0 : 4;
        // The amounts end at one edge, so their decimals line up.
        var amounts = totals.Items.Concat(totals.After).Where(f => f.HasValue)
            .Select(f => Width(Shape(f.Value!), Font(Body + 0.5f, true))).DefaultIfEmpty().Max();
        amounts = Math.Min(amounts + 1, width * 0.62f);
        void Line(PrintField field)
        {
            if (!field.HasValue) return;
            var value = Fit(field.Value!, Body + 0.5f, true, amounts);
            var label = Fit(field.Label + ":", Body, field.Strong, width - amounts - 14);
            var height = Math.Max(label.Height, value.Height) + 2;
            rows.Add((height, (g, y) =>
            {
                Write(g, label, x, y, width - inset, Side.Right, field.Strong ? _ink : _muted);
                Write(g, value, x + inset, y, amounts, Side.Right, field.Strong ? _accent : _ink);
            }));
        }

        foreach (var item in totals.Items)
            Line(item);
        if (totals.Grand is { HasValue: true } grand)
        {
            var value = Fit(grand.Value!, 14f, true, width * 0.66f);
            var label = Fit(grand.Label, Body + 1.5f, true, width - value.Lines.Max(l => Width(l, value.Font)) - 22);
            var box = Math.Max(label.Height, value.Height) + 8;
            rows.Add((box + 8, (g, y) =>
            {
                g.FillRectangle(_tint, x + 1, y + 3, width - 2, box);
                g.DrawRectangle(_frame, x + 1, y + 3, width - 2, box);
                Write(g, label, x + 8, y + 3 + (box - label.Height) / 2, width - 16, Side.Right, _ink);
                Write(g, value, x + 8, y + 3 + (box - value.Height) / 2, width - 16, Side.Left, _accent);
            }));
        }
        foreach (var item in totals.After)
            Line(item);
        return new Part(rows.Sum(r => r.Height) + 8, (g, y) =>
        {
            y += 4;
            foreach (var (height, draw) in rows)
            {
                draw(g, y);
                y += height;
            }
        });
    }

    private IEnumerable<Part> FigureRows(PrintFigures figures)
    {
        const float gap = 8f;
        var perRow = _sheet.Paper switch { PrintPaper.A4Landscape => 5, PrintPaper.A4 => 4, _ => 3 };
        // Five boxes read better as 3 + 2 than as 4 + 1.
        if (figures.Items.Count > perRow && figures.Items.Count % perRow == 1)
            perRow--;
        foreach (var row in figures.Items.Chunk(perRow))
        {
            var columns = Math.Min(perRow, figures.Items.Count);
            var width = (_width - gap * (columns - 1)) / columns;
            var cells = row.Select(f => (Label: Fit(f.Label, 8f, false, width - 14), Value: Fit(f.Value ?? "", 10.5f, true, width - 14), f.Strong)).ToList();
            var height = cells.Max(c => c.Label.Height + c.Value.Height) + 8;
            yield return new Part(height + 8, (g, y) =>
            {
                for (var i = 0; i < cells.Count; i++)
                {
                    var x = _width - (i + 1) * width - i * gap;
                    g.DrawRectangle(_hairline, x, y, width, height);
                    g.FillRectangle(cells[i].Strong ? _accent : _muted, x + width - 2.5f, y, 2.5f, height);
                    Write(g, cells[i].Label, x + 6, y + 4, width - 14, Side.Right, _muted);
                    Write(g, cells[i].Value, x + 6, y + 4 + cells[i].Label.Height, width - 14, Side.Right, cells[i].Strong ? _accent : _ink);
                }
            });
        }
    }

    private Part Note(PrintNote note)
    {
        var heading = Fit(note.Heading ?? "", Body, true, _width);
        var text = Fit(note.Text, note.Heading is null ? Body - 0.5f : Body, false, _width);
        return new Part(heading.Height + text.Height + 8, (g, y) =>
        {
            Write(g, heading, 0, y, _width, Side.Right, _ink);
            Write(g, text, 0, y + heading.Height, _width, Side.Right, note.Heading is null ? _muted : _ink);
        });
    }

    private Part Signatures(PrintSignatures signatures)
    {
        var labels = signatures.Labels.Select(l => Fit(l, Body, false, _width / signatures.Labels.Count - 12)).ToList();
        var space = Thermal ? 34f : 40f;
        return new Part(24 + space + labels.Max(l => l.Height), (g, y) =>
        {
            var width = _width / labels.Count;
            for (var i = 0; i < labels.Count; i++)
            {
                var x = _width - (i + 1) * width + 6;
                g.DrawLine(_hairline, x + (width - 12) * 0.1f, y + 12 + space, x + (width - 12) * 0.9f, y + 12 + space);
                Write(g, labels[i], x, y + 14 + space, width - 12, Side.Center, _muted);
            }
        });
    }

    private Part Closing(string message)
    {
        var text = Fit(message, Thermal ? 9f : 9.5f, true, _width);
        return new Part(text.Height + 18, (g, y) =>
        {
            if (Thermal)
                g.DrawLine(_rule, 0, y + 4, _width, y + 4);
            Write(g, text, 0, y + 10, _width, Side.Center, _accent);
        });
    }

    // ── Tables ──────────────────────────────────────────────────────────────

    private IEnumerable<Part> Table(PrintTable table, float pageHeight)
    {
        if (table.Columns.Count == 0)
            yield break;

        // Many columns get a smaller face before any word has to be broken.
        var size = Body - 0.5f;
        var widths = ColumnWidths(table, size, out var fits);
        while (!fits && size > 6f)
            widths = ColumnWidths(table, size -= 0.5f, out fits);

        var header = RowPart(table.Columns.Select(c => c.Header).ToList(), true, 0);
        yield return header with { KeepWithNext = table.Rows.Count > 0 };
        if (table.Rows.Count == 0)
        {
            var empty = Fit("لا توجد بيانات في هذا المستند.", Body, false, _width);
            yield return new Part(empty.Height + 20, (g, y) => Write(g, empty, 0, y + 10, _width, Side.Center, _muted));
            yield break;
        }

        // Only a row taller than a whole page is continued on the next one.
        var maxLines = Math.Max(1, (int)((pageHeight - FooterHeight - RunningHeaderHeight - header.Height - 12) / LineHeight(size)));
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var cells = FitRow(table.Rows[r], size, false);
            for (var from = 0; from < cells.Max(c => c.Lines.Count); from += maxLines)
            {
                var slice = cells.Select(c => c with { Lines = c.Lines.Skip(from).Take(maxLines).ToList() }).ToArray();
                yield return Row(slice, false, table.MinRowHeight) with
                {
                    RepeatedHeader = header,
                    KeepWithNext = r == table.Rows.Count - 1 && table.Totals is not null
                };
            }
        }
        if (table.Totals is { } totals)
            yield return RowPart(totals, true, 0) with { RepeatedHeader = header };
        yield return new Part(10, (_, _) => { });

        Part RowPart(IReadOnlyList<string> texts, bool strong, float min) => Row(FitRow(texts, size, strong), strong, min);

        Paragraph[] FitRow(IReadOnlyList<string> texts, float fontSize, bool strong) => widths
            .Select((w, i) => Fit(i < texts.Count ? texts[i] : "", fontSize, strong || table.Columns[i].Strong, w - CellPad * 2)).ToArray();

        Part Row(Paragraph[] cells, bool strong, float min)
        {
            var height = Math.Max(cells.Max(c => c.Height) + 7, min);
            return new Part(height, (g, y) =>
            {
                if (strong)
                    g.FillRectangle(_tint, 0, y, _width, height);
                var right = _width;
                for (var i = 0; i < cells.Length; i++)
                {
                    right -= widths[i];
                    Write(g, cells[i], right + CellPad, y + (height - cells[i].Height) / 2, widths[i] - CellPad * 2, Side.Right, _ink);
                    // Boxes to fill in by hand need their sides.
                    if (min > 0 && i < cells.Length - 1)
                        g.DrawLine(_hairline, right, y, right, y + height);
                }
                g.DrawLine(strong ? _rule : _hairline, 0, y + height, _width, y + height);
            });
        }
    }

    private float[] ColumnWidths(PrintTable table, float size, out bool fits, float pad = CellPad)
    {
        var count = table.Columns.Count;
        var natural = new float[count];
        var least = new float[count];
        var weights = table.Columns.Sum(c => c.Weight);
        for (var i = 0; i < count; i++)
        {
            var strong = table.Columns[i].Strong;
            var cells = table.Rows.Append(table.Totals ?? []).Where(r => i < r.Count && r[i].Length > 0).Select(r => r[i]).Distinct().ToList();
            if (cells.Count == 0)
            {
                natural[i] = _width * table.Columns[i].Weight / weights;
                least[i] = natural[i] * 0.7f;
            }
            // Bold is a little wider, and totals are bold.
            var font = Font(size, strong || table.Totals is not null);
            foreach (var cell in cells)
            {
                natural[i] = Math.Max(natural[i], Width(Shape(cell), font));
                least[i] = Math.Max(least[i], Words(cell).Max(w => Width(Shape(w), font)));
            }
            var head = Font(size, true);
            natural[i] = Math.Max(natural[i], Width(Shape(table.Columns[i].Header), head)) + pad * 2 + 2;
            least[i] = Math.Max(least[i], Words(table.Columns[i].Header).Max(w => Width(Shape(w), head))) + pad * 2 + 2;
        }

        fits = least.Sum() <= _width;
        if (!fits)
            return least.Select(w => w * _width / least.Sum()).ToArray();
        if (natural.Sum() <= _width)
            return natural.Select(w => w * _width / natural.Sum()).ToArray();
        // Room beyond the longest word goes where the text is longest.
        var room = _width - least.Sum();
        var wanted = natural.Sum() - least.Sum();
        return least.Select((w, i) => w + room * (natural[i] - w) / wanted).ToArray();
    }

    /// <summary>The item name on its own line, and its quantity, price and total under it.</summary>
    private IEnumerable<Part> StackedTable(PrintTable table)
    {
        var rest = table.Columns.Skip(1).ToList();
        var under = new PrintTable(rest, table.Rows.Select(r => (IReadOnlyList<string>)r.Skip(1).ToList()).ToList());
        var size = Body;
        var widths = ColumnWidths(under, size, out var fits, pad: 2.5f);
        while (!fits && size > 6.5f)
            widths = ColumnWidths(under, size -= 0.5f, out fits, pad: 2.5f);

        var last = Math.Min(widths[^1] - 2, table.Rows.Select(r => Width(Shape(r[^1]), Font(size, true))).DefaultIfEmpty().Max() + 1);

        Part Row(IReadOnlyList<string> texts, bool header)
        {
            var name = Fit(texts[0], Body + (header ? 0 : 0.5f), true, _width);
            var cells = widths.Select((w, i) => Fit(texts[i + 1], Math.Min(size, header ? 8f : Body), header || rest[i].Strong, w - 4)).ToArray();
            var line = cells.Max(c => c.Height);
            return new Part(name.Height + line + 6, (g, y) =>
            {
                Write(g, name, 0, y + 1, _width, Side.Right, _ink);
                var right = _width;
                for (var i = 0; i < cells.Length; i++)
                {
                    right -= widths[i];
                    if (i == cells.Length - 1)
                        Write(g, cells[i], 0, y + 1 + name.Height, header ? widths[i] - 2 : last, header ? Side.Left : Side.Right, _ink);
                    else
                        Write(g, cells[i], right + 2, y + 1 + name.Height, widths[i] - (i == 0 ? 2 : 4), i == 0 ? Side.Right : Side.Center, _ink);
                }
                g.DrawLine(header ? _hairline : _dots, 0, y + name.Height + line + 4, _width, y + name.Height + line + 4);
            }, KeepWithNext: header);
        }

        var head = Row(table.Columns.Select(c => c.Header).ToList(), true);
        yield return head;
        foreach (var row in table.Rows)
            yield return Row(row, false) with { RepeatedHeader = head };
    }

    // ── Text ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Keeps codes, dates and amounts in their own left-to-right order inside Arabic text. Only the left-to-right mark is
    /// used: the other direction marks print as visible boxes. Plain words and whole numbers need none, and one there would
    /// pull a following bracket to the wrong side. A long dash inside a sentence runs into the next Arabic letter.
    /// </summary>
    public static string Shape(string text) =>
        LatinRun().Replace(
            BracketAfterLatin().Replace(PopupStyle.Plain(text).Replace(" — ", " - "), "$0\u200E"),
            m => m.Value.All(char.IsAsciiLetterOrDigit) ? m.Value : "\u200E" + m.Value);

    // A code in brackets after a Latin name: without a mark behind it the closing bracket jumps to the other end.
    [GeneratedRegex(@"(?<=[A-Za-z][^\u0600-\u06FF]*)\([A-Za-z0-9.\- ]+\)")]
    private static partial Regex BracketAfterLatin();

    [GeneratedRegex(@"(?<![\w.,:/\-+])[+\-]?[A-Za-z0-9][A-Za-z0-9.,:/\-+_%#@]*")]
    private static partial Regex LatinRun();

    private static string[] Words(string text) => text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words ? words : [""];

    private Paragraph Fit(string text, float size, bool bold, float width, int maxLines = int.MaxValue)
    {
        var font = Font(size, bold);
        var lines = new List<string>();
        foreach (var paragraph in PopupStyle.Plain(text).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Width(Shape(paragraph), font) <= width)
            {
                lines.Add(Shape(paragraph));
                continue;
            }
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var rest = word;
                if (line.Length > 0)
                {
                    if (Width(Shape(line + " " + rest), font) <= width)
                    {
                        line += " " + rest;
                        continue;
                    }
                    lines.Add(Shape(line));
                }
                // A single word wider than the line is broken where it must be.
                while (rest.Length > 1 && Width(Shape(rest), font) > width)
                {
                    var length = rest.Length - 1;
                    while (length > 1 && Width(Shape(rest[..length]), font) > width)
                        length--;
                    lines.Add(Shape(rest[..length]));
                    rest = rest[length..];
                }
                line = rest;
            }
            if (line.Length > 0)
                lines.Add(Shape(line));
        }
        if (lines.Count > maxLines)
            lines = [.. lines.Take(maxLines - 1), lines[maxLines - 1] + "…"];
        return new Paragraph(lines, font, LineHeight(size));
    }

    // The font's own line spacing is far looser than Arabic text needs.
    private static float LineHeight(float size) => size * 100f / 72f * 1.5f;

    private float Width(string text, Font font) =>
        text.Length == 0 ? 0 : _measure.MeasureString(text, font, PointF.Empty, _formats[0]).Width;

    private void Write(Graphics g, Paragraph text, float x, float y, float width, Side side, Brush brush)
    {
        if (text.Lines.Count == 0)
            return;
        var natural = text.Font.Size * 100f / 72f * text.Font.FontFamily.GetLineSpacing(text.Font.Style) / text.Font.FontFamily.GetEmHeight(text.Font.Style);
        y -= (natural - text.LineHeight) / 2;
        // Letters are drawn as outlines: a preview or printer that gets text looks the font up by name, does not find the
        // one that ships with the program, and prints another in its place.
        using var outline = new System.Drawing.Drawing2D.GraphicsPath(System.Drawing.Drawing2D.FillMode.Winding);
        foreach (var line in text.Lines)
        {
            outline.AddString(line, text.Font.FontFamily, (int)text.Font.Style, text.Font.Size * 100f / 72f, new RectangleF(x, y, width, natural + 2), _formats[(int)side]);
            if (DrawnForTests is not null)
            {
                var wide = Width(line, text.Font);
                DrawnForTests(PopupStyle.Plain(line), new RectangleF(side switch { Side.Right => x + width - wide, Side.Left => x, _ => x + (width - wide) / 2f }, y + (natural - text.LineHeight) / 2, wide, text.LineHeight));
            }
            y += text.LineHeight;
        }
        g.FillPath(brush, outline);
    }

    private Font Font(float size, bool bold) =>
        _fonts.TryGetValue((size, bold), out var font) ? font : _fonts[(size, bold)] = bold ? AppTheme.FontBold(size) : AppTheme.FontRegular(size);

    private static StringFormat Format(StringAlignment alignment) => new(StringFormat.GenericTypographic)
    {
        Alignment = alignment,
        FormatFlags = StringFormatFlags.DirectionRightToLeft | StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        Trimming = StringTrimming.None
    };

    private static System.Drawing.Drawing2D.GraphicsPath Rounded(float x, float y, float width, float height, float radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        var d = radius * 2;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
