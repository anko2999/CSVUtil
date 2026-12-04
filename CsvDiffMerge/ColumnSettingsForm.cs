using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CsvDiffMerge
{
    /// <summary>比較しない列の設定画面。このテーブル用と全テーブル共通を設定する。</summary>
    public sealed class ColumnSettingsForm : Form
    {
        private readonly CompareSession _session;
        private readonly AppSettings _settings;
        private readonly CheckedListBox _list;
        private readonly TextBox _txtCommon;

        public ColumnSettingsForm(CompareSession session, AppSettings settings)
        {
            _session = session;
            _settings = settings;

            Text = "比較しない列の設定";
            Size = new Size(460, 560);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            Font = new Font("Meiryo UI", 9F);

            Label lbl1 = new Label();
            lbl1.Text = "このテーブル（" + session.TableName + "）で比較しない列にチェック：";
            lbl1.Dock = DockStyle.Top;
            lbl1.Height = 24;
            lbl1.TextAlign = ContentAlignment.BottomLeft;

            _list = new CheckedListBox();
            _list.Dock = DockStyle.Fill;
            _list.CheckOnClick = true;
            _list.IntegralHeight = false;
            List<string> tableList = settings.GetExcludeList(session.TableName);
            foreach (ColumnInfo c in session.Columns)
            {
                if (_list.Items.Contains(c.Name)) continue;
                _list.Items.Add(c.Name, tableList.Contains(c.Name));
            }

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 110;

            Label lbl2 = new Label();
            lbl2.Text = "全テーブル共通で比較しない列（カンマ区切り。例: 更新日時,更新者）：";
            lbl2.Dock = DockStyle.Top;
            lbl2.Height = 24;
            lbl2.TextAlign = ContentAlignment.BottomLeft;

            _txtCommon = new TextBox();
            _txtCommon.Dock = DockStyle.Top;
            _txtCommon.Text = string.Join(",", settings.GetExcludeList(AppSettings.CommonKey));

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 40;
            Button cancel = new Button();
            cancel.Text = "キャンセル";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Width = 90;
            Button ok = new Button();
            ok.Text = "OK";
            ok.Width = 90;
            ok.Click += OnOk;
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            bottom.Controls.Add(buttons);
            bottom.Controls.Add(_txtCommon);
            bottom.Controls.Add(lbl2);

            Controls.Add(_list);
            Controls.Add(bottom);
            Controls.Add(lbl1);
            _list.BringToFront();

            AcceptButton = ok;
            CancelButton = cancel;
        }

        private void OnOk(object sender, EventArgs e)
        {
            List<string> tableList = _settings.GetExcludeList(_session.TableName);
            // このCSVに無い列の設定は残し、表示している列だけ入れ替える
            HashSet<string> shown = new HashSet<string>(_list.Items.Cast<string>());
            tableList.RemoveAll(x => shown.Contains(x));
            foreach (object o in _list.CheckedItems) tableList.Add((string)o);

            List<string> common = _settings.GetExcludeList(AppSettings.CommonKey);
            common.Clear();
            foreach (string s in _txtCommon.Text.Split(','))
            {
                string t = s.Trim();
                if (t.Length > 0 && !common.Contains(t)) common.Add(t);
            }

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
