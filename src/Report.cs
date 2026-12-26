using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows.Forms;

namespace Lighter
{
    /// <summary>All entries of the first three tabs as a table: for a spreadsheet (CSV) or to read and print (HTML).</summary>
    static class Report
    {
        public static void Ask(IHost host)
        {
            if (!Inventory.Loaded) { host.ShowToast(L.T("Списки ещё читаются", "The lists are still being read"), ToastKind.Info); return; }
            string path;
            using (var d = new SaveFileDialog
            {
                Title = L.T("Сохранить отчёт", "Save the report"),
                Filter = L.T("Веб-страница (*.html)|*.html|Таблица CSV (*.csv)|*.csv", "Web page (*.html)|*.html|CSV table (*.csv)|*.csv"),
                FileName = "Lighter " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DefaultExt = "html",
                AddExtension = true,
                RestoreDirectory = true,
            })
            {
                if (d.ShowDialog(host.Window) != DialogResult.OK) return;
                path = d.FileName;
            }
            try
            {
                File.WriteAllText(path, path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? Csv() : Html(), new UTF8Encoding(true));
                host.ShowToast(L.T("Отчёт сохранён: ", "Report saved: ") + Path.GetFileName(path), ToastKind.Success);
            }
            catch (Exception ex) { host.ShowToast(L.T("Не удалось сохранить: ", "Could not save: ") + ex.Message, ToastKind.Error); }
        }

        static string[] Head
        {
            get
            {
                return new[] { L.T("Где", "Where"), L.T("Имя", "Name"), L.T("Состояние", "State"), L.T("Издатель", "Publisher"), L.T("Влияние", "Impact"),
                    L.T("Пользователь", "User"), L.T("Команда", "Command"), L.T("Файл", "File"), L.T("Место записи", "Location") };
            }
        }

        static string[] Cells(AutorunItem it)
        {
            string where = it.Kind == SourceKind.Task ? L.T("Планировщик", "Scheduler") : it.Kind == SourceKind.Service ? L.T("Службы", "Services") : L.T("Автозагрузка", "Startup");
            return new[] { where, it.Name, it.StateText, it.PublisherText, it.Enabled && it.Impact != null ? it.Impact.Text : "", it.UserName, it.Command, it.SignPath, it.Location };
        }

        static IEnumerable<AutorunItem> Items
        {
            get
            {
                var cmp = StringComparer.CurrentCultureIgnoreCase;
                return Inventory.Startup.OrderBy(i => i.Name, cmp).Concat(Inventory.Tasks.OrderBy(i => i.Name, cmp)).Concat(Inventory.Services.OrderBy(i => i.Name, cmp));
            }
        }

        internal static string Csv()
        {
            // Spreadsheets split by the separator of the Windows region.
            string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
            Func<string, string> cell = s =>
            {
                s = s ?? "";
                // A command that begins like a formula would be computed when the table is opened.
                if (s.Length > 0 && "=+-@\t\r".IndexOf(s[0]) >= 0) s = "'" + s;
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            };
            var sb = new StringBuilder();
            foreach (var row in new[] { Head }.Concat(Items.Select(Cells))) sb.Append(string.Join(sep, row.Select(cell))).Append("\r\n");
            return sb.ToString();
        }

        internal static string Html()
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"").Append(L.En ? "en" : "ru").Append("\"><meta charset=\"utf-8\"><title>Lighter</title><style>")
              .Append("body{font:14px 'Segoe UI',sans-serif;margin:24px;color:#1f2328}h1{font-size:20px}table{border-collapse:collapse;width:100%}")
              .Append("th,td{text-align:left;vertical-align:top;padding:6px 10px;border-bottom:1px solid #d9dce2;word-break:break-word}th{color:#545c69}")
              .Append(".off td{color:#545c69}.bad td:nth-child(4){color:#9f4a06}</style><h1>Lighter · ").Append(DateTime.Now.ToString("g", L.Culture)).Append("</h1><table><tr>");
            foreach (string h in Head) sb.Append("<th>").Append(WebUtility.HtmlEncode(h)).Append("</th>");
            sb.Append("</tr>\r\n");
            foreach (var it in Items)
            {
                sb.Append("<tr class=\"").Append(it.Enabled ? "" : "off ").Append(it.Unsigned || !it.FileExists ? "bad" : "").Append("\">");
                foreach (string c in Cells(it)) sb.Append("<td>").Append(WebUtility.HtmlEncode(c ?? "")).Append("</td>");
                sb.Append("</tr>\r\n");
            }
            return sb.Append("</table></html>").ToString();
        }
    }
}
