using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace AvatarAssetLoader.Core.Tests;

public abstract class TempFolder : IDisposable
{
    protected string Root { get; } = Directory.CreateTempSubdirectory("assetloader-test-").FullName;
    protected virtual void BeforeDelete() { }

    public void Dispose()
    {
        BeforeDelete();
        Directory.Delete(Root, true);
        GC.SuppressFinalize(this);
    }

    protected static string FakeGuid(int n) => n.ToString("x32");

    /// <summary>contentがnullならフォルダ。</summary>
    protected string MakePackage(string name, params (int Guid, string Path, string? Content)[] assets) => MakePackage(name, "", assets);

    protected string MakePackage(string name, string prefix, params (int Guid, string Path, string? Content)[] assets)
    {
        var file = System.IO.Path.Combine(Root, name);
        using var tar = new TarWriter(new GZipStream(File.Create(file), CompressionLevel.Fastest), TarEntryFormat.Gnu);
        foreach (var (guid, path, content) in assets)
        {
            var dir = prefix + FakeGuid(guid);
            tar.WriteEntry(new GnuTarEntry(TarEntryType.Directory, dir + "/"));
            if (content is not null) Add($"{dir}/asset", content);
            Add($"{dir}/asset.meta", "guid: " + FakeGuid(guid));
            Add($"{dir}/pathname", path + "\n00");
        }
        return file;

        void Add(string entry, string text) =>
            tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, entry) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
    }
}
