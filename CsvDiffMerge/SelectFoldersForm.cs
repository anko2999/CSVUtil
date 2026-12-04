using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace CsvDiffMerge
{
    /// <summary>
    /// 起動時の「フォルダーまたはファイルの選択」画面（WinMergeの［開く］画面と同じ形）。
    /// 左右のフォルダ（またはCSVファイル）を選んで［比較］。
    /// </summary>
    public sealed class SelectFoldersForm : Form
    {
        private readonly AppSettings _settings;
        private readonly ComboBox _cmbLeft;
        private readonly ComboBox _cmbRight;

        public string LeftPath
        {
            get { return Clean(_cmbLeft.Text); }
        }

        public string RightPath
        {
            get { return Clean(_cmbRight.Text); }
        }

        public SelectFoldersForm(AppSettings settings, string left, string right)
        {
            _settings = settings;
            Text = "フォルダーまたはファイルの選択";
            Font = new Font("Meiryo UI", 9F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 150);
            ShowInTaskbar = false;

            _cmbLeft = MakeCombo(settings.RecentLeft, left, 14);
            _cmbRight = MakeCombo(settings.RecentRight, right, 58);

            Controls.Add(MakeLabel("左(&L):", 18));
            Controls.Add(_cmbLeft);
            Controls.Add(MakeBrowse(_cmbLeft, 13));
            Controls.Add(MakeLabel("右(&R):", 62));
            Controls.Add(_cmbRight);
            Controls.Add(MakeBrowse(_cmbRight, 57));

            Button ok = new Button();
            ok.Text = "比較(&C)";
            ok.SetBounds(430, 108, 95, 30);
            ok.Click += OnOk;
            Button cancel = new Button();
            cancel.Text = "キャンセル";
            cancel.SetBounds(533, 108, 95, 30);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;

            Label hint = new Label();
            hint.Text = "フォルダかCSVファイルをドラッグ＆ドロップできます";
            hint.ForeColor = Color.DimGray;
            hint.SetBounds(12, 114, 400, 20);
            Controls.Add(hint);
        }

        private static string Clean(string s)
        {
            return (s ?? "").Trim().Trim('"');
        }

        private static Label MakeLabel(string text, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(12, y, 50, 20);
            return l;
        }

        private ComboBox MakeCombo(System.Collections.Generic.List<string> history, string initial, int y)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDown;
            c.SetBounds(64, y, 470, 24);
            foreach (string h in history) c.Items.Add(h);
            if (!string.IsNullOrEmpty(initial)) c.Text = initial;
            else if (c.Items.Count > 0) c.SelectedIndex = 0;
            c.AllowDrop = true;
            c.DragEnter += delegate(object s, DragEventArgs e)
            {
                e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            c.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length == 0) return;
                if (files.Length >= 2)
                {
                    _cmbLeft.Text = files[0];
                    _cmbRight.Text = files[1];
                }
                else
                {
                    c.Text = files[0];
                }
            };
            return c;
        }

        private Button MakeBrowse(ComboBox target, int y)
        {
            Button b = new Button();
            b.Text = "参照...";
            b.SetBounds(542, y, 86, 26);
            b.Click += delegate
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "比較するフォルダを選んでください";
                    string cur = Clean(target.Text);
                    if (Directory.Exists(cur)) dlg.SelectedPath = cur;
                    if (dlg.ShowDialog(this) == DialogResult.OK) target.Text = dlg.SelectedPath;
                }
            };
            return b;
        }

        private void OnOk(object sender, EventArgs e)
        {
            string l = LeftPath, r = RightPath;
            bool dirs = Directory.Exists(l) && Directory.Exists(r);
            bool files = File.Exists(l) && File.Exists(r);
            if (!dirs && !files)
            {
                MessageBox.Show(this, "左右とも存在するフォルダ（または左右ともCSVファイル）を指定してください。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
