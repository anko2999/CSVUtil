using System;
using System.Windows.Forms;

namespace CsvDiffMerge
{
    internal static class Program
    {
        /// <summary>
        /// 使い方: CsvDiffMerge.exe [左のフォルダ or CSV] [右のフォルダ or CSV]
        /// 引数なしならフォルダ選択画面から始まる。
        /// </summary>
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            AppSettings settings = AppSettings.Load();
            string left = args.Length >= 1 ? args[0] : null;
            string right = args.Length >= 2 ? args[1] : null;
            Application.Run(new FolderCompareForm(settings, left, right));
        }
    }
}
