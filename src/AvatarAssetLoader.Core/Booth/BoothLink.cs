using System.Globalization;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core.Booth;

/// <summary>BOOTHのURLと商品IDの変換。</summary>
public static partial class BoothLink
{
    /// <summary>商品ID、または商品ページのURLから商品IDを読む。どちらでもなければnull。</summary>
    public static int? ParseId(string text)
    {
        var value = text.Trim();
        if (!IdRegex().IsMatch(value))
        {
            if (!Uri.TryCreate(value.Contains("://") ? value : "https://" + value, UriKind.Absolute, out var url)) return null;
            if (url.Scheme is not ("https" or "http")) return null;
            // ショップごとのURL（https://ショップ名.booth.pm/items/ID）も受け付ける
            if (url.Host != "booth.pm" && !url.Host.EndsWith(".booth.pm", StringComparison.Ordinal)) return null;
            value = ItemPathRegex().Match(url.AbsolutePath).Groups["id"].Value;
        }
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    public static Uri ItemPage(int id) => new($"https://booth.pm/ja/items/{id}");

    /// <summary>ブラウザで開く検索結果のURL。</summary>
    public static Uri SearchPage(string words) => new($"https://booth.pm/ja/search/{Uri.EscapeDataString(words.Trim())}");

    /// <summary>「SampleDress」のようにつながった英語を、語ごとに分ける。</summary>
    public static string SplitWords(string words) => WordRegex().Replace(words, " ");

    /// <summary>名前が含まれるか。英数字とカタカナの名前は、別の単語の一部には一致させない。</summary>
    /// <param name="isSentence">文章か。「萌え」や「しおり」などに一致しないよう、短い漢字とひらがなの名前は、前後も見る。</param>
    public static bool ContainsName(string text, string name, bool isSentence = false)
    {
        if (name.Length == 0) return false;
        for (var i = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(name, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + name.Length;
            if (isSentence && name.Length <= 3 && name.All(c => c is >= 'ぁ' and <= 'ん' or >= '一' and <= '龠'))
            {
                if (i > 0 && char.IsLetterOrDigit(text[i - 1])) continue;
                if (end < text.Length && char.IsLetterOrDigit(text[end])
                    && !new[] { "対応", "用", "専用", "ちゃん" }.Any(x => text.AsSpan(end).StartsWith(x, StringComparison.Ordinal))) continue;
            }
            if (!(i > 0 && SameWord(text[i - 1], name[0])) && !(end < text.Length && SameWord(name[^1], text[end]))) return true;
        }
        return false;
    }

    // 漢字とひらがなは「マヌカ対応」のように続けて書くため区切れない。英数字とカタカナだけを見る
    private static bool SameWord(char a, char b) => (char.IsAsciiLetterOrDigit(a) && char.IsAsciiLetterOrDigit(b)) || (IsKatakana(a) && IsKatakana(b));
    private static bool IsKatakana(char c) => c is (>= 'ァ' and <= 'ヺ') or 'ー';

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordRegex();

    [GeneratedRegex("^[0-9]{1,8}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^(/[a-z]{2}(-[a-z]+)?)?/items/(?<id>[0-9]{1,8})/?$", RegexOptions.IgnoreCase)]
    private static partial Regex ItemPathRegex();
}
