using System;
using System.Collections.Generic;
using System.Text;

namespace CsvDiffMerge
{
    public enum LineKind
    {
        Equal,
        Modified,
        LeftOnly,
        RightOnly
    }

    /// <summary>画面の1行。左右それぞれの行番号（無い側は -1）を持つ。</summary>
    public sealed class DiffLine
    {
        public int L;
        public int R;
        public LineKind Kind;

        public DiffLine(int l, int r, LineKind kind)
        {
            L = l;
            R = r;
            Kind = kind;
        }

        public DiffLine Clone()
        {
            return new DiffLine(L, R, Kind);
        }
    }

    /// <summary>
    /// 行差分。比較対象の列だけで行を文字列化し、LCS（WinMergeと同じ考え方）で一致行を求める。
    /// 一致しなかった部分は、似ている行同士（比較列の半分以上が一致）を横に並べて「変更」扱いにする。
    /// </summary>
    public static class DiffEngine
    {
        private const long DpLimit = 4000000;      // LCSを表で解く上限（左行数×右行数）
        private const long PairDpLimit = 1000000;  // 似た行の対応付けを表で解く上限

        // Compute の実行中だけ使う（UIスレッドからしか呼ばない前提）
        private static Func<string, string> _normL;
        private static Func<string, string> _normR;
        private static int _thresholdPercent = 50;

        /// <summary>
        /// 突き合わせキーで行を対応付ける。左の並び順で並べ、キーが同じ右の行を横に置く。
        /// 右にしか無い行は、右の並び順で直前にある行の後ろに入れる。
        /// 返す DiffLine の R は右の並びと順序が合わないことがあるので、呼び出し側で右の行を並べ替えること。
        /// </summary>
        public static List<DiffLine> ComputeByKey(IList<CsvRow> left, IList<CsvRow> right, int[] lCols, int[] rCols,
            int[] lKeys, int[] rKeys, Func<string, string> normL, Func<string, string> normR)
        {
            _normL = normL;
            _normR = normR;
            Dictionary<string, Queue<int>> rightByKey = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (int j = 0; j < right.Count; j++)
            {
                string k = Key(right[j], rKeys, normR);
                Queue<int> q;
                if (!rightByKey.TryGetValue(k, out q))
                {
                    q = new Queue<int>();
                    rightByKey.Add(k, q);
                }
                q.Enqueue(j);
            }

            List<DiffLine> main = new List<DiffLine>();
            int[] lineOfRight = new int[right.Count];
            for (int j = 0; j < lineOfRight.Length; j++) lineOfRight[j] = -1;
            for (int i = 0; i < left.Count; i++)
            {
                Queue<int> q;
                if (rightByKey.TryGetValue(Key(left[i], lKeys, normL), out q) && q.Count > 0)
                {
                    int j = q.Dequeue();
                    lineOfRight[j] = main.Count;
                    bool same = Similarity(left[i], right[j], lCols, rCols) == lCols.Length;
                    main.Add(new DiffLine(i, j, same ? LineKind.Equal : LineKind.Modified));
                }
                else
                {
                    main.Add(new DiffLine(i, -1, LineKind.LeftOnly));
                }
            }

            // 右にしか無い行の挿入位置（-1 は先頭）
            Dictionary<int, List<int>> after = new Dictionary<int, List<int>>();
            int anchor = -1;
            for (int j = 0; j < right.Count; j++)
            {
                if (lineOfRight[j] >= 0)
                {
                    anchor = lineOfRight[j];
                    continue;
                }
                List<int> list;
                if (!after.TryGetValue(anchor, out list))
                {
                    list = new List<int>();
                    after.Add(anchor, list);
                }
                list.Add(j);
            }

            List<DiffLine> lines = new List<DiffLine>(main.Count + right.Count);
            AddRightOnly(after, -1, lines);
            for (int k = 0; k < main.Count; k++)
            {
                lines.Add(main[k]);
                AddRightOnly(after, k, lines);
            }
            return lines;
        }

