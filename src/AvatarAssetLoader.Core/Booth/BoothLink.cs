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

    [GeneratedRegex("^[0-9]{1,8}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^(/[a-z]{2}(-[a-z]+)?)?/items/(?<id>[0-9]{1,8})/?$", RegexOptions.IgnoreCase)]
    private static partial Regex ItemPathRegex();
}
