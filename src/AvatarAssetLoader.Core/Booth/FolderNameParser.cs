using System.Globalization;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core.Booth;

/// <summary>フォルダ名から読み取った、BOOTH照会用の手がかり。</summary>
public sealed record FolderNameHint(IReadOnlyList<int> IdCandidates, string SearchText);

/// <summary>フォルダ名（またはzip名）を商品ID候補と検索語に分解する。</summary>
public static partial class FolderNameParser
{
    public static FolderNameHint Parse(string folderName)
    {
        var name = ExtensionRegex().Replace(folderName.Trim(), "");

        // 5桁以下は年号や型番と区別できないため、名前全体がIDの形をしている場合だけ候補にする
        var regex = WholeIdRegex().IsMatch(name) ? WholeIdRegex() : EmbeddedIdRegex();

        var ids = regex.Matches(name)
            .Select(m => m.Groups["id"].Value)
            .Where(v => !IsDate(v))
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();

        var text = regex.Replace(name, " ");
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

    // 「1234567」「b1234567」のように、名前がIDだけの場合
    [GeneratedRegex(@"^b?(?<id>[0-9]{1,8})$", RegexOptions.IgnoreCase)]
    private static partial Regex WholeIdRegex();

    [GeneratedRegex(@"((?<![A-Za-z0-9.])b)?(?<![0-9.])(?<id>[0-9]{6,8})(?![0-9.])", RegexOptions.IgnoreCase)]
    private static partial Regex EmbeddedIdRegex();

    [GeneratedRegex(@"(?<![A-Za-z])v(er)?\.?\s?[0-9]+([._][0-9]+)*", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"[\s_\-\[\]()【】（）「」『』]+")]
    private static partial Regex SeparatorRegex();
}
