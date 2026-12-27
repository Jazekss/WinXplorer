using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace WinXplorer.Services
{
    /// <summary>
    /// Office files shown readable without Office: text with its headings, bold / italic, lists, tables and pictures for
    /// Word; the sheets as tables for Excel; each slide's texts and pictures for PowerPoint. Not a copy of the layout – a
    /// page to read. Reads .docx / .xlsx / .pptx and OpenDocument (zips of XML), RTF, and the old .doc / .xls / .ppt
    /// (<see cref="OfficeOld"/>). What a file is comes from its contents, not from its name.
    /// The files are read on a background thread (<see cref="Load"/>), the page is built on the UI thread (<see cref="Build"/>).
    /// </summary>
    public static class OfficeRender
    {
        public static bool Handles(string ext) => ext is
            ".docx" or ".docm" or ".dotx" or ".dotm" or ".xlsx" or ".xlsm" or ".xltx" or ".xltm" or ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm"
            or ".doc" or ".dot" or ".xls" or ".xlt" or ".ppt" or ".pps" or ".pot"
            or ".odt" or ".ott" or ".ods" or ".ots" or ".odp" or ".otp" or ".rtf";

        internal const int MaxSheets = 8, MaxRows = 300, MaxCols = 40;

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
            /// <summary>Excel cells' number formats: style number → (format id, its code).</summary>
            public List<(int id, string code)> Formats = new();
            public bool Date1904;
            /// <summary>Kind "blocks": the document as simple paragraphs and tables.</summary>
            public List<Block> Blocks = new();
            /// <summary>Kind "sheets": the cells of every sheet.</summary>
            public List<(string name, List<(int r, int c, string v)> cells)> Sheets = new();
            /// <summary>Kind "rtf".</summary>
            public byte[] Raw;
        }

        /// <summary>One paragraph, table, picture – or the start of a slide.</summary>
        public sealed class Block
        {
            public string Text, Image;
            public int Heading, Level, Slide;
            public bool Bullet;
            public List<List<string>> Table;
        }

        /// <summary>Reads the file (background thread). Null when it isn't a readable Office file.</summary>
        public static Loaded Load(string path)
        {
            try
            {
                // also a file that is open in Word or Excel right now
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var head = new byte[8];
                int got = fs.Read(head, 0, 8);
                fs.Position = 0;
                if (got < 5) return null;
                if (head[0] == 0xD0 && head[1] == 0xCF) return fs.Length > 150_000_000 ? null : OfficeOld.Load(All(fs));
                if (head[0] == '{' && head[1] == '\\' && head[2] == 'r' && head[3] == 't' && head[4] == 'f')
                    return fs.Length > 8_000_000 ? null : new Loaded { Kind = "rtf", Raw = All(fs) };
                if (head[0] != 'P' || head[1] != 'K') return null;
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                if (zip.GetEntry("word/document.xml") != null) return LoadDocx(zip);
                if (zip.GetEntry("xl/workbook.xml") != null) return LoadXlsx(zip);
                if (zip.GetEntry("ppt/presentation.xml") != null) return LoadPptx(zip);
                if (zip.GetEntry("content.xml") != null) return LoadOpen(zip);
                return null;
            }
            catch { return null; }
        }

        private static byte[] All(Stream s)
        {
            var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        /// <summary>A part by name – some programs write "SharedStrings.xml" where the file says "sharedStrings.xml".</summary>
        private static ZipArchiveEntry Entry(ZipArchive zip, string name) =>
            zip.GetEntry(name) ?? zip.Entries.FirstOrDefault(x => x.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Only the first rows of a sheet – a sheet can have a million of them.</summary>
        private static XDocument SheetXml(ZipArchive zip, string name)
        {
            var e = Entry(zip, name);
            if (e == null) return null;
            using var s = e.Open();
            using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var root = new XElement(S + "sheetData");
            int n = 0;
            reader.MoveToContent();
            while (!reader.EOF && n <= MaxRows)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "row") { root.Add(XNode.ReadFrom(reader)); n++; }
                else reader.Read();
            }
            foreach (var el in root.Descendants()) el.Name = Usual(el.Name);
            return new XDocument(root);
        }

        private static XDocument Xml(ZipArchive zip, string name)
        {
            var e = Entry(zip, name);
            if (e == null) return null;
            if (e.Length > 200_000_000) throw new InvalidDataException();
            using var s = e.Open();
            using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            // "Strict Open XML" files use other names for the same things
            if (doc.Root?.Name.NamespaceName.StartsWith("http://purl.oclc.org/ooxml/") == true)
                foreach (var el in doc.Root.DescendantsAndSelf())
                {
                    el.Name = Usual(el.Name);
                    if (el.Attributes().Any(a => a.Name.NamespaceName.StartsWith("http://purl.oclc.org/")))
                        el.ReplaceAttributes(el.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(Usual(a.Name), a.Value)).ToArray());
                }
            return doc;
        }

        private static XName Usual(XName n) => n.NamespaceName switch
        {
            "http://purl.oclc.org/ooxml/wordprocessingml/main" => W + n.LocalName,
            "http://purl.oclc.org/ooxml/drawingml/main" => A + n.LocalName,
            "http://purl.oclc.org/ooxml/officeDocument/relationships" => R + n.LocalName,
            "http://purl.oclc.org/ooxml/drawingml/wordprocessingDrawing" => WP + n.LocalName,
            "http://purl.oclc.org/ooxml/spreadsheetml/main" => S + n.LocalName,
            "http://purl.oclc.org/ooxml/presentationml/main" => P + n.LocalName,
            _ => n,
        };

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
                    l.Shared.Add(string.Concat(si.Descendants(S + "t").Where(t => t.Parent.Name != S + "rPh").Select(t => t.Value)));
            var st = Xml(zip, "xl/styles.xml");
            if (st != null)
            {
                var codes = new Dictionary<int, string>();
                foreach (var f in st.Descendants(S + "numFmt")) if (int.TryParse((string)f.Attribute("numFmtId"), out var fid)) codes[fid] = (string)f.Attribute("formatCode");
                foreach (var xf in st.Root.Element(S + "cellXfs")?.Elements(S + "xf") ?? Enumerable.Empty<XElement>())
                {
                    int fid = int.TryParse((string)xf.Attribute("numFmtId"), out var i) ? i : 0;
                    l.Formats.Add((fid, codes.GetValueOrDefault(fid)));
                }
            }
            l.Date1904 = (string)wb.Descendants(S + "workbookPr").FirstOrDefault()?.Attribute("date1904") is "1" or "true";
            foreach (var sh in wb.Descendants(S + "sheet").Where(x => (string)x.Attribute("state") is not ("hidden" or "veryHidden")).Take(MaxSheets))
            {
                var id = (string)sh.Attribute(R + "id");
                if (id == null || !l.Rels.TryGetValue(id, out var part)) continue;
                var doc = SheetXml(zip, part);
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

        // ---------------- OpenDocument (LibreOffice…) ----------------
        private static readonly XNamespace OT = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        private static readonly XNamespace OB = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
        private static readonly XNamespace OD = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
        private static readonly XNamespace OO = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        private static readonly XNamespace XL = "http://www.w3.org/1999/xlink";

        private static Loaded LoadOpen(ZipArchive zip)
        {
            var body = Xml(zip, "content.xml")?.Root?.Element(OO + "body");
            if (body == null) return null;
            if (body.Element(OO + "spreadsheet") is { } book)
            {
                var sheets = new Loaded { Kind = "sheets" };
                foreach (var t in book.Elements(OB + "table").Take(MaxSheets)) sheets.Sheets.Add(((string)t.Attribute(OB + "name") ?? "", OpenCells(t)));
                return sheets;
            }
            var l = new Loaded { Kind = "blocks" };
            if (body.Element(OO + "presentation") is { } show)
            {
                int n = 0;
                foreach (var page in show.Elements(OD + "page").Take(200))
                {
                    l.Blocks.Add(new Block { Slide = ++n });
                    foreach (var el in page.Elements().Where(e => e.Name.LocalName is not ("notes" or "forms"))) OpenBlocks(el, l, 0, false, (string)el.Attributes().FirstOrDefault(a => a.Name.LocalName == "class") == "title");
                }
            }
            else if (body.Element(OO + "text") is { } text) foreach (var el in text.Elements()) OpenBlocks(el, l, 0, false, false);
            else return null;
            var pics = l.Blocks.Where(b => b.Image != null).Select(b => b.Image).Distinct().ToList();
            LoadImages(zip, pics, pics.ToDictionary(x => x), l.Images);
            return l;
        }

        private static void OpenBlocks(XElement el, Loaded l, int level, bool bullet, bool title)
        {
            if (l.Blocks.Count > 6000) return;
            if (el.Name == OT + "p" || el.Name == OT + "h")
            {
                int h = title ? 1 : el.Name == OT + "h" ? (int.TryParse((string)el.Attribute(OT + "outline-level"), out var ol) ? ol : 1) : 0;
                var s = OpenText(el);
                var pics = el.Descendants(OD + "image").ToList();
                if (s.Length > 0 || pics.Count == 0) l.Blocks.Add(new Block { Text = s, Heading = h, Bullet = bullet, Level = Math.Max(0, level - 1) });
                foreach (var i in pics) l.Blocks.Add(new Block { Image = (string)i.Attribute(XL + "href") });
            }
            else if (el.Name == OB + "table") l.Blocks.Add(new Block { Table = OpenCells(el).GroupBy(c => c.r).Select(g => Row(g.Select(c => (c.c, c.v)))).ToList() });
            else if (el.Name == OD + "image") { if (el.Attribute(XL + "href") != null) l.Blocks.Add(new Block { Image = (string)el.Attribute(XL + "href") }); }
            else if (el.Name.LocalName is "tracked-changes" or "forms" or "sequence-decls" or "table-of-content-source") { }
            else
            {
                bool list = el.Name == OT + "list";
                foreach (var c in el.Elements())
                {
                    // a picture has its replacement (another format) next to it: only the first
                    if (el.Name == OD + "frame" && c.Name == OD + "image" && c.ElementsBeforeSelf().Any()) continue;
                    OpenBlocks(c, l, list ? level + 1 : level, bullet || list, title);
                }
            }
        }

        private static List<string> Row(IEnumerable<(int c, string v)> cells)
        {
            var row = new List<string>();
            foreach (var (c, v) in cells) { while (row.Count < c - 1) row.Add(""); row.Add(v); }
            return row;
        }

        private static string OpenText(XElement p)
        {
            var sb = new System.Text.StringBuilder();
            void Walk(XElement e)
            {
                foreach (var n in e.Nodes())
                {
                    if (n is XText t) sb.Append(t.Value.Replace('\n', ' '));
                    else if (n is XElement x)
                    {
                        if (x.Name == OT + "s") sb.Append(' ', int.TryParse((string)x.Attribute(OT + "c"), out var c) ? Math.Clamp(c, 1, 200) : 1);
                        else if (x.Name == OT + "tab") sb.Append('\t');
                        else if (x.Name == OT + "line-break") sb.Append('\n');
                        else if (x.Name.LocalName is not ("note" or "annotation" or "image")) Walk(x);
                    }
                }
            }
            Walk(p);
            return sb.ToString();
        }

        private static List<(int r, int c, string v)> OpenCells(XElement table)
        {
            var cells = new List<(int, int, string)>();
            int r = 1;
            foreach (var row in table.Descendants(OB + "table-row").Where(x => x.Ancestors(OB + "table").First() == table))
            {
                if (r > MaxRows) break;
                int again = int.TryParse((string)row.Attribute(OB + "number-rows-repeated"), out var rr) ? rr : 1;
                var line = new List<(int c, string v)>();
                int c = 1;
                foreach (var cell in row.Elements().Where(x => x.Name == OB + "table-cell" || x.Name == OB + "covered-table-cell"))
                {
                    int n = int.TryParse((string)cell.Attribute(OB + "number-columns-repeated"), out var cr) ? cr : 1;
                    var v = string.Join("\n", cell.Elements(OT + "p").Select(OpenText));
                    if (v.Length > 0) for (int i = 0; i < n && c + i <= MaxCols; i++) line.Add((c + i, v));
                    if ((c += Math.Min(n, MaxCols + 1)) > MaxCols) break;
                }
                if (line.Count > 0) for (int i = 0; i < again && r + i <= MaxRows; i++) foreach (var (cc, v) in line) cells.Add((r + i, cc, v));
                r += Math.Min(again, MaxRows + 1);
            }
            return cells;
        }

        // ---------------- numbers as Excel shows them ----------------
        /// <summary>Dates, times, percents and fixed decimals by the cell's number format; the rest as the plain number.</summary>
        internal static string FormatNumber(double v, int id, string code, bool d1904)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var f = code == null ? "" : System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\\\.|_.|\\*.|\\[[^\\]hms]*\\]", "").Split(';')[0].ToLowerInvariant();
            bool general = f.Length == 0 || f.Contains("general");
            bool date = id is >= 14 and <= 17 or 22 or >= 27 and <= 31 or 36 or >= 50 and <= 58, time = id is >= 18 and <= 22 or >= 32 and <= 35 or >= 45 and <= 47;
            if (code != null && !general)
            {
                time = f.Contains('h') || f.Contains('s');
                date = f.Contains('y') || f.Contains('d') || f.Contains('m') && !time;
            }
            if ((date || time) && v >= 0 && v < 2_958_466)
            {
                try
                {
                    var d = DateTime.FromOADate(v + (d1904 ? 1462 : 0));
                    return !date ? (v >= 1 ? $"{(int)(v * 24)}:{d:mm:ss}" : d.ToString("T")) : d.ToString(time ? "g" : "d");
                }
                catch { }
            }
            int dot = f.IndexOf('.');
            int dec = id is 2 or 4 or 10 or 39 or 40 ? 2 : code != null && !general ? (dot < 0 ? 0 : f.Skip(dot + 1).TakeWhile(x => x is '0' or '#' or '?').Count()) : -1;
            if (id is 9 or 10 || f.Contains('%')) return Math.Round(v * 100, Math.Clamp(dec, 0, 10)).ToString(inv) + "%";
            if (dec >= 0 && dec <= 10 && !f.Contains('/') && !f.Contains("e+") && (f.Length == 0 || f.Contains('0') || f.Contains('#'))) return v.ToString("F" + dec, inv);
            return Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e15 ? Math.Round(v).ToString(inv) : v.ToString("G10", inv);
        }

        // ================= building the page (UI thread) =================
        /// <param name="brief">For the narrow side panel: smaller margins and only the beginning of a long document, so going through files stays quick.</param>
        public static FlowDocument Build(Loaded l, bool brief = false)
        {
            int paragraphs = brief ? 400 : 4000, rows = brief ? 80 : MaxRows, slides = brief ? 40 : 200;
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
                    case "docx": BuildDocx(l, fd, paragraphs); break;
                    case "xlsx": XlsxCells(l); BuildSheets(l, fd, rows); break;
                    case "sheets": BuildSheets(l, fd, rows); break;
                    case "blocks": BuildBlocks(l, fd, paragraphs); break;
                    case "rtf":
                        using (var ms = new MemoryStream(l.Raw)) new TextRange(fd.ContentStart, fd.ContentEnd).Load(ms, DataFormats.Rtf);
                        break;
                    default: BuildPptx(l, fd, slides); break;
                }
            }
            catch { }
            if (brief) fd.PagePadding = new Thickness(14, 12, 14, 14);
            return fd;
        }

        // ---------------- Word ----------------
        private static void BuildDocx(Loaded l, FlowDocument fd, int max)
        {
            var body = l.Main.Root.Element(W + "body");
            if (body == null) return;
            int count = 0;
            foreach (var el in body.Elements())
            {
                if (++count > max) { More(fd); break; }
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
                Heading(para, lvl);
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
        private static void BuildSheets(Loaded l, FlowDocument fd, int max)
        {
            fd.FontFamily = new FontFamily("Segoe UI");
            fd.FontSize = 12.5;
            fd.PagePadding = new Thickness(20, 16, 20, 24);
            foreach (var (name, all) in l.Sheets)
            {
                if (l.Sheets.Count > 1)
                    fd.Blocks.Add(new Paragraph(new Run(name)) { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6), Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x6F, 0x42)) });
                if (all.Count == 0) { fd.Blocks.Add(new Paragraph(new Run("—")) { Foreground = Brushes.Gray }); continue; }
                int minRow = all.Min(x => x.r), lastRow = all.Max(x => x.r), maxRow = Math.Min(lastRow, minRow + max - 1);
                var cells = all.Where(x => x.r <= maxRow).ToList();
                int maxCol = cells.Max(x => x.c);
                var t = new Table { CellSpacing = 0, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(0.5), Margin = new Thickness(0, 0, 0, 14) };
                t.Columns.Add(new TableColumn { Width = new GridLength(34) });
                double wide = 34;
                for (int i = 1; i <= maxCol; i++)
                {
                    // as wide as its text needs, within reason (long texts wrap)
                    double w = Math.Clamp(cells.Where(x => x.c == i).Select(x => x.v.Length).DefaultIfEmpty(0).Max() * 7 + 14, 44, 260);
                    t.Columns.Add(new TableColumn { Width = new GridLength(w) });
                    wide += w;
                }
                fd.MinPageWidth = Math.Max(fd.MinPageWidth, wide + fd.PagePadding.Left + fd.PagePadding.Right + 6);   // wider than the window: it scrolls
                var g = new TableRowGroup();
                t.RowGroups.Add(g);
                var head = new TableRow { Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)) };
                head.Cells.Add(Cell("", true));
                for (int i = 1; i <= maxCol; i++) head.Cells.Add(Cell(ColName(i), true));
                g.Rows.Add(head);
                var byRow = cells.ToLookup(x => x.r);
                for (int r = minRow; r <= maxRow; r++)
                {
                    var tr = new TableRow();
                    tr.Cells.Add(Cell(r.ToString(), true));
                    var vals = new string[maxCol + 1];
                    foreach (var x in byRow[r]) vals[x.c] = x.v;
                    for (int c = 1; c <= maxCol; c++)
                    {
                        string v = vals[c] ?? "";
                        var cell = Cell(v, false);
                        if (double.TryParse(v.TrimEnd('%'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out _)) foreach (var b in cell.Blocks) b.TextAlignment = TextAlignment.Right;
                        tr.Cells.Add(cell);
                    }
                    g.Rows.Add(tr);
                }
                fd.Blocks.Add(t);
                if (lastRow > maxRow || lastRow >= MaxRows) More(fd);
            }
        }

        /// <summary>"…": the file goes on, this is only its beginning.</summary>
        private static void More(FlowDocument fd) => fd.Blocks.Add(new Paragraph(new Run("…")) { FontSize = 20, Foreground = Brushes.Gray, TextAlignment = TextAlignment.Center });

        private static void XlsxCells(Loaded l)
        {
            foreach (var (name, doc, _) in l.Parts)
            {
                var cells = new List<(int r, int c, string v)>();
                int rowNo = 0;
                foreach (var row in doc.Descendants(S + "row"))
                {
                    rowNo = int.TryParse((string)row.Attribute("r"), out var rr) ? rr : rowNo + 1;
                    if (rowNo > MaxRows && cells.Count > 0) break;
                    int colNo = 0;
                    foreach (var c in row.Elements(S + "c"))
                    {
                        colNo = Col((string)c.Attribute("r")) is var cc and > 0 ? cc : colNo + 1;
                        if (colNo > MaxCols) continue;
                        var v = CellText(l, c);
                        if (!string.IsNullOrEmpty(v)) cells.Add((rowNo, colNo, v));
                    }
                }
                l.Sheets.Add((name, cells));
            }
        }

        // ---------------- old Office files and OpenDocument ----------------
        private static void BuildBlocks(Loaded l, FlowDocument fd, int max)
        {
            bool slides = l.Blocks.Any(b => b.Slide > 0);
            if (slides)
            {
                fd.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));
                fd.FontFamily = new FontFamily("Segoe UI");
                fd.PagePadding = new Thickness(24, 18, 24, 24);
            }
            Section slide = null;
            int n = 0;
            foreach (var b in l.Blocks)
            {
                if (++n > max) { More(fd); break; }
                if (b.Slide > 0) { fd.Blocks.Add(slide = SlidePage(b.Slide)); continue; }
                AddBlock(b, slide != null ? slide.Blocks : fd.Blocks, l);
            }
        }

        private static void AddBlock(Block b, BlockCollection into, Loaded l)
        {
            if (b.Image != null)
            {
                if (l.Images.TryGetValue(b.Image, out var bmp))
                    into.Add(new BlockUIContainer(new System.Windows.Controls.Image { Source = bmp, MaxHeight = 420, MaxWidth = Math.Min(620, bmp.PixelWidth), Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }) { Margin = new Thickness(0, 4, 0, 8) });
                return;
            }
            if (b.Table != null)
            {
                var t = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 12), BorderBrush = Brushes.Silver, BorderThickness = new Thickness(0.5) };
                var g = new TableRowGroup();
                t.RowGroups.Add(g);
                int cols = b.Table.Count == 0 ? 0 : b.Table.Max(r => r.Count);
                foreach (var r in b.Table.Take(500))
                {
                    var tr = new TableRow();
                    for (int i = 0; i < cols; i++)
                        tr.Cells.Add(new TableCell(new Paragraph(new Run(i < r.Count ? r[i] : "")) { Margin = new Thickness(0) }) { BorderBrush = Brushes.Silver, BorderThickness = new Thickness(0.5), Padding = new Thickness(5, 3, 5, 3) });
                    g.Rows.Add(tr);
                }
                into.Add(t);
                return;
            }
            var p = new Paragraph { Margin = new Thickness(Math.Min(b.Level, 8) * 18, 0, 0, b.Bullet ? 4 : 8) };
            if (b.Heading > 0) Heading(p, b.Heading);
            if (b.Bullet && !string.IsNullOrWhiteSpace(b.Text)) { p.Inlines.Add(new Run("•  ") { Foreground = Brushes.Gray }); }
            p.Inlines.Add(new Run(b.Text));
            into.Add(p);
        }

        private static void Heading(Paragraph para, int lvl)
        {
            para.FontSize = lvl switch { 1 => 22, 2 => 18, 3 => 16, _ => 15 };
            para.FontWeight = FontWeights.SemiBold;
            para.Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x68));
            para.Margin = new Thickness(0, 12, 0, 6);
        }

        private static Section SlidePage(int n)
        {
            var s = new Section { Background = Brushes.White, Padding = new Thickness(28, 18, 28, 22), Margin = new Thickness(0, 0, 0, 18), BorderBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), BorderThickness = new Thickness(1) };
            s.Blocks.Add(new Paragraph(new Run(n.ToString())) { FontSize = 11, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 4) });
            return s;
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
            if ((t == null || t == "n") && double.TryParse(v, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d))
            {
                var f = int.TryParse((string)c.Attribute("s"), out var si) && si >= 0 && si < l.Formats.Count ? l.Formats[si] : default;
                return FormatNumber(d, f.id, f.code, l.Date1904);
            }
            return v;
        }

        // ---------------- PowerPoint ----------------
        private static void BuildPptx(Loaded l, FlowDocument fd, int max)
        {
            fd.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));
            fd.FontFamily = new FontFamily("Segoe UI");
            fd.PagePadding = new Thickness(24, 18, 24, 24);
            int n = 0;
            foreach (var (_, doc, rels) in l.Parts)
            {
                if (++n > max) { More(fd); break; }
                var slide = SlidePage(n);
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
