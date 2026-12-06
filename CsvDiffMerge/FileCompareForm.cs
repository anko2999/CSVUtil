using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CsvDiffMerge
{
    public sealed class FileCompareForm : Form
    {
        // 色
        private static readonly Color ColBlank = Color.FromArgb(215, 215, 215);        // 行が無い側
        private static readonly Color ColModCell = Color.FromArgb(255, 205, 90);       // 変更セル
        private static readonly Color ColOneSide = Color.FromArgb(255, 225, 225);      // 片側だけの行
        private static readonly Color ColExcludedHead = Color.FromArgb(200, 200, 200); // 除外列ヘッダ
        private static readonly Color ColMissingHead = Color.FromArgb(255, 190, 190);  // 片側にしか無い列のヘッダ
        private static readonly Color ColExcludedFore = Color.Gray;
        private static readonly Color ColExcludedDiff = Color.FromArgb(235, 235, 245); // 除外列で値が違うセル
        private static readonly Color ColNullFore = Color.FromArgb(0, 120, 160);       // NULL表記の文字色

        private readonly AppSettings _settings;
        private CompareSession _session;

        private TextBox _txtLeft, _txtRight, _txtNullLeft, _txtNullRight;
        private DataGridView _gridL, _gridR, _active;
        private SplitContainer _split;
        private ToolStripStatusLabel _lblDiff, _lblInfo, _lblSort;
        private ToolStripMenuItem _miEmptyNull, _miIgnoreQuotes, _miTextMode, _miModeAuto, _miModeStrict;
        private bool _textMode;
        private string _rowClipText;   // 行コピーしたときのクリップボード内容（挿入貼り付けの判定用）
        private ContextMenuStrip _headerMenu;
        private ToolStripMenuItem _miHeadExclude, _miHeadExcludeAll;
        private ToolStripMenuItem _miSortOnly, _miSortAdd, _miSortToggle, _miSortRemove, _miSortClear;

        private enum SortAction
        {
            Only,
            Add,
            Toggle,
            Remove
        }
        private int _headerMenuCol = -1;
        private bool _syncing;
        private readonly string _startLeft, _startRight;

        /// <summary>
        /// 1組のCSVを比較する画面。settings はフォルダ比較画面と共有する。
        /// </summary>
        public FileCompareForm(AppSettings settings, string leftPath, string rightPath)
        {
            _startLeft = leftPath;
            _startRight = rightPath;
            _settings = settings;
            Text = "CSV比較マージ";
            Size = new Size(1400, 820);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Meiryo UI", 9F);
            BuildUi();
        }

        // ================================================================ 画面構築

        private void BuildUi()
        {
            MenuStrip menu = new MenuStrip();
            ToolStripMenuItem mFile = new ToolStripMenuItem("ファイル(&F)");
            mFile.DropDownItems.Add(Item("左を開く...", null, delegate { Browse(true); }));
            mFile.DropDownItems.Add(Item("右を開く...", null, delegate { Browse(false); }));
            mFile.DropDownItems.Add(Item("ファイルを読み込んで比較", "Enter (パス欄)", delegate { LoadAndCompare(); }));
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add(Item("左を保存", null, delegate { SaveSide(true); }));
            mFile.DropDownItems.Add(Item("右を保存", null, delegate { SaveSide(false); }));
            mFile.DropDownItems.Add(Item("変更をすべて保存", "Ctrl+S", delegate { SaveAll(); }));
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add(Item("終了", null, delegate { Close(); }));

            ToolStripMenuItem mEdit = new ToolStripMenuItem("編集(&E)");
            mEdit.DropDownItems.Add(Item("元に戻す", "Ctrl+Z", delegate { UndoOnce(); }));
            mEdit.DropDownItems.Add(new ToolStripSeparator());
            mEdit.DropDownItems.Add(Item("左 → 右へコピー", "Alt+→", delegate { CopySelected(true); }));
            mEdit.DropDownItems.Add(Item("右 → 左へコピー", "Alt+←", delegate { CopySelected(false); }));
            mEdit.DropDownItems.Add(new ToolStripSeparator());
            mEdit.DropDownItems.Add(Item("次の差分", "Alt+↓", delegate { GoDiff(true); }));
            mEdit.DropDownItems.Add(Item("前の差分", "Alt+↑", delegate { GoDiff(false); }));

            ToolStripMenuItem mCmp = new ToolStripMenuItem("比較(&C)");
            mCmp.DropDownItems.Add(Item("比較し直す", "F5", delegate { Recompare(); }));
            mCmp.DropDownItems.Add(Item("比較しない列の設定...", null, delegate { ShowColumnSettings(); }));
            mCmp.DropDownItems.Add(Item("ソートを解除（元の順序）", null, delegate { ClearSort(); }));
            mCmp.DropDownItems.Add(Item("ソート未指定時の一致割合...", null, delegate { EditThreshold(); }));
            mCmp.DropDownItems.Add(new ToolStripSeparator());
            _miModeAuto = Item("行の対応：ソート列／一致割合で同じ行を探す", null, delegate { SetStrict(false); });
            _miModeStrict = Item("行の対応：完全一致のみ（違う行は左のみ・右のみ）", null, delegate { SetStrict(true); });
            _miModeAuto.Checked = true;
            mCmp.DropDownItems.Add(_miModeAuto);
            mCmp.DropDownItems.Add(_miModeStrict);
            mCmp.DropDownItems.Add(new ToolStripSeparator());
            _miTextMode = Item("テキストとして比較（CSVとして解釈しない）", "Ctrl+T", delegate { ToggleTextMode(); });
            mCmp.DropDownItems.Add(_miTextMode);
            mCmp.DropDownItems.Add(new ToolStripSeparator());
            _miEmptyNull = Item("空文字とNULLを一致とみなす", null, delegate { ToggleOption(_miEmptyNull); });
            _miEmptyNull.Checked = _settings.EmptyEqualsNull;
            mCmp.DropDownItems.Add(_miEmptyNull);
            _miIgnoreQuotes = Item("値の先頭末尾の \" を無視する", null, delegate { ToggleOption(_miIgnoreQuotes); });
            _miIgnoreQuotes.Checked = _settings.IgnoreQuotes;
            mCmp.DropDownItems.Add(_miIgnoreQuotes);
            mCmp.DropDownItems.Add(new ToolStripSeparator());
            mCmp.DropDownItems.Add(Item("設定ファイルの場所を開く", null, delegate { OpenSettingsFolder(); }));

            ToolStripMenuItem mHelp = new ToolStripMenuItem("ヘルプ(&H)");
            mHelp.DropDownItems.Add(Item("操作方法", "F1", delegate { ShowHelp(); }));

            menu.Items.AddRange(new ToolStripItem[] { mFile, mEdit, mCmp, mHelp });

            _split = new SplitContainer();
            _split.Dock = DockStyle.Fill;
            _split.Orientation = Orientation.Vertical;
            _split.Panel1.Controls.Add(BuildSide(true));
            _split.Panel2.Controls.Add(BuildSide(false));

            StatusStrip status = new StatusStrip();
            _lblDiff = new ToolStripStatusLabel("左右のCSVファイルを指定してください（ドラッグ＆ドロップ可）");
            _lblDiff.Spring = true;
            _lblDiff.TextAlign = ContentAlignment.MiddleLeft;
            _lblInfo = new ToolStripStatusLabel("");
            _lblSort = new ToolStripStatusLabel("");
            _lblSort.BorderSides = ToolStripStatusLabelBorderSides.Left | ToolStripStatusLabelBorderSides.Right;
            _lblSort.ToolTipText = "ヘッダクリック：この列で並べ替え（もう一度で降順）\r\nShift+クリック：ORDER BY に列を追加\r\nヘッダ右クリック：ORDER BY の追加・解除・昇順/降順";
            status.ShowItemToolTips = true;
            status.Items.Add(_lblDiff);
            status.Items.Add(_lblSort);
            status.Items.Add(_lblInfo);

            Controls.Add(_split);
            Controls.Add(status);
            Controls.Add(menu);
            MainMenuStrip = menu;
            _split.BringToFront();

            _headerMenu = new ContextMenuStrip();
            _miHeadExclude = new ToolStripMenuItem("この列を比較しない（このテーブル）");
            _miHeadExclude.Click += delegate { ToggleExcludeFromHeader(false); };
            _miHeadExcludeAll = new ToolStripMenuItem("この列を比較しない（全テーブル共通）");
            _miHeadExcludeAll.Click += delegate { ToggleExcludeFromHeader(true); };
            _miSortOnly = new ToolStripMenuItem("この列だけで ORDER BY（他は解除）");
            _miSortOnly.Click += delegate { SortFromHeader(SortAction.Only); };
            _miSortAdd = new ToolStripMenuItem("ORDER BY に追加（昇順）");
            _miSortAdd.Click += delegate { SortFromHeader(SortAction.Add); };
            _miSortToggle = new ToolStripMenuItem("昇順 ⇔ 降順 を切り替え");
            _miSortToggle.Click += delegate { SortFromHeader(SortAction.Toggle); };
            _miSortRemove = new ToolStripMenuItem("ORDER BY から外す");
            _miSortRemove.Click += delegate { SortFromHeader(SortAction.Remove); };
            _miSortClear = new ToolStripMenuItem("ORDER BY をすべて解除");
            _miSortClear.Click += delegate { ClearSort(); };
            _headerMenu.Items.Add(_miSortOnly);
            _headerMenu.Items.Add(_miSortAdd);
            _headerMenu.Items.Add(_miSortToggle);
            _headerMenu.Items.Add(_miSortRemove);
            _headerMenu.Items.Add(_miSortClear);
            _headerMenu.Items.Add(new ToolStripSeparator());
            _headerMenu.Items.Add(_miHeadExclude);
            _headerMenu.Items.Add(_miHeadExcludeAll);
            _headerMenu.Items.Add(new ToolStripSeparator());
            _headerMenu.Items.Add(Item("比較しない列の設定...", null, delegate { ShowColumnSettings(); }));

            Shown += delegate
            {
                _split.SplitterDistance = _split.Width / 2;
                if (!string.IsNullOrEmpty(_startLeft) && !string.IsNullOrEmpty(_startRight))
                {
                    _txtLeft.Text = _startLeft;
                    _txtRight.Text = _startRight;
                    LoadAndCompare();
                }
            };
            _split.Resize += delegate { if (_split.Width > 100) _split.SplitterDistance = _split.Width / 2; };
            FormClosing += OnFormClosing;
        }

        private static ToolStripMenuItem Item(string text, string keys, EventHandler onClick)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            if (keys != null) mi.ShortcutKeyDisplayString = keys;
            mi.Click += onClick;
            return mi;
        }

        private Control BuildSide(bool left)
        {
            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;

            TableLayoutPanel top = new TableLayoutPanel();
            top.Dock = DockStyle.Top;
            top.Height = 30;
            top.ColumnCount = 5;
            top.RowCount = 1;
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));

            Label lbl = new Label();
            lbl.Text = left ? "左" : "右";
            lbl.TextAlign = ContentAlignment.MiddleCenter;
            lbl.Dock = DockStyle.Fill;

            TextBox txt = new TextBox();
            txt.Dock = DockStyle.Fill;
            txt.AllowDrop = true;
            txt.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    LoadAndCompare();
                }
            };
            txt.DragEnter += OnDragEnter;
            txt.DragDrop += delegate(object s, DragEventArgs e) { OnDropFiles(e, left); };

            Button btn = new Button();
            btn.Text = "...";
            btn.Dock = DockStyle.Fill;
            btn.Click += delegate { Browse(left); };

            Label lblNull = new Label();
            lblNull.Text = "NULL表記";
            lblNull.TextAlign = ContentAlignment.MiddleRight;
            lblNull.Dock = DockStyle.Fill;

            TextBox txtNull = new TextBox();
            txtNull.Dock = DockStyle.Fill;
            ToolTip tip = new ToolTip();
            tip.SetToolTip(txtNull, "このCSVでNULLを表す文字列（例: <<NULL>>）。\r\nCSVのあるフォルダ（工場）ごとに保存されます。Enterで反映。");
            txtNull.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    ApplyNullToken(left);
                }
            };
            txtNull.Leave += delegate { ApplyNullToken(left); };

            top.Controls.Add(lbl, 0, 0);
            top.Controls.Add(txt, 1, 0);
            top.Controls.Add(btn, 2, 0);
            top.Controls.Add(lblNull, 3, 0);
            top.Controls.Add(txtNull, 4, 0);

            DataGridView grid = CreateGrid(left);

            panel.Controls.Add(grid);
            panel.Controls.Add(top);
            grid.BringToFront();

            if (left)
            {
                _txtLeft = txt;
                _txtNullLeft = txtNull;
                _gridL = grid;
            }
            else
            {
                _txtRight = txt;
                _txtNullRight = txtNull;
                _gridR = grid;
            }
            return panel;
        }

        private sealed class BufferedGrid : DataGridView
        {
            public BufferedGrid()
            {
                DoubleBuffered = true;
            }
        }

        private DataGridView CreateGrid(bool left)
        {
            DataGridView g = new BufferedGrid();
            g.Dock = DockStyle.Fill;
            g.VirtualMode = true;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.AllowUserToOrderColumns = false;
            // 行ヘッダ（番号なし）をクリックすると行ごと選択。Shift / Ctrl で複数行
            g.RowHeadersVisible = true;
            g.RowHeadersWidth = 26;
            g.RowHeadersWidthSizeMode = DataGridViewRowHeadersWidthSizeMode.DisableResizing;
            g.SelectionMode = DataGridViewSelectionMode.RowHeaderSelect;
            g.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            g.BackgroundColor = SystemColors.Window;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = 24;
            g.RowTemplate.Height = 20;
            g.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
            g.AllowDrop = true;

            g.CellValueNeeded += delegate(object s, DataGridViewCellValueEventArgs e) { OnCellValueNeeded(left, e); };
            g.CellValuePushed += delegate(object s, DataGridViewCellValueEventArgs e) { OnCellValuePushed(left, e); };
            g.CellFormatting += delegate(object s, DataGridViewCellFormattingEventArgs e) { OnCellFormatting(left, e); };
            g.ContextMenuStrip = BuildCellMenu();
            g.CellMouseDown += delegate(object s, DataGridViewCellMouseEventArgs e) { OnCellMouseDown(g, e); };
            g.RowPostPaint += delegate(object s, DataGridViewRowPostPaintEventArgs e) { OnRowPostPaint(g, left, e); };
            g.CellBeginEdit += delegate(object s, DataGridViewCellCancelEventArgs e) { OnCellBeginEdit(left, e); };
            g.ColumnHeaderMouseClick += delegate(object s, DataGridViewCellMouseEventArgs e) { OnHeaderClick(e); };
            g.Scroll += delegate { SyncScroll(g); };
            g.CurrentCellChanged += delegate { SyncCurrent(g); };
            g.ColumnWidthChanged += delegate(object s, DataGridViewColumnEventArgs e) { SyncWidth(g, e.Column); };
            g.Enter += delegate { _active = g; };
            g.DragEnter += OnDragEnter;
            g.DragDrop += delegate(object s, DragEventArgs e) { OnDropFiles(e, left); };
            return g;
        }

        private DataGridView Other(DataGridView g)
        {
            return g == _gridL ? _gridR : _gridL;
        }

        // ================================================================ ファイル読み込み

        private void Browse(bool left)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = "CSVファイル (*.csv)|*.csv|すべてのファイル (*.*)|*.*";
                TextBox other = left ? _txtRight : _txtLeft;
                string otherDir = SafeDir(other.Text);
                if (otherDir != null) dlg.InitialDirectory = otherDir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                (left ? _txtLeft : _txtRight).Text = dlg.FileName;
                // 反対側が空なら、同じファイル名を推測しない（工場ごとにフォルダが違うため）
                if (_txtLeft.Text.Length > 0 && _txtRight.Text.Length > 0) LoadAndCompare();
            }
        }

        private static string SafeDir(string path)
        {
            try
            {
                string p = path.Trim().Trim('"');
                if (p.Length == 0) return null;
                string d = Path.GetDirectoryName(p);
                return Directory.Exists(d) ? d : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDropFiles(DragEventArgs e, bool left)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            if (files.Length >= 2)
            {
                _txtLeft.Text = files[0];
                _txtRight.Text = files[1];
            }
            else
            {
                (left ? _txtLeft : _txtRight).Text = files[0];
            }
            if (_txtLeft.Text.Length > 0 && _txtRight.Text.Length > 0) LoadAndCompare();
        }

        private void LoadAndCompare()
        {
            string lp = _txtLeft.Text.Trim().Trim('"');
            string rp = _txtRight.Text.Trim().Trim('"');
            if (lp.Length == 0 || rp.Length == 0)
            {
                _lblDiff.Text = "左右両方のファイル（またはフォルダ）を指定してください";
                return;
            }
            bool lDir = Directory.Exists(lp);
            bool rDir = Directory.Exists(rp);
            if (lDir && rDir)
            {
                MessageBox.Show(this, "この画面ではファイル同士を比較します。フォルダ同士の比較はフォルダ比較画面で行ってください。",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // 片方だけフォルダなら、もう片方と同じファイル名をそのフォルダから探す
            if (lDir && File.Exists(rp)) lp = Path.Combine(lp, Path.GetFileName(rp));
            if (rDir && File.Exists(lp)) rp = Path.Combine(rp, Path.GetFileName(lp));
            foreach (string p in new[] { lp, rp })
            {
                if (!File.Exists(p))
                {
                    MessageBox.Show(this, "ファイルが見つかりません。\r\n" + p, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            if (!ConfirmDiscard()) return;
            LoadPair(lp, rp);
        }

        // ================================================================ 1組のCSVを比較

        private void LoadPair(string lp, string rp)
        {
            CsvDocument l, r;
            try
            {
                Cursor = Cursors.WaitCursor;
                l = _textMode ? CsvDocument.LoadText(lp) : CsvDocument.Load(lp);
                r = _textMode ? CsvDocument.LoadText(rp) : CsvDocument.Load(rp);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "読み込みに失敗しました。\r\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally
            {
                Cursor = Cursors.Default;
            }

            _session = new CompareSession(l, r);
            _txtNullLeft.Text = _settings.GetNullToken(Path.GetDirectoryName(l.FilePath));
            _txtNullRight.Text = _settings.GetNullToken(Path.GetDirectoryName(r.FilePath));
            PrepareSession(_session);
            if (_textMode) _session.StrictMatch = false;
            UpdateModeMenu();

            BuildColumns(_gridL);
            BuildColumns(_gridR);
            Recompare();
            Text = l.FileName + " - " + Path.GetDirectoryName(l.FilePath) + " ⇔ " + Path.GetDirectoryName(r.FilePath);
        }

        private void PrepareSession(CompareSession session)
        {
            if (_textMode) return;   // テキスト比較では除外列・ソート・NULL表記は使わない
            _settings.ApplyTo(session, true);
        }

        private void ApplySettingsToSession()
        {
            if (_session == null || _textMode) return;
            _settings.ApplyTo(_session, false);
        }

        /// <summary>行の対応付けモードを切り替える（テーブルごとに保存）。</summary>
        private void SetStrict(bool on)
        {
            if (_session == null) return;
            _settings.SetStrict(_session.TableName, on);
            SaveSettings();
            _session.StrictMatch = on;
            UpdateModeMenu();
            Recompare();
        }

        private void UpdateModeMenu()
        {
            bool strict = _session != null && _session.StrictMatch;
            _miModeAuto.Checked = !strict;
            _miModeStrict.Checked = strict;
        }

        /// <summary>CSV比較 ⇔ テキスト比較 を切り替えて、同じファイルを読み直す。</summary>
        private void ToggleTextMode()
        {
            if (!ConfirmDiscard()) return;
            _textMode = !_textMode;
            _miTextMode.Checked = _textMode;
            if (_session != null) LoadPair(_session.Left.FilePath, _session.Right.FilePath);
        }

        private void BuildColumns(DataGridView g)
        {
            g.RowCount = 0;
            g.Columns.Clear();


            foreach (ColumnInfo ci in _session.Columns)
            {
                DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
                c.SortMode = DataGridViewColumnSortMode.Programmatic;
                c.Width = EstimateWidth(ci);
                if (_textMode)
                {
                    c.SortMode = DataGridViewColumnSortMode.NotSortable;
                    c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                    c.DefaultCellStyle.Font = new Font("MS Gothic", 10F);
                }
                g.Columns.Add(c);
            }
        }

        private int EstimateWidth(ColumnInfo ci)
        {
            int w = TextRenderer.MeasureText(ci.DisplayName + " [除外] ▲", Font).Width;
            int n = 0;
            foreach (CsvRow row in _session.Left.Rows)
            {
                if (++n > 200) break;
                w = Math.Max(w, TextRenderer.MeasureText(row.Get(ci.L), Font).Width);
            }
            return Math.Max(50, Math.Min(260, w + 12));
        }

        // ================================================================ 比較・表示

        private void Recompare()
        {
            if (_session == null) return;
            EndEditAll();
            Cursor = Cursors.WaitCursor;
            try
            {
                _session.Recompute();
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            RefreshGrids();
            GoFirst();
        }

        private void RefreshGrids()
        {
            if (_session == null) return;
            _syncing = true;
            try
            {
                int n = _session.Lines.Count;
                foreach (DataGridView g in new[] { _gridL, _gridR })
                {
                    if (g.RowCount != n) g.RowCount = n;
                    g.Invalidate();
                }
            }
            finally
            {
                _syncing = false;
            }
            UpdateHeaders();
            UpdateStatus();
        }

        private void UpdateHeaders()
        {
            if (_session == null) return;
            foreach (DataGridView g in new[] { _gridL, _gridR })
            {
                bool left = g == _gridL;
                for (int k = 0; k < _session.Columns.Count && k < g.Columns.Count; k++)
                {
                    ColumnInfo ci = _session.Columns[k];
                    DataGridViewColumn col = g.Columns[k];
                    bool missing = (left ? ci.L : ci.R) < 0;
                    string text = ci.DisplayName;
                    int sortPos = _session.SortKeys.FindIndex(x => x.Column == k);
                    if (sortPos >= 0 && _session.SortKeys.Count > 1) text = (sortPos + 1) + ":" + text;
                    if (ci.Excluded) text += " [除外]";
                    if (missing) text = "(なし) " + text;
                    col.HeaderText = text;

                    Color back = SystemColors.Control;
                    if (missing) back = ColMissingHead;
                    else if (ci.Excluded) back = ColExcludedHead;
                    col.HeaderCell.Style.BackColor = back;

                    if (sortPos >= 0)
                        col.HeaderCell.SortGlyphDirection = _session.SortKeys[sortPos].Descending
                            ? SortOrder.Descending : SortOrder.Ascending;
                    else
                        col.HeaderCell.SortGlyphDirection = SortOrder.None;
                }
            }
        }

        private void UpdateStatus()
        {
            if (_session == null) return;
            int mod, lo, ro;
            _session.CountDiffs(out mod, out lo, out ro);
            if (mod + lo + ro == 0)
                _lblDiff.Text = "差分なし（" + _session.Lines.Count + "行）";
            else
                _lblDiff.Text = string.Format("変更 {0} 行 / 左のみ {1} 行 / 右のみ {2} 行（全 {3} 行）", mod, lo, ro, _session.Lines.Count);
            if (_textMode) _lblDiff.Text = "[テキスト比較] " + _lblDiff.Text;
            else if (_session.StrictMatch) _lblDiff.Text = "[完全一致のみ] " + _lblDiff.Text;

            _lblSort.Text = SortDescription();

            _lblInfo.Text = string.Format("左: {0}{1} {2}   右: {3}{4} {5}",
                _session.Left.Dirty ? "*" : "", _session.Left.EncodingName, _session.Left.NewLineName,
                _session.Right.Dirty ? "*" : "", _session.Right.EncodingName, _session.Right.NewLineName);
        }

        /// <summary>ステータスバーに出す現在の ORDER BY。</summary>
        private string SortDescription()
        {
            if (_textMode) return "";
            if (_session.SortKeys.Count == 0)
                return "ORDER BY なし（ヘッダクリックで並べ替え・Shift+クリックで列を追加）";
            List<string> parts = new List<string>();
            foreach (SortKey k in _session.SortKeys)
                parts.Add(_session.Columns[k.Column].DisplayName + (k.Descending ? " 降順" : " 昇順"));
            return "ORDER BY " + string.Join(", ", parts) + "（Shift+クリックで列を追加）";
        }

        private void OnCellValueNeeded(bool left, DataGridViewCellValueEventArgs e)
        {
            if (_session == null || e.RowIndex < 0 || e.RowIndex >= _session.Lines.Count) return;
            DiffLine line = _session.Lines[e.RowIndex];
            int r = left ? line.L : line.R;
            if (r < 0)
            {
                e.Value = "";
                return;
            }
            int k = e.ColumnIndex;
            if (k < 0 || k >= _session.Columns.Count) return;
            e.Value = _session.GetCell(line, _session.Columns[k], left);
        }

        private void OnCellFormatting(bool left, DataGridViewCellFormattingEventArgs e)
        {
            if (_session == null || e.RowIndex < 0 || e.RowIndex >= _session.Lines.Count) return;
            DiffLine line = _session.Lines[e.RowIndex];
            bool hasRow = (left ? line.L : line.R) >= 0;
            if (!hasRow)
            {
                e.CellStyle.BackColor = ColBlank;
                e.CellStyle.SelectionBackColor = Color.FromArgb(150, 150, 170);
                return;
            }
            int k = e.ColumnIndex;
            if (k < 0 || k >= _session.Columns.Count) return;
            ColumnInfo ci = _session.Columns[k];
            if ((left ? ci.L : ci.R) < 0)
            {
                e.CellStyle.BackColor = ColBlank;
                return;
            }

            string v = e.Value as string ?? "";
            if (_session.IsNullToken(v, left)) e.CellStyle.ForeColor = ColNullFore;

            switch (line.Kind)
            {
                case LineKind.Equal:
                case LineKind.Modified:
                    bool differs = _session.CellDiffers(line, ci);
                    if (ci.Excluded)
                    {
                        e.CellStyle.ForeColor = ColExcludedFore;
                        if (differs) e.CellStyle.BackColor = ColExcludedDiff;
                    }
                    else if (differs && ci.Compared)
                    {
                        e.CellStyle.BackColor = ColModCell;
                        e.CellStyle.SelectionBackColor = Color.FromArgb(200, 120, 0);
                    }
                    break;
                default:
                    e.CellStyle.BackColor = ColOneSide;
                    if (ci.Excluded) e.CellStyle.ForeColor = ColExcludedFore;
                    break;
            }
        }

        // ================================================================ 編集

        private void OnCellBeginEdit(bool left, DataGridViewCellCancelEventArgs e)
        {
            if (_session == null || e.ColumnIndex < 0 || e.RowIndex >= _session.Lines.Count)
            {
                e.Cancel = true;
                return;
            }
            DiffLine line = _session.Lines[e.RowIndex];
            ColumnInfo ci = _session.Columns[e.ColumnIndex];
            if ((left ? line.L : line.R) < 0 || (left ? ci.L : ci.R) < 0) e.Cancel = true;
        }

        private void OnCellValuePushed(bool left, DataGridViewCellValueEventArgs e)
        {
            if (_session == null || e.ColumnIndex < 0 || e.RowIndex >= _session.Lines.Count) return;
            string v = e.Value == null ? "" : e.Value.ToString();
            if (_session.EditCell(e.RowIndex, left, e.ColumnIndex, v))
            {
                _gridL.InvalidateRow(e.RowIndex);
                _gridR.InvalidateRow(e.RowIndex);
                UpdateStatus();
            }
        }

        private void EndEditAll()
        {
            if (_gridL.IsCurrentCellInEditMode) _gridL.EndEdit();
            if (_gridR.IsCurrentCellInEditMode) _gridR.EndEdit();
        }

        /// <summary>行ヘッダの左端に、行の種類の目印（変更＝黄、片側のみ＝ピンク、行なし＝灰）を描く。</summary>
        private void OnRowPostPaint(DataGridView g, bool left, DataGridViewRowPostPaintEventArgs e)
        {
            if (_session == null || e.RowIndex < 0 || e.RowIndex >= _session.Lines.Count) return;
            DiffLine line = _session.Lines[e.RowIndex];
            Color c;
            if ((left ? line.L : line.R) < 0) c = ColBlank;
            else if (line.Kind == LineKind.Modified) c = ColModCell;
            else if (line.Kind == LineKind.Equal) return;
            else c = ColOneSide;
            using (SolidBrush b = new SolidBrush(c))
                e.Graphics.FillRectangle(b, e.RowBounds.Left + 1, e.RowBounds.Top + 1, 7, e.RowBounds.Height - 2);
        }

        // ================================================================ コピー・貼り付け・削除

        private DataGridView ActiveGrid
        {
            get { return _active ?? _gridL; }
        }

        /// <summary>選択範囲をクリップボードへ（タブ区切り。Excelにも貼れる）。</summary>
        private void CopyToClipboard()
        {
            DataGridView g = ActiveGrid;
            if (g.GetCellCount(DataGridViewElementStates.Selected) == 0) return;
            DataObject data = g.GetClipboardContent();
            if (data == null) return;
            Clipboard.SetDataObject(data, true);
            _rowClipText = g.SelectedRows.Count > 0 ? Clipboard.GetText() : null;
        }

        private void CutToClipboard()
        {
            CopyToClipboard();
            ClearSelectedCells();
        }

        private void ClearSelectedCells()
        {
            if (_session == null) return;
            DataGridView g = ActiveGrid;
            List<int[]> cells = g.SelectedCells.Cast<DataGridViewCell>()
                .Select(c => new[] { c.RowIndex, c.ColumnIndex }).ToList();
            if (cells.Count == 0) return;
            if (_session.SetCells(cells, g == _gridL, "")) AfterEdit();
        }

        private void PasteFromClipboard()
        {
            if (_session == null || !Clipboard.ContainsText()) return;
            DataGridView g = ActiveGrid;
            if (g.CurrentCell == null) return;
            bool left = g == _gridL;

            List<string[]> data = ClipboardRows();

            bool changed;
            if (data.Count == 1 && data[0].Length == 1 && g.SelectedCells.Count > 1 && g.SelectedRows.Count == 0)
            {
                // 1つの値を選択中のセル全部に入れる
                List<int[]> cells = g.SelectedCells.Cast<DataGridViewCell>()
                    .Select(c => new[] { c.RowIndex, c.ColumnIndex }).ToList();
                changed = _session.SetCells(cells, left, data[0][0]);
            }
            else
            {
                int startLine = g.CurrentCell.RowIndex;
                int startCol = g.CurrentCell.ColumnIndex;
                if (g.SelectedRows.Count > 0)
                {
                    // 行を選んでいるときは行の先頭から貼る（グレーの空行なら行を追加）
                    startLine = g.SelectedRows.Cast<DataGridViewRow>().Min(r => r.Index);
                    startCol = 0;
                }
                changed = _session.PasteRows(startLine, startCol, left, data);
            }
            if (changed) AfterEdit();
        }

        /// <summary>挿入貼り付け（Ctrl+Shift+V）：選択行（またはカーソル行）の上に、クリップボードの行を追加する。</summary>
        /// <summary>挿入貼り付けは、この画面で行コピー（行ヘッダで選んでコピー／切り取り）したときだけ使える。</summary>
        private bool CanInsertPaste()
        {
            return _rowClipText != null && Clipboard.ContainsText() && Clipboard.GetText() == _rowClipText;
        }

        private void InsertPasteFromClipboard()
        {
            if (_session == null) return;
            if (!CanInsertPaste())
            {
                _lblDiff.Text = "挿入貼り付けは、行ヘッダで行を選んでコピーしたときだけ使えます";
                return;
            }
            EndEditAll();
            DataGridView g = ActiveGrid;
            int before = g.CurrentCell != null ? g.CurrentCell.RowIndex : _session.Lines.Count;
            if (g.SelectedRows.Count > 0) before = g.SelectedRows.Cast<DataGridViewRow>().Min(r => r.Index);
            List<string[]> data = ClipboardRows();
            if (!_session.InsertPasteRows(before, g == _gridL, data)) return;
            RefreshGrids();
            SetCurrent(before, 0, false);
        }

        private static List<string[]> ClipboardRows()
        {
            string text = Clipboard.GetText().Replace("\r\n", "\n").Replace('\r', '\n');
            if (text.EndsWith("\n")) text = text.Substring(0, text.Length - 1);
            return text.Split('\n').Select(x => x.Split('\t')).ToList();
        }

        private ContextMenuStrip BuildCellMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add(Item("コピー", "Ctrl+C", delegate { CopyToClipboard(); }));
            m.Items.Add(Item("切り取り", "Ctrl+X", delegate { CutToClipboard(); }));
            m.Items.Add(Item("貼り付け（上書き）", "Ctrl+V", delegate { PasteFromClipboard(); }));
            ToolStripMenuItem insert = Item("挿入貼り付け（上に行を追加）", "Ctrl+Shift+V", delegate { InsertPasteFromClipboard(); });
            m.Items.Add(insert);
            m.Opening += delegate { insert.Enabled = CanInsertPaste(); };
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("削除", "Delete", delegate { DeleteSelection(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("左 → 右へコピー", "Alt+→", delegate { CopySelected(true); }));
            m.Items.Add(Item("右 → 左へコピー", "Alt+←", delegate { CopySelected(false); }));
            return m;
        }

        /// <summary>右クリックしたセルが選択範囲外なら、そのセルにカーソルを移してからメニューを出す。</summary>
        private void OnCellMouseDown(DataGridView g, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || g.ColumnCount == 0) return;
            _active = g;
            g.Focus();
            bool inSelection = e.ColumnIndex >= 0 ? g[e.ColumnIndex, e.RowIndex].Selected : g.Rows[e.RowIndex].Selected;
            if (inSelection) return;
            if (e.ColumnIndex < 0)
            {
                g.ClearSelection();
                g.CurrentCell = g[0, e.RowIndex];
                g.Rows[e.RowIndex].Selected = true;
            }
            else
            {
                SetCurrent(e.RowIndex, e.ColumnIndex, false);
            }
        }

        /// <summary>Delete キー：行を選んでいれば行を削除、セルならセルを空にする。</summary>
        private void DeleteSelection()
        {
            if (_session == null) return;
            DataGridView g = ActiveGrid;
            if (g.SelectedRows.Count > 0)
            {
                List<int> rows = g.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).ToList();
                int first = rows.Min();
                if (_session.DeleteRows(rows, g == _gridL))
                {
                    RefreshGrids();
                    SetCurrent(Math.Min(first, _session.Lines.Count - 1), 0, false);
                }
                return;
            }
            ClearSelectedCells();
        }

        private void AfterEdit()
        {
            RefreshGrids();
        }

        // ================================================================ マージ

        /// <summary>
        /// 選択行を反対側へコピーする。1セルしか選んでいないときは、その行を含む差分ブロック全体が対象（WinMergeと同じ）。
        /// </summary>
        private void CopySelected(bool toRight)
        {
            if (_session == null || _session.Lines.Count == 0) return;
            EndEditAll();
            DataGridView g = _active ?? _gridL;
            if (g.CurrentCell == null) return;
            int cur = g.CurrentCell.RowIndex;
            int curCol = g.CurrentCell.ColumnIndex;

            List<int> rows = g.SelectedCells.Cast<DataGridViewCell>().Select(c => c.RowIndex).Distinct().ToList();
            if (rows.Count <= 1)
            {
                rows = new List<int>();
                int s, e;
                GetBlock(cur, out s, out e);
                for (int i = s; i <= e; i++) rows.Add(i);
                cur = s;
            }
            else
            {
                cur = rows.Min();
            }

            if (!_session.CopyLines(rows, toRight)) return;
            RefreshGrids();
            SetCurrent(Math.Min(cur, _session.Lines.Count - 1), curCol, false);
        }

        private void UndoOnce()
        {
            if (_session == null) return;
            EndEditAll();
            int cur = _active != null && _active.CurrentCell != null ? _active.CurrentCell.RowIndex : 0;
            int col = _active != null && _active.CurrentCell != null ? _active.CurrentCell.ColumnIndex : 0;
            if (!_session.Undo())
            {
                _lblDiff.Text = "これ以上元に戻せません";
                return;
            }
            RefreshGrids();
            SetCurrent(Math.Min(cur, _session.Lines.Count - 1), col, false);
        }

        // ================================================================ 差分移動

        private static bool IsOneSide(LineKind k)
        {
            return k == LineKind.LeftOnly || k == LineKind.RightOnly;
        }

        /// <summary>
        /// 差分ブロック（Alt+←/→ と Alt+↓/↑ の単位）。
        /// 内容が違う行（変更行）は1行ずつ。片側にしか無い行は「左のみ」「右のみ」それぞれ同じ種類が続いている分だけをまとめる
        /// （左のみと右のみが隣り合っていても別ブロック）。
        /// </summary>
        private void GetBlock(int i, out int start, out int end)
        {
            List<DiffLine> l = _session.Lines;
            start = end = i;
            LineKind k = l[i].Kind;
            if (!IsOneSide(k)) return;
            while (start > 0 && l[start - 1].Kind == k) start--;
            while (end + 1 < l.Count && l[end + 1].Kind == k) end++;
        }

        private bool IsBlockStart(int i)
        {
            List<DiffLine> l = _session.Lines;
            if (l[i].Kind == LineKind.Equal) return false;
            if (l[i].Kind == LineKind.Modified) return true;
            return i == 0 || l[i - 1].Kind != l[i].Kind;
        }

        private void GoDiff(bool next)
        {
            if (_session == null || _session.Lines.Count == 0) return;
            DataGridView g = _active ?? _gridL;
            int cur = g.CurrentCell != null ? g.CurrentCell.RowIndex : -1;
            int col = g.CurrentCell != null ? g.CurrentCell.ColumnIndex : 0;

            if (next)
            {
                for (int i = cur + 1; i < _session.Lines.Count; i++)
                {
                    if (IsBlockStart(i))
                    {
                        SetCurrent(i, col, true);
                        return;
                    }
                }
            }
            else
            {
                int start = cur, end;
                if (start >= 0 && start < _session.Lines.Count) GetBlock(cur, out start, out end);
                for (int i = start - 1; i >= 0; i--)
                {
                    if (IsBlockStart(i))
                    {
                        SetCurrent(i, col, true);
                        return;
                    }
                }
            }
            _lblDiff.Text = next ? "これより下に差分はありません" : "これより上に差分はありません";
        }

        private void GoFirst()
        {
            if (_session.Lines.Count == 0) return;
            for (int i = 0; i < _session.Lines.Count; i++)
            {
                if (_session.Lines[i].Kind != LineKind.Equal)
                {
                    SetCurrent(i, 0, true);
                    return;
                }
            }
            SetCurrent(0, 0, true);
        }

        private void SetCurrent(int row, int col, bool scroll)
        {
            if (row < 0 || row >= _gridL.RowCount) return;
            if (col < 0 || col >= _gridL.ColumnCount) col = 0;
            if (_gridL.ColumnCount == 0) return;
            _syncing = true;
            try
            {
                foreach (DataGridView g in new[] { _gridL, _gridR })
                {
                    // 前の選択が残ると Alt+←/→ が複数行選択として動いてしまうので必ず消す
                    g.ClearSelection();
                    g.CurrentCell = g[col, row];
                    g.CurrentCell.Selected = true;
                    if (scroll) g.FirstDisplayedScrollingRowIndex = Math.Max(0, row - 3);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _syncing = false;
            }
            SyncScroll(_active ?? _gridL);
        }

        // ================================================================ 左右の同期

        private void SyncScroll(DataGridView src)
        {
            if (_syncing || _session == null) return;
            DataGridView dst = Other(src);
            _syncing = true;
            try
            {
                int first = src.FirstDisplayedScrollingRowIndex;
                if (first >= 0 && first < dst.RowCount) dst.FirstDisplayedScrollingRowIndex = first;
                dst.HorizontalScrollingOffset = src.HorizontalScrollingOffset;
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _syncing = false;
            }
        }

        private void SyncCurrent(DataGridView src)
        {
            if (_syncing || _session == null || src.CurrentCell == null) return;
            DataGridView dst = Other(src);
            _syncing = true;
            try
            {
                int r = src.CurrentCell.RowIndex;
                int c = src.CurrentCell.ColumnIndex;
                if (r < dst.RowCount && c < dst.ColumnCount && !dst.IsCurrentCellInEditMode)
                {
                    dst.ClearSelection();
                    dst.CurrentCell = dst[c, r];
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _syncing = false;
            }
            SyncScroll(src);
        }

        private void SyncWidth(DataGridView src, DataGridViewColumn column)
        {
            if (_syncing) return;
            DataGridView dst = Other(src);
            if (column.Index >= dst.ColumnCount) return;
            _syncing = true;
            try
            {
                dst.Columns[column.Index].Width = column.Width;
            }
            finally
            {
                _syncing = false;
            }
        }

        // ================================================================ ソート・除外列

        private void OnHeaderClick(DataGridViewCellMouseEventArgs e)
        {
            if (_session == null || e.ColumnIndex < 0 || _textMode) return;
            int k = e.ColumnIndex;
            if (e.Button == MouseButtons.Right)
            {
                ShowHeaderMenu(k);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            EndEditAll();
            _session.ToggleSort(k, (ModifierKeys & Keys.Shift) != 0);
            SaveSortSettings();
            Recompare();
        }

        private void ClearSort()
        {
            if (_session == null) return;
            _session.SetSortKeys(new SortKey[0]);
            SaveSortSettings();
            Recompare();
        }

        private void EditThreshold()
        {
            using (Form f = new Form())
            {
                f.Text = "一致割合";
                f.Font = Font;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.ClientSize = new Size(380, 120);
                Label l = new Label();
                l.Text = "ソート（ORDER BY）を指定していないとき、\r\n比較する列の何％以上が一致すれば同じ行とみなすか：";
                l.SetBounds(12, 10, 360, 40);
                NumericUpDown n = new NumericUpDown();
                n.Minimum = 1;
                n.Maximum = 100;
                n.Value = _settings.MatchThreshold;
                n.SetBounds(12, 55, 80, 24);
                Label pct = new Label();
                pct.Text = "％";
                pct.SetBounds(96, 58, 30, 20);
                Button ok = new Button();
                ok.Text = "OK";
                ok.DialogResult = DialogResult.OK;
                ok.SetBounds(196, 82, 85, 28);
                Button cancel = new Button();
                cancel.Text = "キャンセル";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.SetBounds(287, 82, 85, 28);
                f.Controls.AddRange(new Control[] { l, n, pct, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                _settings.MatchThreshold = (int)n.Value;
            }
            SaveSettings();
            ApplySettingsToSession();
            Recompare();
        }

        private void SaveSortSettings()
        {
            List<string> list = new List<string>();
            foreach (SortKey k in _session.SortKeys)
                list.Add(_session.Columns[k.Column].Name + (k.Descending ? ":desc" : ""));
            _settings.SetSortList(_session.TableName, list);
            SaveSettings();
        }

        private void ShowHeaderMenu(int k)
        {
            _headerMenuCol = k;
            string name = _session.Columns[k].Name;
            bool inTable = _settings.GetExcludeList(_session.TableName).Contains(name);
            bool inCommon = _settings.GetExcludeList(AppSettings.CommonKey).Contains(name);
            _miHeadExclude.Text = inTable ? "この列を比較する（このテーブルの除外を解除）" : "この列を比較しない（このテーブル）";
            _miHeadExcludeAll.Text = inCommon ? "この列を比較する（全テーブル共通の除外を解除）" : "この列を比較しない（全テーブル共通）";

            int pos = _session.SortKeys.FindIndex(x => x.Column == k);
            bool inSort = pos >= 0;
            _miSortAdd.Visible = !inSort;
            _miSortToggle.Visible = inSort;
            _miSortRemove.Visible = inSort;
            if (inSort)
            {
                bool desc = _session.SortKeys[pos].Descending;
                _miSortToggle.Text = "並び順を切り替え（今: " + (desc ? "降順" : "昇順") + " → " + (desc ? "昇順" : "降順") + "）";
                _miSortRemove.Text = "ORDER BY から外す（" + (pos + 1) + "番目）";
            }
            _miSortAdd.Text = "ORDER BY に追加（" + (_session.SortKeys.Count + 1) + "番目・昇順）";
            _miSortClear.Enabled = _session.SortKeys.Count > 0;
            _headerMenu.Show(Cursor.Position);
        }

        private void SortFromHeader(SortAction action)
        {
            if (_session == null || _headerMenuCol < 0 || _headerMenuCol >= _session.Columns.Count) return;
            EndEditAll();
            int k = _headerMenuCol;
            int pos = _session.SortKeys.FindIndex(x => x.Column == k);
            switch (action)
            {
                case SortAction.Only:
                    _session.SetSortKeys(new[] { new SortKey(k, false) });
                    break;
                case SortAction.Add:
                    if (pos < 0) _session.SortKeys.Add(new SortKey(k, false));
                    break;
                case SortAction.Toggle:
                    if (pos >= 0) _session.SortKeys[pos].Descending = !_session.SortKeys[pos].Descending;
                    break;
                case SortAction.Remove:
                    if (pos >= 0) _session.SortKeys.RemoveAt(pos);
                    break;
            }
            SaveSortSettings();
            Recompare();
        }

        private void ToggleExcludeFromHeader(bool common)
        {
            if (_session == null || _headerMenuCol < 0 || _headerMenuCol >= _session.Columns.Count) return;
            string name = _session.Columns[_headerMenuCol].Name;
            List<string> list = _settings.GetExcludeList(common ? AppSettings.CommonKey : _session.TableName);
            if (list.Contains(name)) list.Remove(name);
            else list.Add(name);
            SaveSettings();
            ApplySettingsToSession();
            Recompare();
        }

        private void ShowColumnSettings()
        {
            if (_session == null)
            {
                MessageBox.Show(this, "先に左右のCSVを読み込んでください。", Text);
                return;
            }
            using (ColumnSettingsForm f = new ColumnSettingsForm(_session, _settings))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
            }
            SaveSettings();
            ApplySettingsToSession();
            Recompare();
        }

        private void ApplyNullToken(bool left)
        {
            if (_session == null) return;
            TextBox txt = left ? _txtNullLeft : _txtNullRight;
            string current = left ? _session.LeftNull : _session.RightNull;
            if (txt.Text == current) return;
            CsvDocument doc = left ? _session.Left : _session.Right;
            _settings.SetNullToken(Path.GetDirectoryName(doc.FilePath), txt.Text);
            SaveSettings();
            ApplySettingsToSession();
            Recompare();
        }

        private void ToggleOption(ToolStripMenuItem mi)
        {
            mi.Checked = !mi.Checked;
            _settings.EmptyEqualsNull = _miEmptyNull.Checked;
            _settings.IgnoreQuotes = _miIgnoreQuotes.Checked;
            SaveSettings();
            ApplySettingsToSession();
            Recompare();
        }

        private void SaveSettings()
        {
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "設定ファイルを保存できませんでした。\r\n" + ex.Message, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenSettingsFolder()
        {
            string dir = Path.GetDirectoryName(_settings.FilePath);
            if (Directory.Exists(dir)) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        // ================================================================ 保存・終了

        private bool SaveSide(bool left)
        {
            if (_session == null) return true;
            EndEditAll();
            CsvDocument doc = left ? _session.Left : _session.Right;
            try
            {
                doc.Save();
                _session.MarkSaved(left);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, doc.FileName + " を保存できませんでした。\r\n" + ex.Message, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            UpdateStatus();
            _lblDiff.Text = doc.FileName + " を保存しました（元のファイルは .bak に残しています）";
            return true;
        }

        private bool SaveAll()
        {
            if (_session == null) return true;
            EndEditAll();
            bool ok = true;
            if (_session.Left.Dirty) ok &= SaveSide(true);
            if (_session.Right.Dirty) ok &= SaveSide(false);
            return ok;
        }

        /// <summary>未保存の変更があれば保存するか確認する。続行してよければ true。</summary>
        private bool ConfirmDiscard()
        {
            if (_session == null) return true;
            EndEditAll();
            if (!_session.Dirty) return true;
            DialogResult r = MessageBox.Show(this, "保存していない変更があります。保存しますか？", Text,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return SaveAll();
            return true;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!ConfirmDiscard()) e.Cancel = true;
        }

        // ================================================================ キー操作

        /// <summary>実際にフォーカスのあるコントロール（SplitContainer などの中までたどる）。</summary>
        private Control FocusedControl()
        {
            Control c = ActiveControl;
            ContainerControl cc;
            while ((cc = c as ContainerControl) != null && cc.ActiveControl != null) c = cc.ActiveControl;
            return c;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool editingText = FocusedControl() is TextBoxBase
                || (_active != null && _active.IsCurrentCellInEditMode);
            switch (keyData)
            {
                case Keys.Alt | Keys.Right:
                    CopySelected(true);
                    return true;
                case Keys.Alt | Keys.Left:
                    CopySelected(false);
                    return true;
                case Keys.Alt | Keys.Down:
                    GoDiff(true);
                    return true;
                case Keys.Alt | Keys.Up:
                    GoDiff(false);
                    return true;
                case Keys.Control | Keys.S:
                    SaveAll();
                    return true;
                case Keys.Control | Keys.Z:
                    if (editingText) break;
                    UndoOnce();
                    return true;
                case Keys.F5:
                    Recompare();
                    return true;
                case Keys.Control | Keys.T:
                    ToggleTextMode();
                    return true;
                case Keys.Control | Keys.C:
                    if (editingText) break;
                    CopyToClipboard();
                    return true;
                case Keys.Control | Keys.X:
                    if (editingText) break;
                    CutToClipboard();
                    return true;
                case Keys.Control | Keys.V:
                    if (editingText) break;
                    PasteFromClipboard();
                    return true;
                case Keys.Control | Keys.Shift | Keys.V:
                    if (editingText) break;
                    InsertPasteFromClipboard();
                    return true;
                case Keys.Delete:
                    if (editingText) break;
                    DeleteSelection();
                    return true;
                case Keys.F1:
                    ShowHelp();
                    return true;
                case Keys.Escape:
                    if (editingText) break;
                    Close();
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ShowHelp()
        {
            MessageBox.Show(this,
                "【読み込み】左右のパス欄にCSVを指定（ドラッグ＆ドロップ可、2つ同時にドロップすると左右に入ります）\r\n" +
                "\r\n" +
                "【表示】\r\n" +
                "  黄色：内容が違うセル（# 列が黄色の行が変更行）\r\n" +
                "  ピンク：片側にしか無い行（反対側はグレーの空行）\r\n" +
                "  灰色の文字：比較しない列（[除外]）\r\n" +
                "  行ヘッダの色：黄＝変更行、ピンク＝片側のみ、灰＝行なし\r\n" +
                "\r\n" +
                "【操作】\r\n" +
                "  Alt+→ / Alt+←  カーソル行を反対側へコピー（片側だけの行は同じ側が続く分まとめて。複数行を選べばその行）\r\n" +
                "  Alt+↓ / Alt+↑  次 / 前の差分へ\r\n" +
                "  F2 または直接入力  セルを編集\r\n" +
                "  行ヘッダをクリック  行を選択（Shift / Ctrl で複数行）\r\n" +
                "  Ctrl+C / Ctrl+X / Ctrl+V  コピー / カット / 貼り付け（行を選んでグレーの空行に貼ると行を追加）\r\n" +
                "  Ctrl+Shift+V  挿入貼り付け（カーソル行の上に行を追加）　右クリックでも同じメニュー\r\n" +
                "  Delete  選択した行を削除（セル選択のときは値を空にする）\r\n" +
                "  Ctrl+Z  元に戻す　Ctrl+S  保存（初回は .bak を作成）　F5  比較し直す　Esc  閉じる\r\n" +
                "\r\n" +
                "【ソート＝ORDER BY】ヘッダをクリック（もう一度で降順）。Shift+クリックで複数列。\r\n" +
                "　　ヘッダ右クリックでも ORDER BY の追加・解除・昇順/降順を切り替えられます。今の ORDER BY はステータスバーに表示。\r\n" +
                "　　ソートした列の値が同じ行を「同じ行」として横に並べます（工場依存IDは外して指定）。\r\n" +
                "　　ソート未指定なら行差分＋一致割合（［比較］メニューで変更）で対応付けます。\r\n" +
                "【除外列】ヘッダを右クリック、または［比較］→［比較しない列の設定］。\r\n" +
                "【NULL表記】各パス欄の右に入力（フォルダ＝工場ごとに保存）。\r\n" +
                "【テキスト比較】Ctrl+T（［比較］メニュー）で、CSVとして解釈せず1行ずつ比較するモードに切り替え。\r\n" +
                "\r\n" +
                "ソート・除外列はテーブル（ファイル名）ごとに設定ファイルへ保存されます。\r\n" +
                "設定ファイル: " + _settings.FilePath,
                "操作方法", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
