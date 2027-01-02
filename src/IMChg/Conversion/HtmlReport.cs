using IMChg.Common;
using System.Net;
using System.Text;

namespace IMChg.Conversion;

/// <summary>
/// 変換結果を、ブラウザで見る 1 つの HTML ファイルにする
/// </summary>
internal static class HtmlReport
{
    private const string Head = """
        <!DOCTYPE html>
        <html lang="ja"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>IMChg 変換結果</title>
        <style>
        :root{color-scheme:light dark;--bg:#f5f6f8;--card:#fff;--text:#1d2126;--sub:#626b75;--line:#dfe3e8;--ok:#14804a;--skip:#8a6100;--bad:#c0293d;--bar:#1e7bcb}
        @media(prefers-color-scheme:dark){:root{--bg:#1b1c1e;--card:#27292c;--text:#e8eaed;--sub:#a2a9b1;--line:#3b3f44;--ok:#5cd69a;--skip:#e6b850;--bad:#ff8a8a;--bar:#4ca0e0}}
        *{box-sizing:border-box}body{margin:0 auto;padding:24px;max-width:1200px;background:var(--bg);color:var(--text);font:14px/1.6 "Yu Gothic UI","Meiryo",sans-serif}
        h1{font-size:22px;margin:0 0 4px}.sub{color:var(--sub)}.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:10px;margin:16px 0}
        .card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:10px 14px}.card b{display:block;font-size:20px}
        .bar{height:14px;border-radius:7px;background:var(--line);overflow:hidden;margin:4px 0 12px}.bar i{display:block;height:100%;background:var(--bar)}
        .note{background:var(--card);border-left:4px solid var(--bar);padding:8px 14px;margin:12px 0}.filter{margin:16px 0 8px}.filter label{margin-right:16px}
        details{background:var(--card);border:1px solid var(--line);border-radius:8px;margin:8px 0;content-visibility:auto;contain-intrinsic-size:auto 46px}
        summary{cursor:pointer;padding:10px 14px;overflow-wrap:anywhere}summary span{color:var(--sub);margin-left:8px}
        table{width:100%;border-collapse:collapse}th,td{padding:5px 14px;border-top:1px solid var(--line);text-align:left;overflow-wrap:anywhere}th{color:var(--sub);font-weight:normal}
        .n{text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}.c{color:var(--ok)}.s{color:var(--skip)}.f{color:var(--bad)}.p{color:var(--sub)}
        body.hc tr.rc,body.hs tr.rs,body.hf tr.rf,body.hp tr.rp{display:none}
        </style></head><body>
        """;

    private const string Script = """
        <script>document.querySelectorAll('.filter input').forEach(x=>x.onchange=()=>document.body.classList.toggle('h'+x.value,!x.checked))</script>
        </body></html>
        """;