        private static void AddRightOnly(Dictionary<int, List<int>> after, int anchor, List<DiffLine> lines)
        {
            List<int> list;
            if (!after.TryGetValue(anchor, out list)) return;
            foreach (int j in list) lines.Add(new DiffLine(-1, j, LineKind.RightOnly));
        }

        /// <param name="normL">左の値を比較用に正規化する関数（NULL表記の扱いなど）</param>
        /// <param name="normR">右の値を比較用に正規化する関数</param>
        /// <param name="thresholdPercent">突き合わせキーが無いとき、比較列の何％以上が一致すれば同じ行とみなすか</param>
        public static List<DiffLine> Compute(IList<CsvRow> left, IList<CsvRow> right, int[] lCols, int[] rCols,
            Func<string, string> normL, Func<string, string> normR, int thresholdPercent)
        {
            _normL = normL;
            _normR = normR;
            _thresholdPercent = Math.Max(0, Math.Min(101, thresholdPercent));
            Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.Ordinal);
            int[] a = new int[left.Count];
            int[] b = new int[right.Count];
            for (int i = 0; i < a.Length; i++) a[i] = IdOf(ids, Key(left[i], lCols, _normL));
            for (int j = 0; j < b.Length; j++) b[j] = IdOf(ids, Key(right[j], rCols, _normR));

            List<int[]> matches = new List<int[]>();
            Lcs(a, 0, a.Length, b, 0, b.Length, matches);

            List<DiffLine> lines = new List<DiffLine>(Math.Max(a.Length, b.Length));
            int pi = 0, pj = 0;
            foreach (int[] m in matches)
            {
                AddGap(left, right, lCols, rCols, pi, m[0], pj, m[1], lines);
                lines.Add(new DiffLine(m[0], m[1], LineKind.Equal));
                pi = m[0] + 1;
                pj = m[1] + 1;
            }
            AddGap(left, right, lCols, rCols, pi, a.Length, pj, b.Length, lines);
            return lines;
        }

        private static string Key(CsvRow row, int[] cols, Func<string, string> norm)
        {
            StringBuilder sb = new StringBuilder();
            for (int k = 0; k < cols.Length; k++)
            {
                if (k > 0) sb.Append('\u001F');
                sb.Append(norm(row.Get(cols[k])));
            }
            return sb.ToString();
        }

        private static int IdOf(Dictionary<string, int> ids, string key)
        {
            int id;
            if (!ids.TryGetValue(key, out id))
            {
                id = ids.Count;
                ids.Add(key, id);
            }
            return id;
        }

        // ------------------------------------------------------------ LCS

        private static void Lcs(int[] a, int alo, int ahi, int[] b, int blo, int bhi, List<int[]> outList)
        {
            // 先頭の一致
            while (alo < ahi && blo < bhi && a[alo] == b[blo])
            {
                outList.Add(new[] { alo, blo });
                alo++;
                blo++;
            }
            // 末尾の一致（後で追加する）
            int s = 0;
            while (ahi - s > alo && bhi - s > blo && a[ahi - 1 - s] == b[bhi - 1 - s]) s++;
            int ah = ahi - s;
            int bh = bhi - s;

            if (alo < ah && blo < bh)
            {
                long size = (long)(ah - alo) * (bh - blo);
                if (size <= DpLimit)
                {
                    DpLcs(a, alo, ah, b, blo, bh, outList);
                }
                else
                {
                    // 大きい範囲は「両側で1回しか出てこない行」を目印に分割する（patience diff）
                    List<int[]> anchors = UniqueAnchors(a, alo, ah, b, blo, bh);
                    if (anchors.Count > 0)
                    {
                        int pa = alo, pb = blo;
                        foreach (int[] an in anchors)
                        {
                            Lcs(a, pa, an[0], b, pb, an[1], outList);
                            outList.Add(an);
                            pa = an[0] + 1;
                            pb = an[1] + 1;
                        }
                        Lcs(a, pa, ah, b, pb, bh, outList);
                    }
                }
            }

            for (int k = 0; k < s; k++) outList.Add(new[] { ah + k, bh + k });
        }

