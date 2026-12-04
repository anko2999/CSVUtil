using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CsvDiffMerge
{
    /// <summary>
    /// フォルダ比較画面（WinMergeのフォルダ比較と同じ形）。
    /// 左右のフォルダにあるCSVを一覧にし、差分のあるファイルを黄色で表示する。Enter / ダブルクリックでファイル比較画面を開く。
    /// </summary>
    public sealed class FolderCompareForm : Form
    {
        private static readonly Color ColDiff = Color.FromArgb(255, 255, 160);
        private static readonly Color ColOneSide = Color.FromArgb(225, 225, 225);
        private static readonly Color ColError = Color.FromArgb(255, 200, 200);

        private readonly AppSettings _settings;
        private string _left, _right;
        private string _openLeftFile, _openRightFile; // 起動時にファイル同士を指定されたとき
        private readonly ListView _list;
        private readonly Label _lblLeft, _lblRight;
        private readonly ToolStripStatusLabel _lblStatus;
        private readonly ToolStripMenuItem _miShowSame;
        private readonly List<ListViewItem> _all = new List<ListViewItem>();
        private int _sortColumn;
        private bool _sortDesc;

        private sealed class Entry
        {
            public string Name;
            public string LeftPath;
            public string RightPath;
            public bool Differs;
        }

        public FolderCompareForm(AppSettings settings, string left, string right)
        {
            _settings = settings;
            Text = "CSV比較マージ";
            Size = new Size(1000, 650);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Meiryo UI", 9F);
            KeyPreview = true;

            MenuStrip menu = new MenuStrip();
            ToolStripMenuItem mFile = new ToolStripMenuItem("ファイル(&F)");
            mFile.DropDownItems.Add(Item("開く...", "Ctrl+O", delegate { SelectAndCompare(); }));
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add(Item("終了", null, delegate { Close(); }));
            ToolStripMenuItem mView = new ToolStripMenuItem("表示(&V)");
            _miShowSame = Item("同一のファイルを表示", null, delegate
            {
                _miShowSame.Checked = !_miShowSame.Checked;
                ApplyFilter();
            });
            _miShowSame.Checked = true;
            mView.DropDownItems.Add(_miShowSame);
            mView.DropDownItems.Add(Item("再比較", "F5", delegate { CompareAll(); }));
            ToolStripMenuItem mCmp = new ToolStripMenuItem("比較(&C)");
            mCmp.DropDownItems.Add(Item("選択したファイルを比較", "Enter", delegate { OpenSelected(); }));
            mCmp.DropDownItems.Add(Item("左のみのファイルを右へコピー", "Alt+→", delegate { CopyFile(true); }));
            mCmp.DropDownItems.Add(Item("右のみのファイルを左へコピー", "Alt+←", delegate { CopyFile(false); }));
            mCmp.DropDownItems.Add(Item("次の差分", "Alt+↓", delegate { GoDiff(true); }));
            mCmp.DropDownItems.Add(Item("前の差分", "Alt+↑", delegate { GoDiff(false); }));
            mCmp.DropDownItems.Add(new ToolStripSeparator());
            mCmp.DropDownItems.Add(Item("設定ファイルの場所を開く", null, delegate
            {
                string dir = Path.GetDirectoryName(_settings.FilePath);
                if (Directory.Exists(dir)) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }));
            menu.Items.AddRange(new ToolStripItem[] { mFile, mView, mCmp });

            // 左右のフォルダ表示
            TableLayoutPanel paths = new TableLayoutPanel();
            paths.Dock = DockStyle.Top;
            paths.Height = 26;
            paths.ColumnCount = 2;
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _lblLeft = PathLabel();
            _lblRight = PathLabel();
            paths.Controls.Add(_lblLeft, 0, 0);
            paths.Controls.Add(_lblRight, 1, 0);

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.MultiSelect = false;
            _list.ShowItemToolTips = true;
            _list.Columns.Add("ファイル名", 220);
            _list.Columns.Add("比較結果", 260);
            _list.Columns.Add("左日付", 150);
            _list.Columns.Add("右日付", 150);
            _list.ItemActivate += delegate { OpenSelected(); };
            _list.ColumnClick += OnColumnClick;

            StatusStrip status = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("");
            _lblStatus.Spring = true;
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            status.Items.Add(_lblStatus);

            Controls.Add(_list);
            Controls.Add(paths);
            Controls.Add(status);
            Controls.Add(menu);
            MainMenuStrip = menu;
            _list.BringToFront();

            Shown += delegate { Start(left, right); };
        }

        private static ToolStripMenuItem Item(string text, string keys, EventHandler onClick)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            if (keys != null) mi.ShortcutKeyDisplayString = keys;
            mi.Click += onClick;
            return mi;
        }

        private static Label PathLabel()
        {
            Label l = new Label();
            l.Dock = DockStyle.Fill;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.BorderStyle = BorderStyle.Fixed3D;
            l.AutoEllipsis = true;
            return l;
        }

        // ================================================================ 開く

        private void Start(string left, string right)
        {
            if (!string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right) && SetTargets(left, right))
            {
                CompareAll();
                OpenStartFiles();
                return;
            }
            if (!SelectAndCompare()) Close();
        }

        /// <summary>フォルダ選択画面を出して比較する。キャンセルなら false。</summary>
        private bool SelectAndCompare()
        {
            using (SelectFoldersForm dlg = new SelectFoldersForm(_settings, _left, _right))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                if (!SetTargets(dlg.LeftPath, dlg.RightPath)) return false;
            }
            CompareAll();
            OpenStartFiles();
            return true;
        }

        private bool SetTargets(string left, string right)
        {
            _openLeftFile = _openRightFile = null;
            if (File.Exists(left) && File.Exists(right))
            {
                _openLeftFile = Path.GetFullPath(left);
                _openRightFile = Path.GetFullPath(right);
                left = Path.GetDirectoryName(_openLeftFile);
                right = Path.GetDirectoryName(_openRightFile);
            }
            if (!Directory.Exists(left) || !Directory.Exists(right))
            {
                MessageBox.Show(this, "フォルダが見つかりません。\r\n" + left + "\r\n" + right, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            _left = Path.GetFullPath(left);
            _right = Path.GetFullPath(right);
            _settings.AddRecent(_left, _right);
            try
            {
                _settings.Save();
            }
            catch (Exception)
            {
                // 履歴が保存できなくても比較は続ける
            }
            _lblLeft.Text = _left;
            _lblRight.Text = _right;
            Text = "CSV比較マージ - " + _left + " ⇔ " + _right;
            return true;
        }

        /// <summary>ファイル同士が指定されていたら、そのままファイル比較を開く。</summary>
        private void OpenStartFiles()
        {
            if (_openLeftFile == null) return;
            string l = _openLeftFile, r = _openRightFile;
            _openLeftFile = _openRightFile = null;
            foreach (ListViewItem item in _list.Items)
            {
                Entry en = (Entry)item.Tag;
                if (string.Equals(en.LeftPath, l, StringComparison.OrdinalIgnoreCase)) item.Selected = true;
            }
            OpenFiles(l, r);
        }

        // ================================================================ 比較

        private void CompareAll()
        {
            if (_left == null) return;
            string selected = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Text : null;

            Dictionary<string, Entry> map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in Directory.GetFiles(_left, "*.csv"))
            {
                Entry en = new Entry();
                en.Name = Path.GetFileName(f);
                en.LeftPath = f;
                map[en.Name] = en;
            }
            foreach (string f in Directory.GetFiles(_right, "*.csv"))
            {
                Entry en;
                if (!map.TryGetValue(Path.GetFileName(f), out en))
                {
                    en = new Entry();
                    en.Name = Path.GetFileName(f);
                    map[en.Name] = en;
                }
                en.RightPath = f;
            }

            Cursor = Cursors.WaitCursor;
            _all.Clear();
            try
            {
                foreach (Entry en in map.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    ListViewItem item = new ListViewItem(en.Name);
                    item.Tag = en;
                    item.SubItems.Add("");
                    item.SubItems.Add(en.LeftPath != null ? File.GetLastWriteTime(en.LeftPath).ToString("yyyy/MM/dd HH:mm:ss") : "");
                    item.SubItems.Add(en.RightPath != null ? File.GetLastWriteTime(en.RightPath).ToString("yyyy/MM/dd HH:mm:ss") : "");
                    Evaluate(item);
                    _all.Add(item);
                }
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            ApplyFilter();

            ListViewItem sel = null;
            foreach (ListViewItem item in _list.Items)
                if (selected != null && string.Equals(item.Text, selected, StringComparison.OrdinalIgnoreCase)) sel = item;
            if (sel == null && _list.Items.Count > 0)
            {
                sel = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => ((Entry)i.Tag).Differs) ?? _list.Items[0];
            }
            if (sel != null)
            {
                sel.Selected = true;
                sel.Focused = true;
                sel.EnsureVisible();
            }
            _list.Focus();
        }

        private void Evaluate(ListViewItem item)
        {
            Entry en = (Entry)item.Tag;
            string result;
            Color back = SystemColors.Window;
            en.Differs = true;
            item.ToolTipText = "";
            if (en.LeftPath == null)
            {
                result = "右側のみ";
                back = ColOneSide;
            }
            else if (en.RightPath == null)
            {
                result = "左側のみ";
                back = ColOneSide;
            }
            else
            {
                try
                {
                    CompareSession s = new CompareSession(CsvDocument.Load(en.LeftPath), CsvDocument.Load(en.RightPath));
                    _settings.ApplyTo(s, true);
                    s.Recompute();
                    int mod, lo, ro;
                    s.CountDiffs(out mod, out lo, out ro);
                    if (mod + lo + ro == 0)
                    {
                        result = "同一";
                        en.Differs = false;
                    }
                    else
                    {
                        result = string.Format("異なる（変更 {0} / 左のみ {1} / 右のみ {2}）", mod, lo, ro);
                        back = ColDiff;
                    }
                }
                catch (Exception ex)
                {
                    result = "エラー: " + ex.Message;
                    item.ToolTipText = ex.Message;
                    back = ColError;
                }
            }
            item.SubItems[1].Text = result;
            item.BackColor = back;
        }

        private void ApplyFilter()
        {
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                IEnumerable<ListViewItem> items = _all;
                if (!_miShowSame.Checked) items = items.Where(i => ((Entry)i.Tag).Differs);
                _list.Items.AddRange(items.ToArray());
                _list.ListViewItemSorter = new ItemSorter(_sortColumn, _sortDesc);
            }
            finally
            {
                _list.EndUpdate();
            }
            int diff = _all.Count(i => ((Entry)i.Tag).Differs);
            _lblStatus.Text = string.Format("{0} ファイル中 {1} ファイルに差分があります", _all.Count, diff);
        }

        private void OnColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (_sortColumn == e.Column) _sortDesc = !_sortDesc;
            else
            {
                _sortColumn = e.Column;
                _sortDesc = false;
            }
            _list.ListViewItemSorter = new ItemSorter(_sortColumn, _sortDesc);
        }

        private sealed class ItemSorter : IComparer
        {
            private readonly int _col;
            private readonly bool _desc;

            public ItemSorter(int col, bool desc)
            {
                _col = col;
                _desc = desc;
            }

            public int Compare(object x, object y)
            {
                ListViewItem a = (ListViewItem)x, b = (ListViewItem)y;
                int c = string.Compare(a.SubItems[_col].Text, b.SubItems[_col].Text, StringComparison.CurrentCultureIgnoreCase);
                if (c == 0) c = string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);
                return _desc ? -c : c;
            }
        }

        // ================================================================ ファイル比較を開く

        private void OpenSelected()
        {
            if (_list.SelectedItems.Count == 0) return;
            Entry en = (Entry)_list.SelectedItems[0].Tag;
            if (en.LeftPath == null || en.RightPath == null)
            {
                _lblStatus.Text = en.Name + " は" + (en.LeftPath == null ? "右" : "左") + "のフォルダにしかありません";
                return;
            }
            OpenFiles(en.LeftPath, en.RightPath);
        }

        private void OpenFiles(string l, string r)
        {
            using (FileCompareForm f = new FileCompareForm(_settings, l, r))
            {
                f.ShowDialog(this);
            }
            // 保存や設定変更（除外列・NULL表記など）を一覧に反映する
            CompareAll();
        }

        /// <summary>
        /// 片側にしか無いファイルを反対側のフォルダへコピーする（WinMergeと同じく確認あり）。
        /// 両側にあるファイルは丸ごと上書きせず、ファイル比較画面で行単位にマージしてもらう。
        /// </summary>
        private void CopyFile(bool toRight)
        {
            if (_list.SelectedItems.Count == 0) return;
            Entry en = (Entry)_list.SelectedItems[0].Tag;
            string src = toRight ? en.LeftPath : en.RightPath;
            string dst = toRight ? en.RightPath : en.LeftPath;
            if (src == null)
            {
                _lblStatus.Text = en.Name + " は" + (toRight ? "左" : "右") + "のフォルダにありません";
                return;
            }
            if (dst != null)
            {
                _lblStatus.Text = en.Name + " は両側にあります。Enter でファイル比較を開いて行単位でマージしてください";
                return;
            }
            string dstDir = toRight ? _right : _left;
            string dstPath = Path.Combine(dstDir, en.Name);
            if (MessageBox.Show(this, en.Name + " を" + (toRight ? "右" : "左") + "のフォルダへコピーしますか？\r\n\r\n" +
                    src + "\r\n→ " + dstPath, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            try
            {
                File.Copy(src, dstPath, false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "コピーできませんでした。\r\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            CompareAll();
            _lblStatus.Text = en.Name + " をコピーしました";
        }

        private void GoDiff(bool next)
        {
            int n = _list.Items.Count;
            if (n == 0) return;
            int cur = _list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] : (next ? -1 : n);
            for (int i = next ? cur + 1 : cur - 1; i >= 0 && i < n; i += next ? 1 : -1)
            {
                if (((Entry)_list.Items[i].Tag).Differs)
                {
                    _list.SelectedItems.Clear();
                    _list.Items[i].Selected = true;
                    _list.Items[i].Focused = true;
                    _list.Items[i].EnsureVisible();
                    return;
                }
            }
            _lblStatus.Text = next ? "これより下に差分はありません" : "これより上に差分はありません";
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.O:
                    SelectAndCompare();
                    return true;
                case Keys.F5:
                    CompareAll();
                    return true;
                case Keys.Alt | Keys.Right:
                    CopyFile(true);
                    return true;
                case Keys.Alt | Keys.Left:
                    CopyFile(false);
                    return true;
                case Keys.Alt | Keys.Down:
                    GoDiff(true);
                    return true;
                case Keys.Alt | Keys.Up:
                    GoDiff(false);
                    return true;
                case Keys.Enter:
                    if (ActiveControl != _list) break;
                    OpenSelected();
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
