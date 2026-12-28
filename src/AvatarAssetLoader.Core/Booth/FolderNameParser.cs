using System.Globalization;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core.Booth;

/// <summary>フォルダ名から読み取った、BOOTH照会用の手がかり。</summary>
public sealed record FolderNameHint(IReadOnlyList<int> IdCandidates, string SearchText)
{
    public IReadOnlyList<int> OptionalIds { get; init; } = [];
}

/// <summary>フォルダ名（またはzip名）を商品ID候補と検索語に分解する。</summary>
public static partial class FolderNameParser
{
    public static FolderNameHint Parse(string folderName)
    {
        var name = ExtensionRegex().Replace(folderName.Trim(), "");

        name = CopyRegex().Replace(name, "");
        name = SeparatedDateRegex().Replace(name, " ");

        // 5桁以下は年号や型番と区別できないため、名前全体がIDの形をしている場合だけ候補にする
        var regex = WholeIdRegex().IsMatch(name) ? WholeIdRegex() : EmbeddedIdRegex();

        var optional = new HashSet<int>();
        var matches = regex.Matches(name);
        if (regex != WholeIdRegex())
        {
            foreach (Match match in matches)
            {
                var digits = match.Groups["id"].Value;
                if (match.Value == digits && LooksLikeMonthOrDate(digits))
                    optional.Add(int.Parse(digits, CultureInfo.InvariantCulture));
            }
            foreach (Match match in matches)
                if (match.Value.Length > match.Groups["id"].Length)
                    optional.Remove(int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture));
        }
        var ids = matches
            .Select(m => m.Groups["id"].Value)
            .Where(v => !IsDate(v))
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture))
            .Where(id => id > 0 && !optional.Contains(id))
            .Distinct()
            .ToList();

        var text = regex.Replace(name, " ");
        text = BareVersionRegex().Replace(text, " ");
        text = VersionRegex().Replace(text, " ");
        text = SeparatorRegex().Replace(text, " ").Trim();

        return new FolderNameHint(ids, text) { OptionalIds = optional.ToArray() };
    }

    private static bool LooksLikeMonthOrDate(string value)
    {
        if (value.Length != 6) return false;
        var year = int.Parse(value[..4], CultureInfo.InvariantCulture);
        var month = int.Parse(value[4..], CultureInfo.InvariantCulture);
        if (year is >= 2010 and <= 2099 && month is >= 1 and <= 12) return true;
        return DateTime.TryParseExact("20" + value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year >= 2010 && date.Year <= DateTime.Today.Year + 1;
    }

    [GeneratedRegex(@"\s*(?:-\s*(?:コピー|Copy)(?:\s*\(\d{1,2}\))?|\(\d{1,2}\))$", RegexOptions.IgnoreCase)]
    private static partial Regex CopyRegex();

    [GeneratedRegex(@"(?<!\d)20\d\d[-_.]\d\d[-_.]\d\d(?!\d)")]
    private static partial Regex SeparatedDateRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9.])\d+(\.\d+){1,3}[a-z]?(?![A-Za-z0-9.])", RegexOptions.IgnoreCase)]
    private static partial Regex BareVersionRegex();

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

    [GeneratedRegex(@"(?<![A-Za-z])v(er)?\.?\s?[0-9]+([._][0-9]+)*([a-z](?![A-Za-z0-9]))?", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"[\s_\-\[\]()【】（）「」『』]+")]
    private static partial Regex SeparatorRegex();
}

/// <summary>名前から分けた、BOOTHの検索語とアバター名。</summary>
/// <param name="Avatars">名前に含まれていた、登録済みのアバター。</param>
public sealed record SearchHint(string Words, IReadOnlyList<string> Avatars);

/// <summary>
/// アバターの日本語名と英語名の対応。
/// BOOTHの検索は余分な語が付くと目的の商品が外れるため、検索の前に名前から除く。
/// </summary>
public sealed partial class AvatarNames
{
    // 表記はBOOTHの商品ページで確かめた。普通の語と紛らわしい名前（Milk、Mint、Saltなど）は入れない
    private static readonly string[] Known =
    [
        "しなの Shinano", "マヌカ Manuka", "ミルティナ Milltina Miltina", "桔梗 Kikyo", "セレスティア Selestia", "萌 Moe", "愛莉 Airi", "森羅 Shinra",
        "瑞希 Mizuki", "シフォン Chiffon", "ライム Lime", "ショコラ Chocolat", "カリン Karin", "ラスク Rusk", "プラム Plum", "ラムネ Ramune",
        "ルルネ Rurune", "まめひなた Mamehinata", "キプフェル Kipfel", "しお Sio", "まよ Mayo", "ミルフィ Milfy", "エク Eku", "シアン Cian",
        "真冬 Mafuyu", "マリシア Marycia", "狛乃 Komano", "真央 Mao", "ゆめか Yumeka", "ルミナ Lumina", "イチゴ Ichigo", "ラシューシャ Lasyusha",
        "輝夜 Kaguya", "アルエ Alué Alue", "ナナセ・ノワール NanaseNoir", "海咲 Misaki", "彼方 Kanata", "此方 Konata", "リナシータ Rinasciita", "ハオラン Haolan",
        "うささき Usasaki", "プラチナ Platinum", "ナユ Nayu", "くうた Kuuta", "フィオナ Fiona", "ソフィナ Sophina", "しらつめ Shiratsume", "みなほし Minahoshi",
        "しゅあん Shuan", "ラズリ Lazuli", "りりか Ririka", "クマリ Kumaly", "墨惺 Bokusei", "Lapwing",
    ];

