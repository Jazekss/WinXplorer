using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace WinXplorer.Services
{
    /// <summary>
    /// Word, Excel and PowerPoint files (.docx / .xlsx / .pptx – zips of XML) shown readable without Office: text with
    /// its headings, bold / italic, lists, tables and pictures for Word; the sheets as tables for Excel; each slide's
    /// texts and pictures for PowerPoint. Not a copy of the layout – a page to read.
    /// The files are read on a background thread (<see cref="Load"/>), the page is built on the UI thread (<see cref="Build"/>).
    /// </summary>
    public static class OfficeRender
    {
        public static bool Handles(string ext) => ext is ".docx" or ".docm" or ".dotx" or ".xlsx" or ".xlsm" or ".xltx" or ".pptx" or ".pptm" or ".ppsx" or ".potx";

        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
        private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";

        /// <summary>What was read from the file (XML and the pictures it uses), ready to be turned into a page.</summary>
        public sealed class Loaded
        {
            public string Kind;
            public XDocument Main;
            public List<(string name, XDocument doc, Dictionary<string, string> rels)> Parts = new();
            public Dictionary<string, string> Rels = new();
            public Dictionary<string, BitmapSource> Images = new(StringComparer.OrdinalIgnoreCase);
            public List<string> Shared = new();
        }

        /// <summary>Reads the file (background thread). Null when it isn't a readable Office file.</summary>
        public static Loaded Load(string path)
        {
            try
            {
                using var zip = ZipFile.OpenRead(path);
                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext.StartsWith(".doc") || ext == ".dotx") return LoadDocx(zip);
                if (ext.StartsWith(".xl")) return LoadXlsx(zip);
                return LoadPptx(zip);
            }
            catch { return null; }
        }

        private static XDocument Xml(ZipArchive zip, string name)
        {
            var e = zip.GetEntry(name);
            if (e == null) return null;
            using var s = e.Open();
            return XDocument.Load(s);
        }

        /// <summary>A part's relationships: id → full part name.</summary>
        private static Dictionary<string, string> Rels(ZipArchive zip, string part)
        {
            var dir = Path.GetDirectoryName(part)?.Replace('\\', '/') ?? "";
            var rels = Xml(zip, (dir.Length > 0 ? dir + "/" : "") + "_rels/" + Path.GetFileName(part) + ".rels");
            var d = new Dictionary<string, string>();
            if (rels == null) return d;
            foreach (var r in rels.Root.Elements(Rel + "Relationship"))
            {
                var t = (string)r.Attribute("Target") ?? "";
                if ((string)r.Attribute("TargetMode") == "External") continue;
                d[(string)r.Attribute("Id")] = Resolve(dir, t);
            }
            return d;
        }

        private static string Resolve(string dir, string target)
        {
            if (target.StartsWith("/")) return target.TrimStart('/');
            var parts = (dir.Length > 0 ? dir.Split('/') : Array.Empty<string>()).ToList();
            foreach (var seg in target.Split('/'))
            {
                if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (seg != ".") parts.Add(seg);
            }
            return string.Join("/", parts);
        }

        private static void LoadImages(ZipArchive zip, IEnumerable<string> ids, Dictionary<string, string> rels, Dictionary<string, BitmapSource> into, int max = 60)
        {
            foreach (var id in ids.Distinct())
            {
                if (into.Count >= max) break;
                if (id == null || !rels.TryGetValue(id, out var name) || into.ContainsKey(name)) continue;
                var ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff")) continue;
                var e = zip.GetEntry(name);
                if (e == null || e.Length > 30_000_000) continue;
                try
                {
                    using var s = e.Open();
                    var ms = new MemoryStream();
                    s.CopyTo(ms);
                    ms.Position = 0;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 1400;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    into[name] = bmp;
                }
                catch { }
            }
        }

        private static Loaded LoadDocx(ZipArchive zip)
        {
            var l = new Loaded { Kind = "docx", Main = Xml(zip, "word/document.xml") };
            if (l.Main == null) return null;
            l.Rels = Rels(zip, "word/document.xml");
            LoadImages(zip, l.Main.Descendants(A + "blip").Select(b => (string)b.Attribute(R + "embed")), l.Rels, l.Images);
            return l;
        }

        private static Loaded LoadXlsx(ZipArchive zip)
        {
            var wb = Xml(zip, "xl/workbook.xml");
            if (wb == null) return null;
            var l = new Loaded { Kind = "xlsx", Main = wb, Rels = Rels(zip, "xl/workbook.xml") };
            var ss = Xml(zip, "xl/sharedStrings.xml");
            if (ss != null)
                foreach (var si in ss.Root.Elements(S + "si"))
                    l.Shared.Add(string.Concat(si.Descendants(S + "t").Select(t => t.Value)));
            foreach (var sh in wb.Descendants(S + "sheet").Take(8))
            {
                var id = (string)sh.Attribute(R + "id");
                if (id == null || !l.Rels.TryGetValue(id, out var part)) continue;
                var doc = Xml(zip, part);
                if (doc != null) l.Parts.Add(((string)sh.Attribute("name") ?? "", doc, null));
            }
            return l;
        }

        private static Loaded LoadPptx(ZipArchive zip)
        {
            var pres = Xml(zip, "ppt/presentation.xml");
            if (pres == null) return null;
            var l = new Loaded { Kind = "pptx", Main = pres, Rels = Rels(zip, "ppt/presentation.xml") };
            foreach (var s in pres.Descendants(P + "sldId").Take(200))
            {
                var id = (string)s.Attribute(R + "id");
                if (id == null || !l.Rels.TryGetValue(id, out var part)) continue;
                var doc = Xml(zip, part);
                if (doc == null) continue;
                var rels = Rels(zip, part);
                LoadImages(zip, doc.Descendants(A + "blip").Select(b => (string)b.Attribute(R + "embed")), rels, l.Images, 120);
                l.Parts.Add((part, doc, rels));
            }
            return l;
        }

        // ================= building the page (UI thread) =================
        public static FlowDocument Build(Loaded l)
        {
            var fd = new FlowDocument
            {
                Background = Brushes.White,
                Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)),
                FontFamily = new FontFamily("Calibri, Segoe UI"),
                FontSize = 14.5,
                PagePadding = new Thickness(48, 36, 48, 48),
                TextAlignment = TextAlignment.Left,
                ColumnWidth = double.PositiveInfinity,
                IsOptimalParagraphEnabled = false,
                IsHyphenationEnabled = false,
            };
            try
            {
                switch (l.Kind)
                {
                    case "docx": BuildDocx(l, fd); break;
                    case "xlsx": BuildXlsx(l, fd); break;
                    default: BuildPptx(l, fd); break;
                }
            }
            catch { }
            return fd;
        }

        // ---------------- Word ----------------
        private static void BuildDocx(Loaded l, FlowDocument fd)
        {
            var body = l.Main.Root.Element(W + "body");
            if (body == null) return;
            int count = 0;
            foreach (var el in body.Elements())
            {
                if (++count > 4000) break;
                if (el.Name == W + "p") fd.Blocks.Add(Para(l, el));
                else if (el.Name == W + "tbl") fd.Blocks.Add(DocTable(l, el));
                else if (el.Name == W + "sdt") foreach (var p in el.Descendants(W + "p")) fd.Blocks.Add(Para(l, p));
            }
        }

        private static string Val(XElement e) => (string)e?.Attribute(W + "val");

        private static Paragraph Para(Loaded l, XElement p)
        {
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            var pPr = p.Element(W + "pPr");
            var style = Val(pPr?.Element(W + "pStyle")) ?? "";
            var sl = style.ToLowerInvariant();
            if (sl is "title") { para.FontSize = 28; para.FontWeight = FontWeights.SemiBold; para.Margin = new Thickness(0, 4, 0, 12); }
            else if (sl is "subtitle") { para.FontSize = 17; para.Foreground = Brushes.DimGray; }
            else if (sl.StartsWith("heading") || sl.StartsWith("virsraksts") || (sl.Length == 1 && char.IsDigit(sl[0])))
            {
                int lvl = sl.LastOrDefault(char.IsDigit) is var c and >= '1' and <= '9' ? c - '0' : 1;
                para.FontSize = lvl switch { 1 => 22, 2 => 18, 3 => 16, _ => 15 };
                para.FontWeight = FontWeights.SemiBold;
                para.Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x68));
                para.Margin = new Thickness(0, 12, 0, 6);
            }
            switch (Val(pPr?.Element(W + "jc")))
            {
                case "center": para.TextAlignment = TextAlignment.Center; break;
                case "right": case "end": para.TextAlignment = TextAlignment.Right; break;
                case "both": para.TextAlignment = TextAlignment.Justify; break;
            }
            var ind = pPr?.Element(W + "ind");
            double left = 0;
            if (ind != null && double.TryParse((string)ind.Attribute(W + "left") ?? (string)ind.Attribute(W + "start"), out var tw)) left = tw / 15.0;
            var num = pPr?.Element(W + "numPr");
            if (num != null)
            {
                int lvl = int.TryParse(Val(num.Element(W + "ilvl")), out var il) ? il : 0;
                para.Inlines.Add(new Run(lvl % 2 == 0 ? "•  " : "◦  "));
                if (left == 0) left = 18 + lvl * 18;
            }
            if (left > 0) para.Margin = new Thickness(Math.Min(left, 200), para.Margin.Top, 0, para.Margin.Bottom);
            Runs(l, p, para.Inlines);
            return para;
        }

        private static void Runs(Loaded l, XElement container, InlineCollection into)
        {
            foreach (var n in container.Elements())
            {
                if (n.Name == W + "r") Run(l, n, into);
                else if (n.Name == W + "hyperlink" || n.Name == W + "smartTag" || n.Name == W + "ins" || n.Name == W + "fldSimple" || n.Name == W + "sdt" || n.Name == W + "sdtContent")
                    Runs(l, n, into);
            }
        }

        private static void Run(Loaded l, XElement r, InlineCollection into)
        {
            var rPr = r.Element(W + "rPr");
            bool On(string name) => rPr?.Element(W + name) is { } e && Val(e) is not ("0" or "false" or "none");
            foreach (var n in r.Elements())
            {
                Inline inl = null;
                if (n.Name == W + "t") inl = new Run(n.Value);
                else if (n.Name == W + "tab") inl = new Run("\t");
                else if (n.Name == W + "br" || n.Name == W + "cr") inl = new LineBreak();
                else if (n.Name == W + "drawing" || n.Name == W + "pict")
                {
                    var id = (string)n.Descendants(A + "blip").FirstOrDefault()?.Attribute(R + "embed");
                    if (id != null && l.Rels.TryGetValue(id, out var part) && l.Images.TryGetValue(part, out var bmp))
                    {
                        var ext = n.Descendants(WP + "extent").FirstOrDefault();
                        double w = double.TryParse((string)ext?.Attribute("cx"), out var cx) ? cx / 9525.0 : bmp.PixelWidth;
                        var img = new System.Windows.Controls.Image { Source = bmp, Width = Math.Min(w, 620), Stretch = Stretch.Uniform };
                        inl = new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom };
                    }
                }
                if (inl == null) continue;
                if (inl is Run run)
                {
                    if (On("b")) run.FontWeight = FontWeights.Bold;
                    if (On("i")) run.FontStyle = FontStyles.Italic;
                    if (On("u")) run.TextDecorations = TextDecorations.Underline;
                    if (On("strike")) run.TextDecorations = TextDecorations.Strikethrough;
                    if (double.TryParse(Val(rPr?.Element(W + "sz")), out var hp) && hp > 0) run.FontSize = Math.Clamp(hp / 2 * 1.333, 7, 60);
                    var col = Val(rPr?.Element(W + "color"));
                    if (col is { Length: 6 } && col != "000000" && TryColor(col, out var c)) run.Foreground = new SolidColorBrush(c);
                    var hl = Val(rPr?.Element(W + "highlight"));
                    if (hl is "yellow") run.Background = Brushes.Yellow;
                    else if (hl is "green") run.Background = Brushes.LightGreen;
                    else if (hl is "cyan") run.Background = Brushes.LightCyan;
                }
                into.Add(inl);
            }
        }

        private static bool TryColor(string hex, out Color c)
        {
            c = default;
            try { c = (Color)ColorConverter.ConvertFromString("#" + hex); return true; } catch { return false; }
        }

        private static Table DocTable(Loaded l, XElement tbl)
        {
            var t = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 12), BorderBrush = Brushes.Silver, BorderThickness = new Thickness(0.5) };
            var grid = tbl.Element(W + "tblGrid")?.Elements(W + "gridCol").ToList();
            if (grid != null)
                foreach (var gc in grid)
                    t.Columns.Add(new TableColumn { Width = double.TryParse((string)gc.Attribute(W + "w"), out var w) && w > 0 ? new GridLength(w / 15.0) : GridLength.Auto });
            var group = new TableRowGroup();
            t.RowGroups.Add(group);
            foreach (var tr in tbl.Elements(W + "tr").Take(500))
            {
                var row = new TableRow();
                foreach (var tc in tr.Elements(W + "tc"))
                {
                    var cell = new TableCell { BorderBrush = Brushes.Silver, BorderThickness = new Thickness(0.5), Padding = new Thickness(5, 3, 5, 3) };
                    if (int.TryParse(Val(tc.Element(W + "tcPr")?.Element(W + "gridSpan")), out var span) && span > 1) cell.ColumnSpan = span;
                    var fill = (string)tc.Element(W + "tcPr")?.Element(W + "shd")?.Attribute(W + "fill");
                    if (fill is { Length: 6 } && fill != "auto" && fill != "FFFFFF" && TryColor(fill, out var fc)) cell.Background = new SolidColorBrush(fc);
                    foreach (var el in tc.Elements())
                    {
                        if (el.Name == W + "p") { var p = Para(l, el); p.Margin = new Thickness(0, 0, 0, 2); cell.Blocks.Add(p); }
                        else if (el.Name == W + "tbl") cell.Blocks.Add(DocTable(l, el));
                    }
                    row.Cells.Add(cell);
                }
                group.Rows.Add(row);
            }
            return t;
        }

        // ---------------- Excel ----------------
        private static void BuildXlsx(Loaded l, FlowDocument fd)
        {
            fd.FontFamily = new FontFamily("Segoe UI");
            fd.FontSize = 12.5;
            fd.PagePadding = new Thickness(20, 16, 20, 24);
            foreach (var (name, doc, _) in l.Parts)
            {
                if (l.Parts.Count > 1)
                    fd.Blocks.Add(new Paragraph(new Run(name)) { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6), Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x6F, 0x42)) });
                var rows = doc.Descendants(S + "row").Take(300).ToList();
                var cells = new List<(int r, int c, string v)>();
                int maxCol = 0, rowNo = 0;
                foreach (var row in rows)
                {
                    rowNo = int.TryParse((string)row.Attribute("r"), out var rr) ? rr : rowNo + 1;
                    int colNo = 0;
                    foreach (var c in row.Elements(S + "c"))
                    {
                        colNo = Col((string)c.Attribute("r")) is var cc and > 0 ? cc : colNo + 1;
                        if (colNo > 40) continue;
                        var v = CellText(l, c);
                        if (string.IsNullOrEmpty(v)) continue;
                        cells.Add((rowNo, colNo, v));
                        maxCol = Math.Max(maxCol, colNo);
                    }
                }
                if (cells.Count == 0) { fd.Blocks.Add(new Paragraph(new Run("—")) { Foreground = Brushes.Gray }); continue; }
                int minRow = cells.Min(x => x.r), maxRow = cells.Max(x => x.r);
                var t = new Table { CellSpacing = 0, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(0.5), Margin = new Thickness(0, 0, 0, 14) };
                t.Columns.Add(new TableColumn { Width = new GridLength(34) });
                for (int i = 1; i <= maxCol; i++) t.Columns.Add(new TableColumn { Width = new GridLength(110) });
                var g = new TableRowGroup();
                t.RowGroups.Add(g);
                var head = new TableRow { Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)) };
                head.Cells.Add(Cell("", true));
                for (int i = 1; i <= maxCol; i++) head.Cells.Add(Cell(ColName(i), true));
                g.Rows.Add(head);
                var byRow = cells.GroupBy(x => x.r).ToDictionary(x => x.Key, x => x.ToDictionary(y => y.c, y => y.v));
                for (int r = minRow; r <= maxRow; r++)
                {
                    var tr = new TableRow();
                    tr.Cells.Add(Cell(r.ToString(), true));
                    byRow.TryGetValue(r, out var vals);
                    for (int c = 1; c <= maxCol; c++)
                    {
                        string v = vals != null && vals.TryGetValue(c, out var s) ? s : "";
                        var cell = Cell(v, false);
                        if (double.TryParse(v, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out _)) foreach (var b in cell.Blocks) b.TextAlignment = TextAlignment.Right;
                        tr.Cells.Add(cell);
                    }
                    g.Rows.Add(tr);
                }
                fd.Blocks.Add(t);
            }
        }

        private static TableCell Cell(string text, bool head)
        {
            var p = new Paragraph(new Run(text)) { Margin = new Thickness(0) };
            if (head) { p.Foreground = Brushes.Gray; p.TextAlignment = TextAlignment.Center; p.FontSize = 11; }
            return new TableCell(p) { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(0.5), Padding = new Thickness(4, 2, 4, 2), Background = head ? new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)) : null };
        }

        private static int Col(string r)
        {
            if (string.IsNullOrEmpty(r)) return 0;
            int n = 0;
            foreach (var ch in r) { if (ch is >= 'A' and <= 'Z') n = n * 26 + (ch - 'A' + 1); else break; }
            return n;
        }

        private static string ColName(int n)
        {
            var s = "";
            while (n > 0) { n--; s = (char)('A' + n % 26) + s; n /= 26; }
            return s;
        }

        private static string CellText(Loaded l, XElement c)
        {
            var t = (string)c.Attribute("t");
            if (t == "inlineStr") return string.Concat(c.Descendants(S + "t").Select(x => x.Value));
            var v = c.Element(S + "v")?.Value;
            if (v == null) return null;
            if (t == "s") return int.TryParse(v, out var i) && i >= 0 && i < l.Shared.Count ? l.Shared[i] : "";
            if (t == "b") return v == "1" ? "TRUE" : "FALSE";
            if (t == null && double.TryParse(v, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d))
                return Math.Abs(d - Math.Round(d)) < 1e-9 ? Math.Round(d).ToString(System.Globalization.CultureInfo.InvariantCulture) : Math.Round(d, 6).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return v;
        }

        // ---------------- PowerPoint ----------------
        private static void BuildPptx(Loaded l, FlowDocument fd)
        {
            fd.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));
            fd.FontFamily = new FontFamily("Segoe UI");
            fd.PagePadding = new Thickness(24, 18, 24, 24);
            int n = 0;
            foreach (var (_, doc, rels) in l.Parts)
            {
                n++;
                var slide = new Section { Background = Brushes.White, Padding = new Thickness(28, 18, 28, 22), Margin = new Thickness(0, 0, 0, 18), BorderBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), BorderThickness = new Thickness(1) };
                slide.Blocks.Add(new Paragraph(new Run(n.ToString())) { FontSize = 11, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 4) });
                foreach (var el in doc.Descendants().Where(e => e.Name == P + "sp" || e.Name == P + "pic" || e.Name == P + "graphicFrame"))
                {
                    if (el.Name == P + "pic")
                    {
                        var id = (string)el.Descendants(A + "blip").FirstOrDefault()?.Attribute(R + "embed");
                        if (id != null && rels.TryGetValue(id, out var part) && l.Images.TryGetValue(part, out var bmp))
                            slide.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Image { Source = bmp, MaxHeight = 320, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }) { Margin = new Thickness(0, 4, 0, 8) });
                        continue;
                    }
                    if (el.Name == P + "graphicFrame")
                    {
                        // a table on the slide: its rows, cells separated
                        foreach (var tr in el.Descendants(A + "tr"))
                            slide.Blocks.Add(new Paragraph(new Run(string.Join("   |   ", tr.Elements(A + "tc").Select(tc => string.Concat(tc.Descendants(A + "t").Select(t => t.Value)))))) { Margin = new Thickness(0, 0, 0, 2) });
                        continue;
                    }
                    var ph = (string)el.Descendants(P + "ph").FirstOrDefault()?.Attribute("type");
                    bool title = ph is "title" or "ctrTitle";
                    foreach (var p in el.Descendants(A + "p"))
                    {
                        var text = string.Concat(p.Elements().Select(r => r.Name == A + "r" ? r.Element(A + "t")?.Value : r.Name == A + "br" ? "\n" : r.Name == A + "fld" ? r.Element(A + "t")?.Value : null));
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        var para = new Paragraph { Margin = new Thickness(0, 0, 0, title ? 10 : 4) };
                        int lvl = int.TryParse((string)p.Element(A + "pPr")?.Attribute("lvl"), out var lv) ? lv : 0;
                        if (title) { para.FontSize = 24; para.FontWeight = FontWeights.SemiBold; }
                        else
                        {
                            para.FontSize = 15;
                            if (ph is "body" or "obj" || lvl > 0) { para.Inlines.Add(new Run("•  ") { Foreground = Brushes.Gray }); para.Margin = new Thickness(lvl * 20, 0, 0, 4); }
                        }
                        var b = p.Descendants(A + "rPr").FirstOrDefault();
                        if ((string)b?.Attribute("b") == "1") para.FontWeight = FontWeights.SemiBold;
                        para.Inlines.Add(new Run(text));
                        slide.Blocks.Add(para);
                    }
                }
                fd.Blocks.Add(slide);
            }
        }
    }
}
