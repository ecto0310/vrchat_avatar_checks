using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AvatarChecks
{
    /// <summary>検査ログから倍率ごとに切り替えられる撮影結果の一覧を生成します。</summary>
    public static class Gallery
    {
        /// <summary>直近の検査フォルダーから HTML を再生成し、ブラウザーで開きます。</summary>
        [MenuItem("Tools/Avatar Checks/Open latest report")]
        static void Open()
        {
            const string root = "Logs/AvatarChecks";
            var path = Directory.Exists(root)
                ? Directory
                    .GetDirectories(root)
                    .Where(p => File.Exists(p + "/report.tsv"))
                    .OrderByDescending(p => p)
                    .FirstOrDefault()
                : null;
            if (path == null)
            {
                Debug.LogWarning("Run Avatar Checks first.");
                return;
            }
            Application.OpenURL(new Uri(Path.GetFullPath(Write(path))).AbsoluteUri);
        }

        /// <summary>検査結果と姿勢別の画像をまとめた index.html を保存します。</summary>
        /// <param name="folder">report.tsv と status.txt を含む検査フォルダー。</param>
        /// <returns>生成した HTML ファイルのパス。</returns>
        public static string Write(string folder)
        {
            var lines = File.ReadAllLines(folder + "/report.tsv");
            bool play = lines.First().Contains("Moving clothing");
            var rows = lines.Skip(1).Select(s => s.Split('\t')).Where(a => a.Length == 4).ToArray();
            var status = File.ReadAllLines(folder + "/status.txt");
            var html = CreateHeader(play, status, rows);
            foreach (var group in rows.GroupBy(a => (path: a[0], scale: a[1])))
                AppendGroup(html, group, rows[0][1], status, play);

            var file = folder + "/index.html";
            File.WriteAllText(file, html.Append("</html>").ToString());
            return file;
        }

        /// <summary>検査モードに応じた説明と倍率の選択欄を生成します。</summary>
        /// <param name="play">Play Mode の測定結果なら true。</param>
        /// <param name="status">検査の進行状況と各倍率の結果を含む行。</param>
        /// <param name="rows">ヘッダーを除いた4列の測定結果。</param>
        /// <returns>各 Prefab の結果を追記するための HTML バッファ。</returns>
        static StringBuilder CreateHeader(bool play, string[] status, string[][] rows)
        {
            var html = new StringBuilder(
                @"<!doctype html><html lang='ja'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>Avatar Checks</title><style>
body{background:#111824;color:#ecf2fd;font:15px/1.6 system-ui;margin:3vw}
h1{margin:0}p{color:#b9c6dc}section{margin:28px 0}
div{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(210px,100%),1fr));gap:8px}
img{width:100%;display:block;border-radius:6px}
a{color:#a7dafa;text-decoration:none}a:hover{text-decoration:underline}
select{background:#283549;color:white;padding:6px 16px;border-radius:4px}small{color:#b9c6dc}
</style><h1>Avatar Checks</h1>
<p>衣装と交差した素体の三角形数を表示しています。画像を選ぶと拡大できます。<br>
PhysBoneの揺れや衝突は反映されません。数値は目視確認の目安です。</p>
倍率 <select onchange=""document.querySelectorAll('section').forEach(s=>s.hidden=this.value!='all'&&s.dataset.scale!=this.value)"">"
            );
            string summary = status.LastOrDefault(s => s.StartsWith("Finished")) ?? "未完了";
            html.Replace(
                "</h1>",
                "</h1><strong>"
                    + (play ? "Play Mode" : "Edit Mode")
                    + " ・ "
                    + WebUtility.HtmlEncode(summary)
                    + "</strong>"
            );
            if (play)
                html.Replace(
                        "衣装と交差した素体の三角形数を表示しています。",
                        "Play Mode で静止時から身長の2%以上動いた衣装頂点の割合です。"
                    )
                    .Replace(
                        "PhysBoneの揺れや衝突は反映されません。数値は目視確認の目安です。",
                        "静止以外で10%未満は追従不足の疑いがあります。実行結果も確認してください。"
                    );
            foreach (var scale in rows.Select(a => a[1]).Distinct())
                html.Append("<option>" + WebUtility.HtmlEncode(scale) + "</option>");
            html.Append(
                "<option value='all'>すべて</option></select>　<a href='status.txt'>実行結果</a>　<a href='report.tsv'>TSV</a>"
            );
            return html;
        }

        /// <summary>1つの Prefab と倍率に対応する判定と画像を追記します。</summary>
        /// <param name="html">出力先の HTML バッファ。</param>
        /// <param name="group">同じパスと倍率の結果行。</param>
        /// <param name="firstScale">初期表示する倍率。</param>
        /// <param name="status">検査の進行状況と各倍率の結果を含む行。</param>
        /// <param name="play">Play Mode の測定結果なら true。</param>
        static void AppendGroup(
            StringBuilder html,
            IGrouping<(string path, string scale), string[]> group,
            string firstScale,
            string[] status,
            bool play
        )
        {
            var name = Path.GetFileNameWithoutExtension(group.Key.path);
            var id = AssetDatabase.AssetPathToGUID(group.Key.path);
            if (id.Length < 6)
                return;
            var scale = WebUtility.HtmlEncode(group.Key.scale);
            var hide = group.Key.scale == firstScale ? "" : " hidden";
            var key = group.Key.path + "\t" + group.Key.scale + "\t";
            var result = status.FirstOrDefault(s => s.StartsWith(key))?.Substring(key.Length)
                ?? "未完了";
            var color = result == "OK" ? "#96e9c8" : "#ff9d95";
            html.Append(
                $"<section data-scale='{scale}'{hide}><h2>{WebUtility.HtmlEncode(name)}　<small>×{scale}</small></h2>"
            );
            html.Append($"<b style='color:{color}'>{WebUtility.HtmlEncode(result)}</b>");
            var clothKey = "Cloth\t" + key;
            var cloth = status.FirstOrDefault(s => s.StartsWith(clothKey));
            if (play && cloth != null)
                html.Append("　" + WebUtility.HtmlEncode(cloth.Substring(clothKey.Length)));
            html.Append("<div>");
            foreach (var row in group)
                AppendPose(html, name, id, row, play);
            html.Append("</div></section>");
        }

        /// <summary>1つの姿勢について画像へのリンク、姿勢名、測定値を追記します。</summary>
        /// <param name="html">出力先の HTML バッファ。</param>
        /// <param name="name">Prefab のファイル名（拡張子なし）。</param>
        /// <param name="id">Prefab のアセット GUID。</param>
        /// <param name="row">パス、倍率、姿勢、測定値の順に並んだ結果行。</param>
        /// <param name="play">Play Mode の測定結果なら true。</param>
        static void AppendPose(StringBuilder html, string name, string id, string[] row, bool play)
        {
            var src = Uri.EscapeDataString($"{name}-{id.Substring(0, 6)}-{row[1]}-{row[2]}.png");
            var caption = row[2] switch
            {
                "rest" => "静止",
                "walk_forward" => "歩行",
                "run_forward" => "走行",
                "crouch_still" => "しゃがみ",
                "sit" => "着座",
                _ => WebUtility.HtmlEncode(row[2]),
            };
            var hits = row[3] == "-1" ? "判定対象なし" : WebUtility.HtmlEncode(row[3]);
            html.Append(
                $"<a href='{src}'><img alt='{caption}' src='{src}'>{caption}　{hits}{(play ? "%" : "")}</a>"
            );
        }
    }
}
