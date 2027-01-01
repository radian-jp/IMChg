using IMChg.Common;
using System.Text.RegularExpressions;

namespace IMChg.Config;

/// <summary>
/// IMChg が作ったファイル（設定、変換結果、エラーの記録）の削除
/// </summary>
internal static partial class AppFiles
{
    /// <summary>IMChg とほかの RadianTools のアプリが共用する、親のフォルダの名前</summary>
    private const string SharedFolderName = "RadianTools";

    /// <summary>
    /// すべて削除する。利用者が置いたファイルは残し、フォルダは空になった場合だけ削除する
    /// </summary>
    /// <returns>削除できなかった理由</returns>
    public static List<string> DeleteAll(ConfigSerializer<AppConfig> config, string reportFolder, Logger logger)
    {
        var errors = new List<string>();
        if (Directory.Exists(reportFolder))
        {
            Try(() =>
            {
                foreach (var path in Directory.GetFiles(reportFolder).Where(x => ReportName().IsMatch(Path.GetFileName(x))))
                    Try(() => File.Delete(path));
            });
        }
        Try(config.DeleteFile);
        Try(logger.DeleteFiles);

        DeleteEmptyFolder(reportFolder);
        foreach (var folder in new[] { config.FilePath, logger.FilePath }.Select(Path.GetDirectoryName).OfType<string>())
        {
            DeleteEmptyFolder(folder);
            if (Path.GetDirectoryName(folder) is { } parent && Path.GetFileName(parent) == SharedFolderName)
                DeleteEmptyFolder(parent);
        }
        return errors;

        void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(ex.Message);
            }
        }

        // 中身が残っている場合や、エクスプローラーなどで開いている場合は、残してかまわない
        static void DeleteEmptyFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [GeneratedRegex(@"^IMChg_\d{8}_\d{6}\.html$", RegexOptions.IgnoreCase)]
    private static partial Regex ReportName();
}
