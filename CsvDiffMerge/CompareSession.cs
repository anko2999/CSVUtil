using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CsvDiffMerge
{
    /// <summary>画面の1列。左右それぞれの列番号（無い側は -1）を持つ。列名で左右を対応付ける。</summary>
    public sealed class ColumnInfo
    {
        public string Name;
        public int L = -1;
        public int R = -1;
        public bool Excluded;

        /// <summary>比較対象の列か（除外されておらず、左右両方にある）。</summary>
        public bool Compared
        {
            get { return !Excluded && L >= 0 && R >= 0; }
        }

        public string DisplayName
        {
            get { return string.IsNullOrEmpty(Name) ? "(列名なし)" : Name; }
        }
    }

    public sealed class SortKey
    {
        public int Column;
        public bool Descending;

        public SortKey(int column, bool descending)
        {
            Column = column;
            Descending = descending;
        }
    }

    /// <summary>左右のCSVと差分結果、マージ操作、元に戻す履歴をまとめて持つ。</summary>
    public sealed class CompareSession
    {
        public readonly CsvDocument Left;
        public readonly CsvDocument Right;
        public readonly List<ColumnInfo> Columns = new List<ColumnInfo>();
        public readonly List<SortKey> SortKeys = new List<SortKey>();
        public List<DiffLine> Lines = new List<DiffLine>();

        /// <summary>左のCSVでNULLを表す文字列（例: &lt;&lt;NULL&gt;&gt;）。空ならNULL表記なし。</summary>
        public string LeftNull = "";
        /// <summary>右のCSVでNULLを表す文字列。</summary>
        public string RightNull = "";
        /// <summary>true なら空文字とNULLを一致とみなす。</summary>
        public bool EmptyEqualsNull;
        /// <summary>true なら値の先頭末尾のダブルクォーテーションを無視して比較する。</summary>
        public bool IgnoreQuotes;
        /// <summary>突き合わせキーが無いとき、比較列の何％以上一致すれば同じ行とみなすか。</summary>
        public int MatchThreshold = 50;
        /// <summary>true なら完全一致する行だけを同じ行とみなし、それ以外はすべて左のみ・右のみにする。</summary>
        public bool StrictMatch;

        private const string NullMark = "\u0000NULL";

        private readonly List<Snapshot> _undo = new List<Snapshot>();
        private int _insertCounter;
        private const int UndoLimit = 50;

        public CompareSession(CsvDocument left, CsvDocument right)
        {
            Left = left;
            Right = right;
            BuildColumns();
        }

        /// <summary>設定ファイルで使うテーブル名（左のファイル名）。</summary>
        public string TableName
        {
            get { return Left.FileName; }
        }

        public bool Dirty
        {
            get { return Left.Dirty || Right.Dirty; }
        }

        private void BuildColumns()
        {
            Dictionary<string, Queue<int>> rightPos = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (int j = 0; j < Right.Header.Count; j++)
            {
                string key = Right.Header[j].Trim();
                Queue<int> q;
                if (!rightPos.TryGetValue(key, out q))
                {
                    q = new Queue<int>();
                    rightPos.Add(key, q);
                }
                q.Enqueue(j);
            }

            bool[] usedR = new bool[Right.Header.Count];
            for (int i = 0; i < Left.Header.Count; i++)
            {
                ColumnInfo ci = new ColumnInfo();
                ci.Name = Left.Header[i].Trim();
                ci.L = i;
                Queue<int> q;
                if (rightPos.TryGetValue(ci.Name, out q) && q.Count > 0)
                {
                    ci.R = q.Dequeue();
                    usedR[ci.R] = true;
                }
                Columns.Add(ci);
            }
            for (int j = 0; j < Right.Header.Count; j++)
            {
                if (usedR[j]) continue;
                ColumnInfo ci = new ColumnInfo();
                ci.Name = Right.Header[j].Trim();
                ci.R = j;
                Columns.Add(ci);
            }
        }

        public int FindColumn(string name)
        {
            for (int i = 0; i < Columns.Count; i++)
                if (string.Equals(Columns[i].Name, name, StringComparison.Ordinal)) return i;
            return -1;
        }

        public void ApplyExcludes(ICollection<string> names)
        {
            foreach (ColumnInfo c in Columns) c.Excluded = names.Contains(c.Name);
        }

        // ------------------------------------------------------------ NULLの扱い

        /// <summary>値がNULL表記そのものか。</summary>
        public bool IsNullToken(string v, bool left)
        {
            string tok = left ? LeftNull : RightNull;
            return !string.IsNullOrEmpty(tok) && string.Equals(v, tok, StringComparison.Ordinal);
        }

        /// <summary>比較用に正規化した値。NULL（と、設定によっては空文字）は共通の印になる。</summary>
        public string Canon(string v, bool left)
        {
            if (IsNullToken(v, left)) return NullMark;
            if (IgnoreQuotes && v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"')
            {
                v = v.Substring(1, v.Length - 2);
                if (IsNullToken(v, left)) return NullMark;
            }
            if (EmptyEqualsNull && v.Length == 0) return NullMark;
            return v;
        }

        private string CanonL(string v) { return Canon(v, true); }
        private string CanonR(string v) { return Canon(v, false); }

        /// <summary>コピー時の値変換。コピー元のNULL表記はコピー先のNULL表記に置き換える。</summary>
        private string ConvertForCopy(string v, bool toRight)
        {
            if (IsNullToken(v, toRight)) return toRight ? (RightNull ?? "") : (LeftNull ?? "");
            return v;
        }

        public void SetSortKeys(IEnumerable<SortKey> keys)
        {
            SortKeys.Clear();
            SortKeys.AddRange(keys);
        }

        /// <summary>ヘッダクリック時のソート指定。add=true（Shift）なら複数列ソートに追加する。</summary>
        public void ToggleSort(int column, bool add)
        {
            int existing = SortKeys.FindIndex(k => k.Column == column);
            if (!add)
            {
                if (SortKeys.Count == 1 && existing == 0)
                {
                    SortKeys[0].Descending = !SortKeys[0].Descending;
                }
                else
                {
                    SortKeys.Clear();
                    SortKeys.Add(new SortKey(column, false));
                }
            }
            else
            {
                if (existing >= 0) SortKeys[existing].Descending = !SortKeys[existing].Descending;
                else SortKeys.Add(new SortKey(column, false));
            }
        }

        // ------------------------------------------------------------ 比較

        /// <summary>
        /// 現在のソート指定（ORDER BY）で左右を並べ替え、差分を取り直す。
        /// ORDER BY がある：その列の値が同じ行を同じ行とみなす（内容が違えば「変更」）。
        /// ORDER BY が無い：行差分（LCS）＋ 比較列の一致割合が MatchThreshold％以上の行を同じ行とみなす。
        /// </summary>
        public void Recompute()
        {
            SortRows(Left, true);
            SortRows(Right, false);
            List<int> lc = new List<int>();
            List<int> rc = new List<int>();
            foreach (ColumnInfo c in Columns)
            {
                if (!c.Compared) continue;
                lc.Add(c.L);
                rc.Add(c.R);
            }
            // ORDER BY（ソートキー）の列の値が同じ行を、同じ行として横に並べる
            List<int> lk = new List<int>();
            List<int> rk = new List<int>();
            foreach (SortKey k in SortKeys)
            {
                ColumnInfo c = Columns[k.Column];
                if (c.L < 0 || c.R < 0) continue;
                lk.Add(c.L);
                rk.Add(c.R);
            }
            if (lk.Count > 0 && !StrictMatch)
            {
                Lines = DiffEngine.ComputeByKey(Left.Rows, Right.Rows, lc.ToArray(), rc.ToArray(),
                    lk.ToArray(), rk.ToArray(), CanonL, CanonR);
                // 右の行を画面の並びに合わせて並べ替える（保存は元の順序なので影響しない）
                List<CsvRow> newRight = new List<CsvRow>(Right.Rows.Count);
                foreach (DiffLine line in Lines)
                {
                    if (line.R < 0) continue;
                    newRight.Add(Right.Rows[line.R]);
                    line.R = newRight.Count - 1;
                }
                Right.Rows = newRight;
            }
            else
            {
                Lines = DiffEngine.Compute(Left.Rows, Right.Rows, lc.ToArray(), rc.ToArray(), CanonL, CanonR,
                    StrictMatch ? 101 : (Left.TextMode ? 0 : MatchThreshold));
            }
        }

        private void SortRows(CsvDocument doc, bool left)
        {
            int[] idx = new int[SortKeys.Count];
            bool[] desc = new bool[SortKeys.Count];
            for (int k = 0; k < SortKeys.Count; k++)
            {
                ColumnInfo c = Columns[SortKeys[k].Column];
                idx[k] = left ? c.L : c.R;
                desc[k] = SortKeys[k].Descending;
            }
            Func<string, string> norm = left ? (Func<string, string>)CanonL : CanonR;
            doc.Rows = doc.Rows.OrderBy(r => r, new RowComparer(idx, desc, norm)).ToList();
        }

        private sealed class RowComparer : IComparer<CsvRow>
        {
            private readonly int[] _idx;
            private readonly bool[] _desc;
            private readonly Func<string, string> _norm;

            public RowComparer(int[] idx, bool[] desc, Func<string, string> norm)
            {
                _idx = idx;
                _desc = desc;
                _norm = norm;
            }

            private string Value(CsvRow row, int index)
            {
                string v = _norm(row.Get(index));
                return v == NullMark ? "" : v;   // NULLは空欄と同じ位置に並べる
            }

            public int Compare(CsvRow x, CsvRow y)
            {
                for (int k = 0; k < _idx.Length; k++)
                {
                    int c = CompareValues(Value(x, _idx[k]), Value(y, _idx[k]));
                    if (c != 0) return _desc[k] ? -c : c;
                }
                return x.Seq.CompareTo(y.Seq);
            }
        }

        /// <summary>空欄 &lt; 数値（数値として比較） &lt; 文字列（文字コード順）。</summary>
        public static int CompareValues(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return a.Length.CompareTo(b.Length);
            decimal da, db;
            bool na = decimal.TryParse(a, NumberStyles.Number, CultureInfo.InvariantCulture, out da);
            bool nb = decimal.TryParse(b, NumberStyles.Number, CultureInfo.InvariantCulture, out db);
            if (na && nb) return da.CompareTo(db);
            if (na != nb) return na ? -1 : 1;
            return string.CompareOrdinal(a, b);
        }

        public string GetCell(DiffLine line, ColumnInfo c, bool left)
        {
            int r = left ? line.L : line.R;
            int i = left ? c.L : c.R;
            if (r < 0 || i < 0) return "";
            return (left ? Left : Right).Rows[r].Get(i);
        }

        /// <summary>左右両方に値があり、内容が違うセルか（除外列も判定する）。</summary>
        public bool CellDiffers(DiffLine line, ColumnInfo c)
        {
            if (line.L < 0 || line.R < 0 || c.L < 0 || c.R < 0) return false;
            return !string.Equals(Canon(Left.Rows[line.L].Get(c.L), true), Canon(Right.Rows[line.R].Get(c.R), false),
                StringComparison.Ordinal);
        }

        private void UpdateKind(DiffLine line)
        {
            if (line.L < 0 || line.R < 0) return;
            bool same = true;
            foreach (ColumnInfo c in Columns)
            {
                if (c.Compared && CellDiffers(line, c))
                {
                    same = false;
                    break;
                }
            }
            line.Kind = same ? LineKind.Equal : LineKind.Modified;
        }

        public void CountDiffs(out int modified, out int leftOnly, out int rightOnly)
        {
            modified = leftOnly = rightOnly = 0;
            foreach (DiffLine l in Lines)
            {
                if (l.Kind == LineKind.Modified) modified++;
                else if (l.Kind == LineKind.LeftOnly) leftOnly++;
                else if (l.Kind == LineKind.RightOnly) rightOnly++;
            }
        }

        // ------------------------------------------------------------ マージ・編集

        /// <summary>
        /// 指定した画面行を反対側へコピーする。toRight=true で 左→右。
        /// 両側にある行：左右両方にある列をすべてコピー（除外列もコピーする）。NULL表記はコピー先の表記に変換。
        /// コピー元にだけある行：コピー先に挿入。コピー先にだけある行：コピー先から削除。
        /// </summary>
        public bool CopyLines(IEnumerable<int> lineIndexes, bool toRight)
        {
            List<int> targets = lineIndexes.Distinct().Where(i => i >= 0 && i < Lines.Count)
                .OrderByDescending(i => i).ToList();
            if (targets.Count == 0) return false;

            PushUndo();
            CsvDocument src = toRight ? Left : Right;
            CsvDocument dst = toRight ? Right : Left;
            bool changed = false;

            foreach (int li in targets)
            {
                DiffLine line = Lines[li];
                int s = toRight ? line.L : line.R;
                int d = toRight ? line.R : line.L;

                if (s >= 0 && d >= 0)
                {
                    CsvRow sr = src.Rows[s];
                    CsvRow dr = dst.Rows[d];
                    string[] cells = (string[])dr.Cells.Clone();
                    bool any = false;
                    foreach (ColumnInfo c in Columns)
                    {
                        int si = toRight ? c.L : c.R;
                        int di = toRight ? c.R : c.L;
                        if (si < 0 || di < 0) continue;
                        string v = ConvertForCopy(sr.Get(si), toRight);
                        if (di >= cells.Length) Array.Resize(ref cells, di + 1);
                        if (!string.Equals(cells[di] ?? "", v, StringComparison.Ordinal))
                        {
                            cells[di] = v;
                            any = true;
                        }
                    }
                    if (any)
                    {
                        dst.Rows[d] = dr.WithCells(cells);
                        dst.Dirty = true;
                        changed = true;
                    }
                    UpdateKind(line);
                }
                else if (s >= 0)
                {
                    CsvRow sr = src.Rows[s];
                    string[] cells = new string[dst.Header.Count];
                    for (int k = 0; k < cells.Length; k++) cells[k] = "";
                    foreach (ColumnInfo c in Columns)
                    {
                        int si = toRight ? c.L : c.R;
                        int di = toRight ? c.R : c.L;
                        if (si >= 0 && di >= 0) cells[di] = ConvertForCopy(sr.Get(si), toRight);
                    }
                    int pos = InsertPosition(li, toRight);
                    double baseSeq = pos > 0 ? dst.Rows[pos - 1].Seq : -1;
                    _insertCounter++;
                    double seq = baseSeq + _insertCounter * 1e-7;
                    dst.Rows.Insert(pos, new CsvRow(cells, null, seq, true));
                    foreach (DiffLine other in Lines)
                    {
                        if (toRight) { if (other.R >= pos) other.R++; }
                        else { if (other.L >= pos) other.L++; }
                    }
                    if (toRight) line.R = pos;
                    else line.L = pos;
                    UpdateKind(line);
                    dst.Dirty = true;
                    changed = true;
                }
                else if (d >= 0)
                {
                    dst.Rows.RemoveAt(d);
                    Lines.RemoveAt(li);
                    foreach (DiffLine other in Lines)
                    {
                        if (toRight) { if (other.R > d) other.R--; }
                        else { if (other.L > d) other.L--; }
                    }
                    dst.Dirty = true;
                    changed = true;
                }
            }

            if (!changed) _undo.RemoveAt(_undo.Count - 1);
            return changed;
        }

        private int InsertPosition(int lineIndex, bool toRight)
        {
            for (int k = lineIndex - 1; k >= 0; k--)
            {
                int r = toRight ? Lines[k].R : Lines[k].L;
                if (r >= 0) return r + 1;
            }
            return 0;
        }

        public bool EditCell(int lineIndex, bool left, int column, string value)
        {
            DiffLine line = Lines[lineIndex];
            ColumnInfo c = Columns[column];
            int r = left ? line.L : line.R;
            int i = left ? c.L : c.R;
            if (r < 0 || i < 0) return false;
            CsvDocument doc = left ? Left : Right;
            if (string.Equals(doc.Rows[r].Get(i), value, StringComparison.Ordinal)) return false;
            PushUndo();
            doc.Rows[r] = doc.Rows[r].WithCell(i, value);
            doc.Dirty = true;
            UpdateKind(line);
            return true;
        }

        /// <summary>
        /// 貼り付け。startLine 行目・startCol 列目から data を書き込む（1回の「元に戻す」で戻せる）。
        /// 行が無い側（グレーの空行）には、先頭列から貼り付けたときだけ新しい行として追加する。
        /// </summary>
        public bool PasteRows(int startLine, int startCol, bool left, List<string[]> data)
        {
            if (data.Count == 0 || startLine < 0) return false;
            PushUndo();
            CsvDocument doc = left ? Left : Right;
            bool changed = false;
            for (int i = 0; i < data.Count && startLine + i < Lines.Count; i++)
            {
                DiffLine line = Lines[startLine + i];
                string[] values = data[i];
                int r = left ? line.L : line.R;
                if (r < 0)
                {
                    if (startCol != 0) continue;
                    string[] cells = new string[doc.Header.Count];
                    for (int k = 0; k < cells.Length; k++) cells[k] = "";
                    for (int k = 0; k < values.Length && k < Columns.Count; k++)
                    {
                        int ci = left ? Columns[k].L : Columns[k].R;
                        if (ci >= 0) cells[ci] = values[k];
                    }
                    InsertRow(startLine + i, left, cells);
                    changed = true;
                    continue;
                }
                CsvRow row = doc.Rows[r];
                string[] newCells = (string[])row.Cells.Clone();
                bool any = false;
                for (int k = 0; k < values.Length && startCol + k < Columns.Count; k++)
                {
                    int ci = left ? Columns[startCol + k].L : Columns[startCol + k].R;
                    if (ci < 0) continue;
                    if (ci >= newCells.Length) Array.Resize(ref newCells, ci + 1);
                    if (string.Equals(newCells[ci] ?? "", values[k], StringComparison.Ordinal)) continue;
                    newCells[ci] = values[k];
                    any = true;
                }
                if (any)
                {
                    doc.Rows[r] = row.WithCells(newCells);
                    doc.Dirty = true;
                    UpdateKind(line);
                    changed = true;
                }
            }
            if (!changed) _undo.RemoveAt(_undo.Count - 1);
            return changed;
        }

        /// <summary>
        /// 挿入貼り付け。beforeLine 行目の上に、data を新しい行として片側に追加する（反対側は空行）。
        /// </summary>
        public bool InsertPasteRows(int beforeLine, bool left, List<string[]> data)
        {
            if (data.Count == 0) return false;
            if (beforeLine < 0) beforeLine = 0;
            if (beforeLine > Lines.Count) beforeLine = Lines.Count;
            PushUndo();
            CsvDocument doc = left ? Left : Right;
            for (int i = 0; i < data.Count; i++)
            {
                string[] cells = new string[doc.Header.Count];
                for (int k = 0; k < cells.Length; k++) cells[k] = "";
                for (int k = 0; k < data[i].Length && k < Columns.Count; k++)
                {
                    int ci = left ? Columns[k].L : Columns[k].R;
                    if (ci >= 0) cells[ci] = data[i][k];
                }
                int li = beforeLine + i;
                DiffLine line = new DiffLine(-1, -1, left ? LineKind.LeftOnly : LineKind.RightOnly);
                Lines.Insert(li, line);
                InsertRow(li, left, cells);
                line.Kind = left ? LineKind.LeftOnly : LineKind.RightOnly;
            }
            return true;
        }

        /// <summary>複数セルに値を書き込む（カット・まとめて入力用）。cells は (画面行, 列) の組。</summary>
        public bool SetCells(IEnumerable<int[]> cells, bool left, string value)
        {
            PushUndo();
            CsvDocument doc = left ? Left : Right;
            bool changed = false;
            foreach (int[] lc in cells)
            {
                if (lc[0] < 0 || lc[0] >= Lines.Count || lc[1] < 0 || lc[1] >= Columns.Count) continue;
                DiffLine line = Lines[lc[0]];
                int r = left ? line.L : line.R;
                int ci = left ? Columns[lc[1]].L : Columns[lc[1]].R;
                if (r < 0 || ci < 0) continue;
                if (string.Equals(doc.Rows[r].Get(ci), value, StringComparison.Ordinal)) continue;
                doc.Rows[r] = doc.Rows[r].WithCell(ci, value);
                doc.Dirty = true;
                UpdateKind(line);
                changed = true;
            }
            if (!changed) _undo.RemoveAt(_undo.Count - 1);
            return changed;
        }

        /// <summary>指定した画面行の、片側の行を削除する。</summary>
        public bool DeleteRows(IEnumerable<int> lineIndexes, bool left)
        {
            List<int> targets = lineIndexes.Distinct().Where(i => i >= 0 && i < Lines.Count)
                .OrderByDescending(i => i).ToList();
            PushUndo();
            CsvDocument doc = left ? Left : Right;
            bool changed = false;
            foreach (int li in targets)
            {
                DiffLine line = Lines[li];
                int r = left ? line.L : line.R;
                if (r < 0) continue;
                doc.Rows.RemoveAt(r);
                foreach (DiffLine other in Lines)
                {
                    if (left) { if (other.L > r) other.L--; }
                    else { if (other.R > r) other.R--; }
                }
                if (left) line.L = -1;
                else line.R = -1;
                if (line.L < 0 && line.R < 0) Lines.RemoveAt(li);
                else line.Kind = line.L >= 0 ? LineKind.LeftOnly : LineKind.RightOnly;
                doc.Dirty = true;
                changed = true;
            }
            if (!changed) _undo.RemoveAt(_undo.Count - 1);
            return changed;
        }

        private void InsertRow(int lineIndex, bool left, string[] cells)
        {
            CsvDocument doc = left ? Left : Right;
            DiffLine line = Lines[lineIndex];
            int pos = InsertPosition(lineIndex, !left);
            double baseSeq = pos > 0 ? doc.Rows[pos - 1].Seq : -1;
            _insertCounter++;
            doc.Rows.Insert(pos, new CsvRow(cells, null, baseSeq + _insertCounter * 1e-7, true));
            foreach (DiffLine other in Lines)
            {
                if (left) { if (other.L >= pos) other.L++; }
                else { if (other.R >= pos) other.R++; }
            }
            if (left) line.L = pos;
            else line.R = pos;
            UpdateKind(line);
            doc.Dirty = true;
        }

        // ------------------------------------------------------------ 元に戻す

        private sealed class Snapshot
        {
            public List<CsvRow> LeftRows;
            public List<CsvRow> RightRows;
            public List<DiffLine> Lines;
            public List<SortKey> Sort;
            public bool LeftDirty;
            public bool RightDirty;
        }

        private void PushUndo()
        {
            Snapshot s = new Snapshot();
            s.LeftRows = new List<CsvRow>(Left.Rows);
            s.RightRows = new List<CsvRow>(Right.Rows);
            s.Lines = Lines.Select(x => x.Clone()).ToList();
            s.Sort = SortKeys.Select(k => new SortKey(k.Column, k.Descending)).ToList();
            s.LeftDirty = Left.Dirty;
            s.RightDirty = Right.Dirty;
            _undo.Add(s);
            if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
        }

        public bool CanUndo
        {
            get { return _undo.Count > 0; }
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            Snapshot s = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            Left.Rows = s.LeftRows;
            Right.Rows = s.RightRows;
            Lines = s.Lines;
            SetSortKeys(s.Sort);
            Left.Dirty = s.LeftDirty;
            Right.Dirty = s.RightDirty;
            return true;
        }

        /// <summary>保存後は「未保存」フラグが履歴で戻らないよう、履歴の Dirty も更新する。</summary>
        public void MarkSaved(bool left)
        {
            foreach (Snapshot s in _undo)
            {
                if (left) s.LeftDirty = true;
                else s.RightDirty = true;
            }
        }
    }
}
