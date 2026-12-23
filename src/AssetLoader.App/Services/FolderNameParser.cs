using System.Globalization;
using System.Text.RegularExpressions;

namespace AssetLoader.Services;

/// <summary>フォルダ名から読み取った、BOOTH照会用の手がかり。</summary>
public sealed record FolderNameHint(IReadOnlyList<int> IdCandidates, string SearchText);

/// <summary>フォルダ名（またはzip名）を商品ID候補と検索語に分解する。</summary>
public static partial class FolderNameParser
{
    public static FolderNameHint Parse(string folderName)
    {
        var name = ExtensionRegex().Replace(folderName.Trim(), "");

        var ids = IdRegex().Matches(name)
            .Select(m => m.Value)
            .Where(v => !IsDate(v))
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();

        var text = IdRegex().Replace(name, " ");
        text = VersionRegex().Replace(text, " ");
        text = SeparatorRegex().Replace(text, " ").Trim();

        return new FolderNameHint(ids, text);
    }

    // 20240131 のような日付を商品IDと誤認しないための除外
    private static bool IsDate(string value) =>
        DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        && date.Year is >= 2010 and <= 2099;

    [GeneratedRegex(@"\.(zip|rar|7z|unitypackage)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtensionRegex();

    [GeneratedRegex(@"(?<![0-9.])[0-9]{6,8}(?![0-9.])")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"(?<![A-Za-z])v(er)?\.?\s?[0-9]+([._][0-9]+)*", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"[\s_\-\[\]()【】（）「」『』]+")]
    private static partial Regex SeparatorRegex();
}
