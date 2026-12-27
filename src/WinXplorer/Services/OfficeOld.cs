using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WinXplorer.Services
{
    /// <summary>
    /// The old Office files (.doc / .xls / .ppt, Office 97–2003) read without Office: a "compound file" (a small file
    /// system in a file) with binary records in it. Gives the text – with headings, lists and tables for Word, the
    /// cells of every sheet for Excel, the texts of every slide for PowerPoint – to <see cref="OfficeRender"/>.
    /// </summary>
    internal static class OfficeOld
    {
        /// <summary>Null when it isn't one of these files, or when it is password-protected.</summary>
        public static OfficeRender.Loaded Load(byte[] file)
        {
            var c = new Compound(file);
            if (c.Stream("WordDocument") is { } w) return Word(c, w);
            if (c.Stream("Workbook") is { } x) return Excel(x);
            if (c.Stream("PowerPoint Document") is { } p) return PowerPoint(p, c.Stream("Current User"));
            return null;
        }

        private static ushort U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);
        private static int I32(byte[] b, int o) => BitConverter.ToInt32(b, o);
        private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);

        private static Encoding _ansi;
        private static Encoding Ansi
        {
            get
            {
                if (_ansi == null) { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); _ansi = Encoding.GetEncoding(1252); }
                return _ansi;
            }
        }

        // ================= the compound file =================
        private sealed class Compound
        {
            private readonly byte[] _f;
            private readonly int _sec, _mini, _cutoff;
            private readonly List<int> _fat = new(), _miniFat = new();
            private readonly byte[] _miniData = Array.Empty<byte>();
            private readonly Dictionary<string, (int start, long size)> _streams = new(StringComparer.OrdinalIgnoreCase);

            public Compound(byte[] f)
            {
                _f = f;
                if (f.Length < 512 || U32(f, 0) != 0xE011CFD0) throw new InvalidDataException();
                _sec = 1 << U16(f, 30);
                _mini = 1 << U16(f, 32);
                if (_sec is not (512 or 4096) || _mini != 64) throw new InvalidDataException();
                _cutoff = I32(f, 56);
                // where the allocation table is: 109 places in the header, the rest in a chain of sectors
                var fatSectors = new List<int>();
                for (int i = 0; i < 109; i++) { int s = I32(f, 76 + i * 4); if (s >= 0) fatSectors.Add(s); }
                int dif = I32(f, 68), per = _sec / 4;
                for (int guard = 0; dif >= 0 && guard < 10_000; guard++)
                {
                    int at = At(dif);
                    for (int i = 0; i < per - 1; i++) { int s = I32(f, at + i * 4); if (s >= 0) fatSectors.Add(s); }
                    dif = I32(f, at + (per - 1) * 4);
                }
                foreach (var s in fatSectors) AddTable(_fat, s);
                foreach (var s in Chain(I32(f, 60), _fat)) AddTable(_miniFat, s);

                var dir = Read(I32(f, 48), long.MaxValue);
                for (int o = 0; o + 128 <= dir.Length; o += 128)
                {
                    int type = dir[o + 66], len = U16(dir, o + 64);
                    if (type is not (2 or 5) || len < 2 || len > 64) continue;
                    var name = Encoding.Unicode.GetString(dir, o, len - 2);
                    int start = I32(dir, o + 116);
                    long size = U32(dir, o + 120);
                    if (type == 5) _miniData = Read(start, size);
                    else _streams.TryAdd(name, (start, size));   // the first one is the document's own, not an embedded one's
                }
            }

            private int At(int sector)
            {
                long p = (sector + 1L) * _sec;
                if (sector < 0 || p + 4 > _f.Length) throw new InvalidDataException();
                return (int)p;
            }

            private void AddTable(List<int> t, int sector)
            {
                int at = At(sector);
                for (int i = 0; i < _sec && at + i + 4 <= _f.Length; i += 4) t.Add(I32(_f, at + i));
            }

            private static IEnumerable<int> Chain(int s, List<int> table)
            {
                for (int n = 0; s >= 0 && s < table.Count && n <= table.Count; n++) { yield return s; s = table[s]; }
            }

            private byte[] Read(int start, long size)
            {
                var ms = new MemoryStream();
                foreach (var s in Chain(start, _fat))
                {
                    int at = At(s);
                    ms.Write(_f, at, (int)Math.Min(Math.Min(_sec, _f.Length - at), size - ms.Length));
                    if (ms.Length >= size) break;
                }
                return ms.ToArray();
            }

            public byte[] Stream(string name)
            {
                if (!_streams.TryGetValue(name, out var e)) return null;
                if (e.size >= _cutoff) return Read(e.start, e.size);
                var ms = new MemoryStream();
                foreach (var s in Chain(e.start, _miniFat))
                {
                    int at = s * _mini;
                    if (at >= _miniData.Length) break;
                    ms.Write(_miniData, at, (int)Math.Min(Math.Min(_mini, _miniData.Length - at), e.size - ms.Length));
                    if (ms.Length >= e.size) break;
                }
                return ms.ToArray();
            }
        }

        // ================= Word =================
        private struct ParaProps { public int Style, List, Level; public bool InTable, RowEnd; }

        private static OfficeRender.Loaded Word(Compound c, byte[] w)
        {
            if (w.Length < 0x1AA || U16(w, 0) != 0xA5EC || U16(w, 2) < 0xC1) return null;   // Word 97 and newer
            int flags = U16(w, 0x0A);
            if ((flags & 0x0100) != 0) return null;   // password
            var table = c.Stream((flags & 0x0200) != 0 ? "1Table" : "0Table");
            if (table == null) return null;
            int main = Math.Min(I32(w, 0x4C), 600_000);   // the document itself, without footnotes and headers

            // the pieces: which part of the text is where in the file, and whether it has one or two bytes a letter
            var text = new StringBuilder();
            var place = new List<int>();   // each letter's place in the file: its paragraph's look is looked up by that
            int p = I32(w, 0x1A2), end = p + I32(w, 0x1A6);
            while (p < end && table[p] == 1) p += 3 + U16(table, p + 1);
            if (p >= end || table[p] != 2) return null;
            int size = I32(table, p + 1), n = (size - 4) / 12, cps = p + 5, pcds = cps + (n + 1) * 4;
            for (int i = 0; i < n && text.Length < main; i++)
            {
                int len = Math.Min(I32(table, cps + (i + 1) * 4) - I32(table, cps + i * 4), main - text.Length);
                uint fc = U32(table, pcds + i * 8 + 2);
                bool one = (fc & 0x40000000) != 0;
                int at = (int)(fc & 0x3FFFFFFF);
                if (one) at /= 2;
                int step = one ? 1 : 2;
                len = Math.Min(len, (w.Length - at) / step);
                if (len <= 0) continue;
                text.Append(one ? Ansi.GetString(w, at, len) : Encoding.Unicode.GetString(w, at, len * 2));
                for (int k = 0; k < len; k++) place.Add(at + k * step);
            }

            var props = Paragraphs(w, table);
            var starts = props.Select(x => x.from).ToArray();
            ParaProps At(int pos)
            {
                int i = Array.BinarySearch(starts, pos);
                if (i < 0) i = ~i - 1;
                return i >= 0 && pos < props[i].to ? props[i].props : default;
            }

            var l = new OfficeRender.Loaded { Kind = "blocks" };
            var sb = new StringBuilder();
            List<List<string>> rows = null;
            List<string> row = null;
            var cell = new StringBuilder();
            int field = 0;   // inside a field's code (HYPERLINK "…", PAGE…): only its result is text
            var fields = new Stack<bool>();
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                switch (ch)
                {
                    case '\x13': fields.Push(true); field++; continue;
                    case '\x14': if (fields.Count > 0 && fields.Pop()) field--; fields.Push(false); continue;
                    case '\x15': if (fields.Count > 0 && fields.Pop()) field--; continue;
                }
                if (field > 0 && ch is not ('\r' or '\a')) continue;
                if (ch is '\r' or '\a' or '\f')
                {
                    var pr = At(place[i]);
                    var s = sb.ToString();
                    sb.Clear();
                    if (pr.InTable || ch == '\a')
                    {
                        rows ??= new();
                        row ??= new();
                        if (pr.RowEnd) { rows.Add(row); row = null; cell.Clear(); continue; }
                        if (cell.Length > 0) cell.Append('\n');
                        cell.Append(s);
                        if (ch == '\a') { row.Add(cell.ToString()); cell.Clear(); }
                        continue;
                    }
                    if (rows != null) { if (row is { Count: > 0 }) rows.Add(row); l.Blocks.Add(new OfficeRender.Block { Table = rows }); rows = null; row = null; cell.Clear(); }
                    l.Blocks.Add(new OfficeRender.Block { Text = s, Heading = pr.Style is >= 1 and <= 9 ? pr.Style : 0, Bullet = pr.List > 0, Level = pr.Level });
                    continue;
                }
                if (ch == '\v') sb.Append('\n');
                else if (ch == '\x1E') sb.Append('-');
                else if (ch == '\t' || ch >= ' ') sb.Append(ch);
            }
            if (rows != null) { if (row is { Count: > 0 }) rows.Add(row); l.Blocks.Add(new OfficeRender.Block { Table = rows }); }
            if (sb.Length > 0) l.Blocks.Add(new OfficeRender.Block { Text = sb.ToString() });
            return l;
        }

        /// <summary>Every paragraph's style, list and table marks, by its place in the file.</summary>
        private static List<(int from, int to, ParaProps props)> Paragraphs(byte[] w, byte[] table)
        {
            var list = new List<(int, int, ParaProps)>();
            try
            {
                int at = I32(w, 0x102), size = I32(w, 0x106), n = (size - 4) / 8;
                for (int i = 0; i < n; i++)
                {
                    int page = I32(table, at + (n + 1) * 4 + i * 4) & 0x3FFFFF;
                    int o = page * 512;
                    if (o + 512 > w.Length) continue;
                    int count = w[o + 511];
                    for (int k = 0; k < count; k++)
                    {
                        int from = I32(w, o + k * 4), to = I32(w, o + k * 4 + 4);
                        var pr = new ParaProps();
                        int bx = w[o + (count + 1) * 4 + k * 13] * 2;
                        if (bx > 0)
                        {
                            int q = o + bx, len = w[q] != 0 ? w[q] * 2 - 1 : w[q + 1] * 2;
                            q += w[q] != 0 ? 1 : 2;
                            int stop = Math.Min(q + len, o + 511);
                            pr.Style = U16(w, q);
                            Sprms(w, q + 2, stop, ref pr);
                        }
                        list.Add((from, to, pr));
                    }
                }
            }
            catch { }
            list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return list;
        }

        private static void Sprms(byte[] w, int q, int stop, ref ParaProps pr)
        {
            while (q + 2 < stop)
            {
                int op = U16(w, q);
                q += 2;
                switch (op)
                {
                    case 0x2416: pr.InTable = w[q] != 0; break;
                    case 0x2417: pr.RowEnd = w[q] != 0; break;
                    case 0x260A: pr.Level = w[q]; break;
                    case 0x460B: pr.List = U16(w, q); break;
                }
                q += (op >> 13) switch
                {
                    0 or 1 => 1,
                    2 or 4 or 5 => 2,
                    3 => 4,
                    7 => 3,
                    _ => op == 0xD608 ? U16(w, q) + 1 : w[q] + 1,
                };
            }
        }

        // ================= Excel =================
        private static OfficeRender.Loaded Excel(byte[] x)
        {
            var l = new OfficeRender.Loaded { Kind = "sheets" };
            var sheets = new List<(string name, int at)>();
            var shared = new List<string>();
            var formats = new Dictionary<int, string>();
            var xfs = new List<int>();
            bool d1904 = false;

            for (int o = 0; o + 4 <= x.Length;)
            {
                int id = U16(x, o), len = U16(x, o + 2), d = o + 4;
                if (d + len > x.Length || id == 0x0A) break;
                switch (id)
                {
                    case 0x809 when U16(x, d) != 0x600: return null;   // older than Excel 97
                    case 0x2F: return null;                            // password
                    case 0x22: d1904 = U16(x, d) == 1; break;
                    case 0x85:
                        if (x[d + 5] == 0) sheets.Add((ShortString(x, d + 6), I32(x, d)));
                        break;
                    case 0x41E: formats[U16(x, d)] = LongString(x, d + 2); break;
                    case 0xE0: xfs.Add(U16(x, d + 2)); break;
                    case 0xFC:
                        {
                            // the texts go on over several records
                            var parts = new List<(int from, int to)> { (d, d + len) };
                            int nx = d + len;
                            while (nx + 4 <= x.Length && U16(x, nx) == 0x3C) { int cl = U16(x, nx + 2); parts.Add((nx + 4, Math.Min(nx + 4 + cl, x.Length))); nx += 4 + cl; }
                            Shared(x, parts, shared);
                            break;
                        }
                }
                o = d + len;
            }

            string Number(double v, int xf) { int f = xf < xfs.Count ? xfs[xf] : 0; return OfficeRender.FormatNumber(v, f, formats.GetValueOrDefault(f), d1904); }

            foreach (var (name, at) in sheets.Take(OfficeRender.MaxSheets))
            {
                var cells = new List<(int r, int c, string v)>();
                (int r, int c)? waiting = null;   // a formula whose text result comes in the next record
                int depth = 0;
                for (int o = at; o >= 0 && o + 4 <= x.Length;)
                {
                    int id = U16(x, o), len = U16(x, o + 2), d = o + 4;
                    if (d + len > x.Length) break;
                    o = d + len;
                    if (id == 0x809) { depth++; continue; }
                    if (id == 0x0A) { if (--depth <= 0) break; continue; }
                    if (depth > 1 || len < 6) { if (id != 0x207) continue; }   // a chart inside the sheet
                    if (id == 0x207) { if (waiting is { } f) cells.Add((f.r, f.c, LongString(x, d))); waiting = null; continue; }
                    int r = U16(x, d) + 1, c = U16(x, d + 2) + 1;
                    if (id is not (0xFD or 0x203 or 0x27E or 0xBD or 0x06 or 0x204 or 0x205)) continue;
                    if (r > OfficeRender.MaxRows || c > OfficeRender.MaxCols) continue;
                    int xf = U16(x, d + 4);
                    switch (id)
                    {
                        case 0xFD: { int i = I32(x, d + 6); if (i >= 0 && i < shared.Count) cells.Add((r, c, shared[i])); break; }
                        case 0x204: cells.Add((r, c, LongString(x, d + 6))); break;
                        case 0x203: cells.Add((r, c, Number(BitConverter.ToDouble(x, d + 6), xf))); break;
                        case 0x27E: cells.Add((r, c, Number(Rk(I32(x, d + 6)), xf))); break;
                        case 0x205: if (x[d + 7] == 0) cells.Add((r, c, x[d + 6] != 0 ? "TRUE" : "FALSE")); break;
                        case 0xBD:
                            for (int i = 0, q = d + 4; q + 6 <= d + len - 2; i++, q += 6)
                                if (c + i <= OfficeRender.MaxCols) cells.Add((r, c + i, Number(Rk(I32(x, q + 2)), U16(x, q))));
                            break;
                        case 0x06:
                            if (U16(x, d + 12) != 0xFFFF) cells.Add((r, c, Number(BitConverter.ToDouble(x, d + 6), xf)));
                            else if (x[d + 6] == 0) waiting = (r, c);
                            else if (x[d + 6] == 1) cells.Add((r, c, x[d + 8] != 0 ? "TRUE" : "FALSE"));
                            break;
                    }
                }
                l.Sheets.Add((name, cells));
            }
            return l;
        }

        private static double Rk(int v)
        {
            double d = (v & 2) != 0 ? v >> 2 : BitConverter.Int64BitsToDouble((long)(v & ~3) << 32);
            return (v & 1) != 0 ? d / 100 : d;
        }

        private static string Letters(byte[] b, int at, int n, bool wide)
        {
            n = Math.Max(0, Math.Min(n, (b.Length - at) / (wide ? 2 : 1)));
            return wide ? Encoding.Unicode.GetString(b, at, n * 2) : Encoding.Latin1.GetString(b, at, n);
        }
        private static string ShortString(byte[] b, int at) => Letters(b, at + 2, b[at], (b[at + 1] & 1) != 0);
        private static string LongString(byte[] b, int at) => Letters(b, at + 3, U16(b, at), (b[at + 2] & 1) != 0);

        private static void Shared(byte[] x, List<(int from, int to)> parts, List<string> into)
        {
            int part = 0, p = parts[0].from;
            bool Next() { if (++part >= parts.Count) return false; p = parts[part].from; return true; }
            bool Skip(int n)
            {
                while (n > 0)
                {
                    int have = parts[part].to - p;
                    if (have >= n) { p += n; return true; }
                    n -= have;
                    if (!Next()) return false;
                }
                return true;
            }
            int total = I32(x, p + 4);
            p += 8;
            for (int i = 0; i < total; i++)
            {
                if (p >= parts[part].to && !Next()) return;
                int left = U16(x, p), fl = x[p + 2];
                p += 3;
                int runs = 0, ext = 0;
                if ((fl & 8) != 0) { runs = U16(x, p); p += 2; }
                if ((fl & 4) != 0) { ext = I32(x, p); p += 4; }
                bool wide = (fl & 1) != 0;
                var sb = new StringBuilder();
                while (left > 0)
                {
                    int have = (parts[part].to - p) / (wide ? 2 : 1), take = Math.Min(left, have);
                    sb.Append(Letters(x, p, take, wide));
                    p += take * (wide ? 2 : 1);
                    left -= take;
                    if (left > 0)
                    {
                        // goes on in the next record, which says again how wide its letters are
                        if (!Next()) { into.Add(sb.ToString()); return; }
                        wide = (x[p++] & 1) != 0;
                    }
                }
                into.Add(sb.ToString());
                if (!Skip(runs * 4 + ext)) return;
            }
        }

        // ================= PowerPoint =================
        private static OfficeRender.Loaded PowerPoint(byte[] p, byte[] user)
        {
            // the file grows with every save: the newest list says where each part is now
            var parts = new Dictionary<int, int>();
            int doc = -1;
            if (user != null && user.Length >= 20)
            {
                if (U32(user, 12) == 0xF3D1C4DF) return null;   // password
                int edit = I32(user, 16);
                for (int guard = 0; edit > 0 && edit + 28 <= p.Length && guard < 1000; guard++)
                {
                    if (U16(p, edit + 2) != 0x0FF5) break;
                    if (doc < 0) doc = I32(p, edit + 24);
                    int dir = I32(p, edit + 20), stop = dir + 8 + I32(p, dir + 4);
                    for (int q = dir + 8; q + 4 <= stop;)
                    {
                        uint h = U32(p, q);
                        q += 4;
                        int id = (int)(h & 0xFFFFF), n = (int)(h >> 20);
                        for (int i = 0; i < n && q + 4 <= stop; i++, q += 4) parts.TryAdd(id + i, I32(p, q));
                    }
                    edit = I32(p, edit + 16);
                }
            }
            if (doc < 0 || !parts.TryGetValue(doc, out int docAt)) return null;

            var l = new OfficeRender.Loaded { Kind = "blocks" };
            int number = 0;
            foreach (var (type, inst, at, len) in Records(p, docAt + 8, docAt + 8 + I32(p, docAt + 4)))
            {
                if (type != 0x0FF0 || inst != 0) continue;   // the list of slides with their titles and texts
                var texts = new List<(int kind, string text)>();
                int slide = -1, kind = 1;
                void Finish()
                {
                    if (slide < 0) return;
                    l.Blocks.Add(new OfficeRender.Block { Slide = ++number });
                    foreach (var (k, t) in texts) AddText(l, k, t);
                    // the other text boxes are only in the slide itself
                    if (parts.TryGetValue(slide, out int s) && s + 8 <= p.Length && U16(p, s + 2) == 0x03EE) Boxes(p, s + 8, s + 8 + I32(p, s + 4), l, 0);
                    texts.Clear();
                }
                foreach (var r in Records(p, at, at + len))
                {
                    if (r.type == 0x03F3) { Finish(); slide = I32(p, r.at); kind = 1; if (number > 300) break; }
                    else if (r.type == 0x0F9F) kind = I32(p, r.at);
                    else if (Text(p, r) is { } t) texts.Add((kind, t));
                }
                Finish();
                break;
            }
            return l;
        }

        private static string Text(byte[] p, (int type, int inst, int at, int len) r) => r.type switch
        {
            0x0FA0 => Encoding.Unicode.GetString(p, r.at, r.len & ~1),
            0x0FA8 => Encoding.Latin1.GetString(p, r.at, r.len),
            _ => null,
        };

        private static void AddText(OfficeRender.Loaded l, int kind, string text)
        {
            bool title = kind is 0 or 6;
            foreach (var line in text.Split('\r'))
                if (!string.IsNullOrWhiteSpace(line))
                    l.Blocks.Add(new OfficeRender.Block { Text = line.Replace('\v', '\n'), Heading = title ? 1 : 0, Bullet = kind is 1 or 7 or 8 });
        }

        private static void Boxes(byte[] p, int from, int to, OfficeRender.Loaded l, int depth)
        {
            if (depth > 12) return;
            int kind = 4;
            foreach (var r in Records(p, from, to))
            {
                if (r.type == 0x0F9F) kind = I32(p, r.at);
                else if (Text(p, r) is { } t) AddText(l, kind, t);
                // the drawing, its groups, shapes and their text boxes
                else if (r.type is 0x040C or 0xF002 or 0xF003 or 0xF004 or 0xF00D) Boxes(p, r.at, r.at + r.len, l, depth + 1);
            }
        }

        private static IEnumerable<(int type, int inst, int at, int len)> Records(byte[] p, int from, int to)
        {
            to = Math.Min(to, p.Length);
            while (from >= 0 && from + 8 <= to)
            {
                int len = I32(p, from + 4);
                if (len < 0 || from + 8 + (long)len > to) yield break;
                yield return (U16(p, from + 2), U16(p, from) >> 4, from + 8, len);
                from += 8 + len;
            }
        }
    }
}