    /// <param name="originals">変換前のファイルをどうしたか。まだ選んでいない場合は空</param>
    public static void Write(ConversionResult result, string path, string originals, List<(string Path, string Message)> originalErrors)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        Write(result, writer, originals, originalErrors);
    }

    internal static void Write(ConversionResult result, TextWriter writer, string originals, List<(string Path, string Message)> originalErrors)
    {
        var (before, after) = result.GetSizes();
        var (converted, notSmaller, skipped, failed, pending) = (result.Count(ItemStatus.Converted), result.Count(ItemStatus.NotSmaller),
            result.Count(ItemStatus.Skipped), result.Count(ItemStatus.Failed), result.Count(ItemStatus.Pending));
        var ratio = before > 0 ? after * 100.0 / before : 0;

        writer.Write(Head);
        writer.Write($"<h1>変換結果{(result.Canceled ? "（中断）" : "")}</h1>");
        writer.Write($"<div class=sub>{result.Started:yyyy/MM/dd HH:mm:ss} 開始、所要時間 {SizeText.Format(result.Elapsed)}、{result.Threads} スレッド</div><div class=cards>");
        Card("変換した画像", $"{converted:#,0} 件");
        Card("変換しなかった画像", $"{notSmaller + skipped:#,0} 件");
        if (result.Count(ItemStatus.Renamed) is > 0 and var renamed)
            Card("拡張子を揃えた画像", $"{renamed:#,0} 件");
        Card("失敗", $"{failed:#,0} 件");
        if (pending > 0)
            Card("未処理", $"{pending:#,0} 件");
        Card("削減したサイズ", SizeText.Format(before - after));
        writer.Write("</div>");
        if (before > 0)
        {
            writer.Write($"<div>変換したファイル: {SizeText.Format(before)} → {SizeText.Format(after)}（{ratio:0.0}%）</div>");
            writer.Write(FormattableString.Invariant($"<div class=bar><i style=\"width:{Math.Min(100, ratio):0.0}%\"></i></div>"));
        }
        if (originals.Length > 0)
            writer.Write($"<div class=note>{Encode(originals)}</div>");
        Errors("処理できなかったファイル", originalErrors);
        Errors("調べられなかったもの", result.Plan.Errors);

        writer.Write("<div class=filter>表示: <label><input type=checkbox value=c checked> 変換</label><label><input type=checkbox value=s checked> 対象外</label>" +
            "<label><input type=checkbox value=f checked> 失敗</label>" + (pending > 0 ? "<label><input type=checkbox value=p checked> 未処理</label>" : "") + "</div>");

        // 件数が多いと表示が重くなるため、失敗があるものだけを開いておく
        var openAll = result.Plan.ItemCount <= 500;
        foreach (var unit in result.Plan.Units)
        {
            var open = openAll || unit.Items.Any(x => x.Status == ItemStatus.Failed);
            writer.Write($"<details{(open ? " open" : "")}><summary><b>{Encode(unit.Path)}</b><span>{unit.Items.Count(x => x.Status == ItemStatus.Converted):#,0} / {unit.Items.Count:#,0} 件を変換");
            if (unit.IsArchive && unit.Status == ItemStatus.Converted)
                writer.Write($"、{SizeText.Format(unit.ArchiveSize)} → {SizeText.Format(unit.ArchiveOutputSize)}、出力: {Encode(Path.GetFileName(unit.ArchiveOutputPath))}");
            writer.Write("</span>");
            if (unit.Message.Length > 0)
                writer.Write($"<div class={(unit.Status == ItemStatus.Failed ? 'f' : 's')}>{Encode(unit.Message)}</div>");
            writer.Write("</summary><table><tr><th>変換前<th>変換後<th class=n>変換前のサイズ<th class=n>変換後のサイズ<th class=n>比率<th>結果</tr>");
            foreach (var item in unit.Items)
            {
                var (mark, text) = item.Status switch
                {
                    ItemStatus.Converted => ('c', "変換"),
                    ItemStatus.Renamed => ('c', "拡張子を変更"),
                    ItemStatus.NotSmaller => ('s', "サイズが減らない"),
                    ItemStatus.Skipped => ('s', "対象外"),
                    ItemStatus.Failed => ('f', "失敗"),
                    _ => ('p', "未処理")
                };
                var done = item.Status == ItemStatus.Converted;
                var outputName = item.Status is ItemStatus.Converted or ItemStatus.Renamed ? item.OutputName : "";
                var folder = unit.IsArchive && item.Scope.Folder.Length > unit.Path.Length ? item.Scope.Folder[(unit.Path.Length + 1)..] : "";
                writer.Write($"<tr class=r{mark}><td>{Encode(Path.Combine(folder, item.DisplayName))}<td>{Encode(outputName)}<td class=n>{(unit.IsDocument ? "" : SizeText.Format(item.Size))}");
                writer.Write($"<td class=n>{(done ? SizeText.Format(item.OutputSize) : "")}<td class=n>{(done && item.Size > 0 && !unit.IsDocument ? $"{item.OutputSize * 100.0 / item.Size:0.0}%" : "")}");
                var message = item.Message;
                if (item.UpdatesExisting && outputName.Length > 0)
                    message = unit.IsArchive || item.IsUpdated ? $"すでにあった {item.DefaultOutputName} を更新" : $"すでにある {item.DefaultOutputName} は、まだ更新していません";
                writer.Write($"<td><span class={mark}>{text}</span>{(message.Length > 0 ? "<br>" + Encode(message) : "")}</tr>");
            }
            writer.Write("</table></details>\n");
        }
        writer.Write(Script);

        void Card(string title, string value) => writer.Write($"<div class=card><span class=sub>{title}</span><b>{value}</b></div>");

        void Errors(string title, List<(string Path, string Message)> errors)
        {
            if (errors.Count == 0)
                return;
            writer.Write($"<details open><summary><b class=f>{title}</b><span>{errors.Count:#,0} 件</span></summary><table>");
            foreach (var (path, message) in errors)
                writer.Write($"<tr><td>{Encode(path)}<td class=f>{Encode(message)}</tr>");
            writer.Write("</table></details>");
        }
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