    // 内容の種類や使う環境を表す語。商品名には含まれないことが多い
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "FullPack", "FullPackage", "FullSet", "フルパック", "フルセット", "VRChat", "VRC", "PC", "Quest", "MA", "ModularAvatar", "for", "対応", "専用", "用",
    };

    private readonly Dictionary<string, HashSet<string>> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _registered = [];

    /// <param name="registered">登録済みのアバターの名前と、その商品名。商品名に別の表記があれば使う。</param>
    public AvatarNames(IEnumerable<(string Name, string? Title)> registered)
    {
        foreach (var line in Known) Link(line.Split(' '));
        var entries = registered.ToArray();
        var reserved = entries.Select(e => Squash(e.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, title) in entries)
        {
            _registered.Add(name);
            Link([name]);
            if (title is null || FindOtherName(name, title) is not { } other) continue;
            var key = Squash(other);
            if (reserved.Contains(key) || _groups.ContainsKey(key)) continue;
            // 登録名同士を、商品名から推測した別名で結合しない
            var group = _groups[Squash(name)];
            group.Add(other);
            _groups[key] = group;
        }
    }

    /// <summary>同じアバターを指す表記。名前そのものを含む。</summary>
    public IEnumerable<string> Aliases(string name) => _groups.TryGetValue(Squash(name), out var group) ? group : [name];

    /// <summary>「マヌカ非対応」「マヌカ、しなのは非対応」「非対応：マヌカ」のように、対応しないと書かれているか。</summary>
    public bool IsUnsupported(string text, string name)
    {
        if (!Regex.IsMatch(text, "[非未]対応|対応[外しで]")) return false; // ほとんどの商品はここで終わる
        var target = Any(Aliases(name));
        // 並記はアバター名だけに限る。「マヌカ、Quest非対応」のように、ほかのものが非対応の場合があるため
        var any = Any(_groups.Values.SelectMany(g => g).Distinct());
        var after = $"{target}(?:[（(]{any}[）)])?(?:ちゃん)?[」』】]*(?:[ 　]*(?:[、,・/／&＆と]|や|および|及び)[ 　]*[「『【]?{any}(?:[（(]{any}[）)])?(?:ちゃん)?[」』】]*)*"
            + "[ 　]*(?:には|は|に|も|が|[（(:：])?[ 　]*(?:(?:非対応|未対応|対応外)(?!の?アバター|[ 　]*[:：])|対応(?:して(?:い|おり)?|でき|し)(?:ません|ない))";
        // 「【Quest 非対応】マヌカ」を見出しと取り違えないよう、文や行の初めか、アバター名の後だけを見る
        var heading = $@"(?:(?:^|[\r\n。【■□●○◆◇※★☆▼]|{any}[、,/／|｜]?)[ 　・]*[非未]対応(?:の?アバター)?|(?<![\p{{L}}\p{{N}}])[非未]対応の?アバター)[ 　]*[:：】]"
            + $@"[^。\r\n:：【対用]*?{target}(?![^。\r\n:：【]*(?:以外|除)|[^。\r\n:：【、,・/／ 　]*(?:対応|用|向け))";
        try
        {
            return Regex.IsMatch(text, $"{after}|{heading}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (RegexMatchTimeoutException)
        {
            return false; // 調べきれない文章で画面を止めない
        }

        // 英数字とカタカナの名前は、別の単語の一部には一致させない
        static string Any(IEnumerable<string> names) => $"(?:{string.Join('|', names.Where(n => n.Length > 0).OrderByDescending(n => n.Length).Select(n => $"{Edge(n[0], "<!")}{Regex.Escape(n)}{Edge(n[^1], "!")}"))})";
        static string Edge(char c, string not) => char.IsAsciiLetterOrDigit(c) ? $"(?{not}[A-Za-z0-9])" : c is (>= 'ァ' and <= 'ヺ') or 'ー' ? $"(?{not}[ァ-ヺー])" : "";
    }

    /// <summary>検索に使う語と、アバター名を分ける。除くと何も残らない場合は、除かない。</summary>
    public SearchHint Split(string text)
    {
        // 「SampleDressFullPack」のようにつながった語も、部分ごとに調べる
        var parts = text.Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(w => BoothLink.SplitWords(w).Split(' ').Select((t, i) => (Text: t, IsStart: i == 0))).ToList();

        parts = Remove(parts, Generic.Contains);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        parts = Remove(parts, t =>
        {
            if (!_groups.TryGetValue(t, out var group)) return false;
            found.UnionWith(group);
            return true;
        });

        var words = string.Concat(parts.Select((p, i) => i > 0 && p.IsStart ? " " + p.Text : p.Text));
        return new SearchHint(words, _registered.Where(found.Contains).ToList());
    }

    private static List<(string Text, bool IsStart)> Remove(List<(string Text, bool IsStart)> parts, Func<string, bool> isTarget)
    {
        var rest = new List<(string Text, bool IsStart)>();
        for (var i = 0; i < parts.Count;)
        {
            // 「Full Pack」のように分かれた語は、つなげて調べる
            var length = Enumerable.Range(1, Math.Min(3, parts.Count - i)).Reverse()
                .FirstOrDefault(n => IsMatch(string.Concat(parts.Skip(i).Take(n).Select(p => p.Text))));
            if (length == 0) rest.Add(parts[i++]);
            else
            {
                i += length;
                // 前の語とつながらないように、次の語を区切る
                if (i < parts.Count) parts[i] = (parts[i].Text, true);
            }
        }
        return rest.Count == 0 ? parts : rest;

        bool IsMatch(string t) => isTarget(t) || (SuffixRegex().Match(t) is { Success: true } m && isTarget(t[..m.Index]));
    }

    private void Link(IReadOnlyList<string> names)
    {
        var group = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            group.Add(name);
            if (_groups.TryGetValue(Squash(name), out var existing)) group.UnionWith(existing);
        }
        foreach (var name in group) _groups[Squash(name)] = group;
    }

    /// <summary>「マヌカ - Manuka」のような商品名から、隣にある別の表記を読む。</summary>
    private static string? FindOtherName(string name, string title)
    {
        if (title.Length > 512 || string.IsNullOrWhiteSpace(name)) return null;
        var i = title.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var isEnglish = name.All(char.IsAscii);
        var after = (isEnglish ? JapaneseAfterRegex() : EnglishAfterRegex()).Match(title[(i + name.Length)..]);
        var before = (isEnglish ? JapaneseBeforeRegex() : EnglishBeforeRegex()).Match(title[..i]);
        return new[] { after, before }.Where(m => m.Success).Select(m => m.Groups[1].Value).FirstOrDefault(v => v.Length <= 48 && !Generic.Contains(v) && !NotNameRegex().IsMatch(v));
    }

    private static string Squash(string name) => name.Replace(" ", "").Replace("　", "");

    private const string Gap = @"[\s\-/／〈〉（）()「」『』:：]*";
    private const string GapBefore = @"[\s\-/／〈〉（）()」』:：]*"; // 「の前は、「ケモノ「Minato」」のように種類を表す語が多い
    private const string End = @"(?=$|[-/／〉）)」』:：]|\s+(?:[-/／]|オリジナル|ver))";

    [GeneratedRegex("(用|対応|専用)$")]
    private static partial Regex SuffixRegex();

    [GeneratedRegex("^" + Gap + "([A-Za-z]{3,})" + End, RegexOptions.IgnoreCase)]
    private static partial Regex EnglishAfterRegex();

    [GeneratedRegex("(?<![A-Za-z0-9])([A-Za-z]{3,})" + GapBefore + "$")]
    private static partial Regex EnglishBeforeRegex();

    [GeneratedRegex("^" + Gap + "([ぁ-んァ-ヶー一-龠]{2,})" + End, RegexOptions.IgnoreCase)]
    private static partial Regex JapaneseAfterRegex();

    [GeneratedRegex("([ぁ-んァ-ヶー一-龠]{2,})" + GapBefore + "$")]
    private static partial Regex JapaneseBeforeRegex();

    [GeneratedRegex("^(ver|version|original|free|sale|off|model|avatar|vrchat|vrc|vrm|vroid|blender|quest|unity|the|and|for|character|body|outfit|costume|dress|physbone|full|set|pack|clothes|clothing|shop)$|キャラクター|素体|衣装|オリジナル|モデル|アバター|無料|対応|公式", RegexOptions.IgnoreCase)]
    private static partial Regex NotNameRegex();
}
