using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace CsvDiffMerge
{
    /// <summary>
    /// 設定ファイル（exe と同じフォルダの CsvDiffMerge.settings.txt）。タブ区切りのテキストで手でも編集できる。
    ///   exclude  テーブル名(ファイル名) 列名 列名 ...   … 比較しない列。テーブル名 * は全テーブル共通
    ///   sort     テーブル名 列名[:desc] ...              … ソートキー
    ///   null     フォルダ  NULL表記                      … そのフォルダ（＝工場）のCSVでNULLを表す文字列
    ///   option   名前 値                                 … EmptyEqualsNull / IgnoreQuotes (1 or 0)
    /// exe のフォルダに書けない場合は %APPDATA%\CsvDiffMerge に保存する。
    /// </summary>
    public sealed class AppSettings
    {
        public const string CommonKey = "*";
        private const string FileName = "CsvDiffMerge.settings.txt";

        private readonly Dictionary<string, List<string>> _excludes =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _sorts =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _strict = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _nulls =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool EmptyEqualsNull;
        public bool IgnoreQuotes;
        public int MatchThreshold = 50;

        /// <summary>最近使ったフォルダ（新しい順）。</summary>
        public readonly List<string> RecentLeft = new List<string>();
        public readonly List<string> RecentRight = new List<string>();
        private const int RecentMax = 15;

        private string _path;

        public string FilePath
        {
            get { return _path; }
        }

        private static string AltPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "CsvDiffMerge", FileName);
            }
        }

        public static AppSettings Load()
        {
            AppSettings s = new AppSettings();
            s._path = Path.Combine(Application.StartupPath, FileName);
            string read = null;
            if (File.Exists(s._path)) read = s._path;
            else if (File.Exists(AltPath))
            {
                read = AltPath;
                s._path = AltPath;
            }
            if (read == null) return s;

            foreach (string line in File.ReadAllLines(read, Encoding.UTF8))
            {
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] f = line.Split('\t');
                if (f.Length < 2) continue;
                string kind = f[0].Trim().ToLowerInvariant();
                if (kind == "exclude") s._excludes[f[1]] = f.Skip(2).Where(x => x.Length > 0).ToList();
                else if (kind == "sort") s._sorts[f[1]] = f.Skip(2).Where(x => x.Length > 0).ToList();
                else if (kind == "null" && f.Length >= 3) s._nulls[NormalizeFolder(f[1])] = f[2];
                else if (kind == "strict") s._strict.Add(f[1]);
                else if (kind == "recentleft") s.RecentLeft.Add(f[1]);
                else if (kind == "recentright") s.RecentRight.Add(f[1]);
                else if (kind == "option" && f.Length >= 3)
                {
                    bool on = f[2].Trim() == "1";
                    if (f[1] == "EmptyEqualsNull") s.EmptyEqualsNull = on;
                    else if (f[1] == "IgnoreQuotes") s.IgnoreQuotes = on;
                    else if (f[1] == "MatchThreshold")
                    {
                        int v;
                        if (int.TryParse(f[2].Trim(), out v)) s.MatchThreshold = Math.Max(1, Math.Min(100, v));
                    }
                }
            }
            return s;
        }

        public void Save()
        {
            List<string> lines = new List<string>();
            lines.Add("# CsvDiffMerge 設定ファイル（タブ区切り）");
            lines.Add("# exclude\tテーブル名(ファイル名、*は全テーブル共通)\t比較しない列名...");
            lines.Add("# sort\tテーブル名\t列名[:desc]...");
            lines.Add("# null\tフォルダ(工場)\tNULL表記");
            lines.Add("# option\tEmptyEqualsNull|IgnoreQuotes\t1|0、MatchThreshold\t1〜100（ソート未指定時に同じ行とみなす一致割合％）");
            lines.Add("# strict\tテーブル名 … 完全一致する行だけを同じ行とみなす（違う行は左のみ・右のみ）");
            lines.Add("# recentleft / recentright\tフォルダ … 最近使ったフォルダ");
            lines.Add("option\tEmptyEqualsNull\t" + (EmptyEqualsNull ? "1" : "0"));
            lines.Add("option\tIgnoreQuotes\t" + (IgnoreQuotes ? "1" : "0"));
            lines.Add("option\tMatchThreshold\t" + MatchThreshold);
            foreach (KeyValuePair<string, List<string>> kv in _excludes.OrderBy(k => k.Key == CommonKey ? "" : k.Key))
                if (kv.Value.Count > 0) lines.Add("exclude\t" + kv.Key + "\t" + string.Join("\t", kv.Value));
            foreach (KeyValuePair<string, List<string>> kv in _sorts.OrderBy(k => k.Key))
                if (kv.Value.Count > 0) lines.Add("sort\t" + kv.Key + "\t" + string.Join("\t", kv.Value));
            foreach (string t in _strict.OrderBy(k => k)) lines.Add("strict\t" + t);
            foreach (KeyValuePair<string, string> kv in _nulls.OrderBy(k => k.Key))
                if (kv.Value.Length > 0) lines.Add("null\t" + kv.Key + "\t" + kv.Value);

            foreach (string d in RecentLeft) lines.Add("recentleft\t" + d);
            foreach (string d in RecentRight) lines.Add("recentright\t" + d);

            try
            {
                File.WriteAllLines(_path, lines, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                if (!(ex is UnauthorizedAccessException || ex is IOException) || _path == AltPath) throw;
                Directory.CreateDirectory(Path.GetDirectoryName(AltPath));
                _path = AltPath;
                File.WriteAllLines(_path, lines, new UTF8Encoding(true));
            }
        }

        public void AddRecent(string left, string right)
        {
            AddRecent(RecentLeft, left);
            AddRecent(RecentRight, right);
        }

        private static void AddRecent(List<string> list, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            list.RemoveAll(x => string.Equals(x, dir, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, dir);
            while (list.Count > RecentMax) list.RemoveAt(list.Count - 1);
        }

        /// <summary>除外列・NULL表記・オプション・ソートキーを比較セッションに反映する。</summary>
        public void ApplyTo(CompareSession session, bool includeSort)
        {
            session.ApplyExcludes(GetExcludes(session.TableName));
            session.LeftNull = GetNullToken(Path.GetDirectoryName(session.Left.FilePath));
            session.RightNull = GetNullToken(Path.GetDirectoryName(session.Right.FilePath));
            session.EmptyEqualsNull = EmptyEqualsNull;
            session.IgnoreQuotes = IgnoreQuotes;
            session.MatchThreshold = MatchThreshold;
            session.StrictMatch = IsStrict(session.TableName);
            if (!includeSort) return;
            List<SortKey> keys = new List<SortKey>();
            foreach (string s in GetSortList(session.TableName))
            {
                bool desc = s.EndsWith(":desc", StringComparison.OrdinalIgnoreCase);
                string name = desc ? s.Substring(0, s.Length - 5) : s;
                int col = session.FindColumn(name);
                if (col >= 0) keys.Add(new SortKey(col, desc));
            }
            session.SetSortKeys(keys);
        }

        public bool IsStrict(string table)
        {
            return _strict.Contains(table);
        }

        public void SetStrict(string table, bool on)
        {
            if (on) _strict.Add(table);
            else _strict.Remove(table);
        }

        // ------------------------------------------------------------ 除外列

        public List<string> GetExcludeList(string table)
        {
            List<string> list;
            if (!_excludes.TryGetValue(table, out list))
            {
                list = new List<string>();
                _excludes[table] = list;
            }
            return list;
        }

        /// <summary>共通設定とテーブル別設定を合わせた除外列。</summary>
        public HashSet<string> GetExcludes(string table)
        {
            HashSet<string> set = new HashSet<string>(GetExcludeList(CommonKey), StringComparer.Ordinal);
            foreach (string c in GetExcludeList(table)) set.Add(c);
            return set;
        }

        // ------------------------------------------------------------ ソートキー

        /// <summary>「列名」または「列名:desc」のリスト。</summary>
        public List<string> GetSortList(string table)
        {
            List<string> list;
            if (!_sorts.TryGetValue(table, out list)) list = new List<string>();
            return list;
        }

        public void SetSortList(string table, List<string> keys)
        {
            _sorts[table] = keys;
        }

        // ------------------------------------------------------------ NULL表記（フォルダ＝工場単位）

        public static string NormalizeFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "";
            try
            {
                return Path.GetFullPath(folder).TrimEnd('\\', '/');
            }
            catch (Exception)
            {
                return folder.TrimEnd('\\', '/');
            }
        }

        public string GetNullToken(string folder)
        {
            string v;
            return _nulls.TryGetValue(NormalizeFolder(folder), out v) ? v : "";
        }

        public void SetNullToken(string folder, string token)
        {
            string key = NormalizeFolder(folder);
            if (key.Length == 0) return;
            if (string.IsNullOrEmpty(token)) _nulls.Remove(key);
            else _nulls[key] = token;
        }
    }
}