        private static void DpLcs(int[] a, int alo, int ahi, int[] b, int blo, int bhi, List<int[]> outList)
        {
            int n = ahi - alo;
            int m = bhi - blo;
            int w = m + 1;
            int[] t = new int[(n + 1) * w];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                {
                    if (a[alo + i] == b[blo + j]) t[i * w + j] = t[(i + 1) * w + j + 1] + 1;
                    else
                    {
                        int down = t[(i + 1) * w + j];
                        int right = t[i * w + j + 1];
                        t[i * w + j] = down >= right ? down : right;
                    }
                }
            }
            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (a[alo + x] == b[blo + y])
                {
                    outList.Add(new[] { alo + x, blo + y });
                    x++;
                    y++;
                }
                else if (t[(x + 1) * w + y] >= t[x * w + y + 1]) x++;
                else y++;
            }
        }

        private static List<int[]> UniqueAnchors(int[] a, int alo, int ahi, int[] b, int blo, int bhi)
        {
            Dictionary<int, int> countA = new Dictionary<int, int>();
            Dictionary<int, int> posA = new Dictionary<int, int>();
            for (int i = alo; i < ahi; i++)
            {
                int c;
                countA.TryGetValue(a[i], out c);
                countA[a[i]] = c + 1;
                posA[a[i]] = i;
            }
            Dictionary<int, int> countB = new Dictionary<int, int>();
            Dictionary<int, int> posB = new Dictionary<int, int>();
            for (int j = blo; j < bhi; j++)
            {
                int c;
                countB.TryGetValue(b[j], out c);
                countB[b[j]] = c + 1;
                posB[b[j]] = j;
            }

            // 左の順に並んだ (左位置, 右位置)
            List<int[]> pairs = new List<int[]>();
            for (int i = alo; i < ahi; i++)
            {
                int ca, cb;
                if (countA.TryGetValue(a[i], out ca) && ca == 1 && countB.TryGetValue(a[i], out cb) && cb == 1)
                    pairs.Add(new[] { i, posB[a[i]] });
            }
            if (pairs.Count == 0) return pairs;

            // 右位置の最長増加部分列
            int[] tails = new int[pairs.Count];
            int[] prev = new int[pairs.Count];
            int len = 0;
            for (int k = 0; k < pairs.Count; k++)
            {
                int v = pairs[k][1];
                int lo = 0, hi = len;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (pairs[tails[mid]][1] < v) lo = mid + 1;
                    else hi = mid;
                }
                prev[k] = lo > 0 ? tails[lo - 1] : -1;
                tails[lo] = k;
                if (lo == len) len++;
            }
            List<int[]> result = new List<int[]>(len);
            for (int k = tails[len - 1]; k >= 0; k = prev[k]) result.Add(pairs[k]);
            result.Reverse();
            return result;
        }

        // ------------------------------------------------------------ 不一致部分の対応付け

        private static void AddGap(IList<CsvRow> left, IList<CsvRow> right, int[] lCols, int[] rCols,
            int i0, int i1, int j0, int j1, List<DiffLine> lines)
        {
            int n = i1 - i0;
            int m = j1 - j0;
            if (n <= 0 && m <= 0) return;
            if (m <= 0)
            {
                for (int i = i0; i < i1; i++) lines.Add(new DiffLine(i, -1, LineKind.LeftOnly));
                return;
            }
            if (n <= 0)
            {
                for (int j = j0; j < j1; j++) lines.Add(new DiffLine(-1, j, LineKind.RightOnly));
                return;
            }

            if (_thresholdPercent > 100)
            {
                // 完全一致のみモード：違う行は横に並べず、左のみ・右のみとして出す
                for (int i = i0; i < i1; i++) lines.Add(new DiffLine(i, -1, LineKind.LeftOnly));
                for (int j = j0; j < j1; j++) lines.Add(new DiffLine(-1, j, LineKind.RightOnly));
                return;
            }
            if (_thresholdPercent == 0)
            {
                // テキスト比較：違う部分は上から順に横に並べる（WinMergeと同じ見え方）
                int k = 0;
                for (; k < Math.Min(n, m); k++) lines.Add(new DiffLine(i0 + k, j0 + k, LineKind.Modified));
                for (int i = i0 + k; i < i1; i++) lines.Add(new DiffLine(i, -1, LineKind.LeftOnly));
                for (int j = j0 + k; j < j1; j++) lines.Add(new DiffLine(-1, j, LineKind.RightOnly));
                return;
            }

            int cc = lCols.Length;
            int threshold = Math.Max(1, (cc * _thresholdPercent + 99) / 100);

            if ((long)n * m > PairDpLimit)
            {
                // 大きすぎる場合は順番に並べるだけ
                int k = 0;
                for (; k < Math.Min(n, m); k++)
                {
                    if (Similarity(left[i0 + k], right[j0 + k], lCols, rCols) >= threshold)
                        lines.Add(new DiffLine(i0 + k, j0 + k, LineKind.Modified));
                    else
                    {
                        lines.Add(new DiffLine(i0 + k, -1, LineKind.LeftOnly));
                        lines.Add(new DiffLine(-1, j0 + k, LineKind.RightOnly));
                    }
                }
                for (int i = i0 + k; i < i1; i++) lines.Add(new DiffLine(i, -1, LineKind.LeftOnly));
                for (int j = j0 + k; j < j1; j++) lines.Add(new DiffLine(-1, j, LineKind.RightOnly));
                return;
            }

            // 一致セル数の合計が最大になるよう、順序を保って対応付ける
            int w = m + 1;
            int[] t = new int[(n + 1) * w];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                {
                    int best = Math.Max(t[(i + 1) * w + j], t[i * w + j + 1]);
                    int sim = Similarity(left[i0 + i], right[j0 + j], lCols, rCols);
                    if (sim >= threshold) best = Math.Max(best, sim + t[(i + 1) * w + j + 1]);
                    t[i * w + j] = best;
                }
            }

            int x = 0, y = 0;
            while (x < n || y < m)
            {
                if (x >= n)
                {
                    lines.Add(new DiffLine(-1, j0 + y, LineKind.RightOnly));
                    y++;
                    continue;
                }
                if (y >= m)
                {
                    lines.Add(new DiffLine(i0 + x, -1, LineKind.LeftOnly));
                    x++;
                    continue;
                }
                int s = Similarity(left[i0 + x], right[j0 + y], lCols, rCols);
                if (s >= threshold && t[x * w + y] == s + t[(x + 1) * w + y + 1])
                {
                    lines.Add(new DiffLine(i0 + x, j0 + y, LineKind.Modified));
                    x++;
                    y++;
                }
                else if (t[(x + 1) * w + y] >= t[x * w + y + 1])
                {
                    lines.Add(new DiffLine(i0 + x, -1, LineKind.LeftOnly));
                    x++;
                }
                else
                {
                    lines.Add(new DiffLine(-1, j0 + y, LineKind.RightOnly));
                    y++;
                }
            }
        }

        private static int Similarity(CsvRow l, CsvRow r, int[] lCols, int[] rCols)
        {
            int s = 0;
            for (int k = 0; k < lCols.Length; k++)
                if (string.Equals(_normL(l.Get(lCols[k])), _normR(r.Get(rCols[k])), StringComparison.Ordinal)) s++;
            return s;
        }
    }
}
