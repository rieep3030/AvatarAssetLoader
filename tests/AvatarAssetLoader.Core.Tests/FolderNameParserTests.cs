using AvatarAssetLoader.Core.Booth;

namespace AvatarAssetLoader.Core.Tests;

public class FolderNameParserTests
{
    [Theory]
    [InlineData("服_240229", "240229")]
    [InlineData("服_202412", "202412")]
    public void 日付らしい数字は選択候補にだけ残す(string name, string value)
    {
        var hint = FolderNameParser.Parse(name);
        Assert.Empty(hint.IdCandidates);
        Assert.Equal([int.Parse(value)], hint.OptionalIds);
        Assert.Equal("服", hint.SearchText);
    }

    [Theory]
    [InlineData("240229", "240229", "")]
    [InlineData("服_b240229", "240229", "服")]
    [InlineData("服_230229", "230229", "服")]
    [InlineData("衣装_2024-03-01_1.2.3 (1).zip", "", "衣装")]
    [InlineData("衣装 - コピー (2).7z", "", "衣装")]
    [InlineData("Dress - Copy.rar", "", "Dress")]
    [InlineData("1234567", "1234567", "")]
    [InlineData("12345678", "12345678", "")]
    [InlineData("12345", "12345", "")]
    [InlineData("b12345", "12345", "")]
    [InlineData("b2559783", "2559783", "")]
    [InlineData("b2559783_衣装名", "2559783", "衣装名")]
    [InlineData("1234567_衣装名", "1234567", "衣装名")]
    [InlineData("[1234567] 衣装名 v1.2", "1234567", "衣装名")]
    [InlineData("1234567_7654321_セット", "1234567,7654321", "セット")]
    [InlineData("○○ドレス_v1.2", "", "○○ドレス")]
    [InlineData("○○ドレス v1.0b", "", "○○ドレス")]
    [InlineData("○○ドレス_v1.0FullPack", "", "○○ドレス FullPack")]
    [InlineData("○○ドレス_20240131", "", "○○ドレス")]
    [InlineData("20240131", "", "")]
    [InlineData("衣装名_ver2.0.zip", "", "衣装名")]
    [InlineData("衣装12345", "", "衣装12345")]
    [InlineData("2023_Summer", "", "2023 Summer")]
    [InlineData("123456789", "", "123456789")]
    public void フォルダ名を分解する(string name, string ids, string text)
    {
        var hint = FolderNameParser.Parse(name);
        Assert.Equal(ids, string.Join(",", hint.IdCandidates));
        Assert.Equal(text, hint.SearchText);
    }
}
