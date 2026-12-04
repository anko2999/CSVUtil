using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CsvDiffMerge
{
    /// <summary>
    /// CSVの1行。セル配列は書き換えず、変更時は新しい CsvRow を作る（元に戻す機能のため）。
    /// </summary>
    public sealed class CsvRow
    {
        private readonly string[] _cells;
        private readonly string _raw;
        private readonly double _seq;
        private readonly bool _inserted;

        public CsvRow(string[] cells, string raw, double seq, bool inserted)
        {
            _cells = cells;
            _raw = raw;
            _seq = seq;
            _inserted = inserted;
        }

        public string[] Cells { get { return _cells; } }

        /// <summary>読み込んだときの元テキスト。変更された行は null。</summary>
        public string Raw { get { return _raw; } }

        /// <summary>元ファイル内の並び順。保存はこの順で書き出す。</summary>
        public double Seq { get { return _seq; } }

        /// <summary>マージで追加された行かどうか。</summary>
        public bool Inserted { get { return _inserted; } }

        public string Get(int index)
        {
            if (index < 0 || index >= _cells.Length) return "";
            return _cells[index] ?? "";
        }

        public CsvRow WithCell(int index, string value)
        {
            string[] c = (string[])_cells.Clone();
            if (index >= c.Length) Array.Resize(ref c, index + 1);
            c[index] = value;
            return new CsvRow(c, null, _seq, _inserted);
        }

        public CsvRow WithCells(string[] cells)
        {
            return new CsvRow(cells, null, _seq, _inserted);
        }
    }

    /// <summary>
    /// CSVファイル1つ分。文字コード・改行・クォートの付け方を覚えておき、保存時に元の形式で書き戻す。
    /// 変更していない行は読み込んだときのテキストをそのまま書き出す。
    /// </summary>
    public sealed class CsvDocument
    {
        public string FilePath;
        public Encoding Encoding;
        public string NewLine = "\r\n";
        public bool EndsWithNewLine = true;
        public List<string> Header = new List<string>();
        public string HeaderRaw;
        public List<CsvRow> Rows = new List<CsvRow>();
        public bool[] ColumnQuoted = new bool[0];
        public bool Dirty;
        /// <summary>テキスト比較モード（CSVとして解釈せず、1行＝1セル、ヘッダ行なし）。</summary>
        public bool TextMode;
        private bool _backupDone;

        public string FileName
        {
            get { return Path.GetFileName(FilePath); }
        }

        public string EncodingName
        {
            get
            {
                if (Encoding is UTF8Encoding) return Encoding.GetPreamble().Length > 0 ? "UTF-8(BOM)" : "UTF-8";
                if (Encoding.CodePage == 932) return "Shift_JIS";
                if (Encoding.CodePage == 1200) return "UTF-16";
                return Encoding.WebName;
            }
        }

        public string NewLineName
        {
            get
            {
                if (NewLine == "\r\n") return "CRLF";
                if (NewLine == "\n") return "LF";
                return "CR";
            }
        }

        // ------------------------------------------------------------ 読み込み

        public static CsvDocument Load(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Encoding enc;
            string text = Decode(bytes, out enc);

            CsvDocument doc = new CsvDocument();
            doc.FilePath = path;
            doc.Encoding = enc;
            doc.NewLine = DetectNewLine(text);
            doc.EndsWithNewLine = text.EndsWith("\n") || text.EndsWith("\r");

            List<Record> records = Parse(text);
            if (records.Count == 0) return doc;

            int width = records.Max(r => r.Fields.Count);

            Record head = records[0];
            doc.HeaderRaw = head.Raw;
            for (int c = 0; c < width; c++)
                doc.Header.Add(c < head.Fields.Count ? head.Fields[c] : "");

            int[] quoted = new int[width];
            int[] total = new int[width];
            for (int i = 1; i < records.Count; i++)
            {
                Record rec = records[i];
                string[] cells = new string[width];
                for (int c = 0; c < width; c++)
                {
                    if (c < rec.Fields.Count)
                    {
                        cells[c] = rec.Fields[c];
                        total[c]++;
                        if (rec.Quoted[c]) quoted[c]++;
                    }
                    else
                    {
                        cells[c] = "";
                    }
                }
                doc.Rows.Add(new CsvRow(cells, rec.Raw, i - 1, false));
            }

            doc.ColumnQuoted = new bool[width];
            for (int c = 0; c < width; c++)
                doc.ColumnQuoted[c] = total[c] > 0 && quoted[c] * 2 > total[c];

            return doc;
        }

        /// <summary>CSVとして解釈せず、普通のテキストとして読む（1行＝1セル）。</summary>
        public static CsvDocument LoadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Encoding enc;
            string text = Decode(bytes, out enc);

            CsvDocument doc = new CsvDocument();
            doc.FilePath = path;
            doc.Encoding = enc;
            doc.TextMode = true;
            doc.NewLine = DetectNewLine(text);
            doc.EndsWithNewLine = text.EndsWith("\n") || text.EndsWith("\r");
            doc.Header.Add("テキスト");
            doc.ColumnQuoted = new bool[1];
            if (text.Length == 0) return doc;

            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int count = doc.EndsWithNewLine ? lines.Length - 1 : lines.Length;
            for (int i = 0; i < count; i++)
                doc.Rows.Add(new CsvRow(new[] { lines[i] }, lines[i], i, false));
            return doc;
        }

        private static string Decode(byte[] b, out Encoding enc)
        {
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
            {
                enc = new UTF8Encoding(true);
                return new UTF8Encoding(false).GetString(b, 3, b.Length - 3);
            }
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
            {
                enc = Encoding.Unicode;
                return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            }
            try
            {
                // BOMなしでもUTF-8として正しく読めればUTF-8とみなす
                string s = new UTF8Encoding(false, true).GetString(b);
                enc = new UTF8Encoding(false);
                return s;
            }
            catch (DecoderFallbackException)
            {
                enc = Encoding.GetEncoding(932);
                return enc.GetString(b);
            }
        }

        private static string DetectNewLine(string text)
        {
            int i = text.IndexOfAny(new[] { '\r', '\n' });
            if (i < 0) return "\r\n";
            if (text[i] == '\n') return "\n";
            if (i + 1 < text.Length && text[i + 1] == '\n') return "\r\n";
            return "\r";
        }

        private sealed class Record
        {
            public List<string> Fields = new List<string>();
            public List<bool> Quoted = new List<bool>();
            public string Raw;
        }

        private static List<Record> Parse(string text)
        {
            List<Record> list = new List<Record>();
            Record rec = new Record();
            StringBuilder sb = new StringBuilder();
            bool inQuote = false;
            bool fieldQuoted = false;
            int rowStart = 0;
            int i = 0;
            int n = text.Length;

            while (i < n)
            {
                char c = text[i];
                if (inQuote)
                {
                    if (c == '"')
                    {
                        if (i + 1 < n && text[i + 1] == '"')
                        {
                            sb.Append('"');
                            i += 2;
                            continue;
                        }
                        inQuote = false;
                        i++;
                        continue;
                    }
                    sb.Append(c);
                    i++;
                    continue;
                }

                if (c == '"' && sb.Length == 0 && !fieldQuoted)
                {
                    inQuote = true;
                    fieldQuoted = true;
                    i++;
                    continue;
                }
                if (c == ',')
                {
                    rec.Fields.Add(sb.ToString());
                    rec.Quoted.Add(fieldQuoted);
                    sb.Length = 0;
                    fieldQuoted = false;
                    i++;
                    continue;
                }
                if (c == '\r' || c == '\n')
                {
                    rec.Fields.Add(sb.ToString());
                    rec.Quoted.Add(fieldQuoted);
                    sb.Length = 0;
                    fieldQuoted = false;
                    rec.Raw = text.Substring(rowStart, i - rowStart);
                    if (rec.Raw.Length > 0) list.Add(rec);
                    rec = new Record();
                    if (c == '\r' && i + 1 < n && text[i + 1] == '\n') i++;
                    i++;
                    rowStart = i;
                    continue;
                }
                sb.Append(c);
                i++;
            }

            if (rowStart < n)
            {
                rec.Fields.Add(sb.ToString());
                rec.Quoted.Add(fieldQuoted);
                rec.Raw = text.Substring(rowStart);
                list.Add(rec);
            }
            return list;
        }

        // ------------------------------------------------------------ 保存

        /// <summary>
        /// 元のファイルに上書き保存する。最初の保存時だけ「元ファイル名.bak」を作る。
        /// 行は元ファイルの順序で書き出し、追加行は追加位置の直前の行の後ろに入る。
        /// </summary>
        public void Save()
        {
            if (!_backupDone && File.Exists(FilePath))
            {
                File.Copy(FilePath, FilePath + ".bak", true);
                _backupDone = true;
            }

            StringBuilder sb = new StringBuilder();
            bool first = true;
            if (!TextMode)
            {
                sb.Append(HeaderRaw ?? FormatRecord(Header.ToArray()));
                first = false;
            }
            foreach (CsvRow row in Rows.OrderBy(r => r.Seq))
            {
                if (!first) sb.Append(NewLine);
                first = false;
                sb.Append(row.Raw ?? (TextMode ? row.Get(0) : FormatRecord(row.Cells)));
            }
            if (EndsWithNewLine) sb.Append(NewLine);

            byte[] pre = Encoding.GetPreamble();
            byte[] body = Encoding.GetBytes(sb.ToString());
            using (FileStream fs = new FileStream(FilePath, FileMode.Create, FileAccess.Write))
            {
                fs.Write(pre, 0, pre.Length);
                fs.Write(body, 0, body.Length);
            }
            Dirty = false;
        }

        private string FormatRecord(string[] cells)
        {
            StringBuilder sb = new StringBuilder();
            for (int c = 0; c < cells.Length; c++)
            {
                if (c > 0) sb.Append(',');
                string s = cells[c] ?? "";
                bool need = (c < ColumnQuoted.Length && ColumnQuoted[c])
                    || s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
                    || (s.Length > 0 && (s[0] == ' ' || s[s.Length - 1] == ' '));
                if (need)
                {
                    sb.Append('"');
                    sb.Append(s.Replace("\"", "\"\""));
                    sb.Append('"');
                }
                else
                {
                    sb.Append(s);
                }
            }
            return sb.ToString();
        }
    }
}
