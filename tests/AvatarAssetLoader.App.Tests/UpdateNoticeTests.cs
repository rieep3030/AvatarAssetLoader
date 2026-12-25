using System.Text.Json;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.ViewModels;

namespace AvatarAssetLoader.AppTests;

public class UpdateNoticeTests : AppTest
{
    private sealed class Server : HttpMessageHandler
    {
        public bool Available { get; set; } = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var stable = Available ? new
            {
                version = "0.9.0",
                url = $"{Updater.ReleasesUrl}/download/v0.9.0/AvatarAssetLoader-v0.9.0-setup-offline.exe",
                sha256 = new string('a', 64)
            } : null;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(JsonSerializer.Serialize(new { stable })) });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task 前回の結果を新しい通知より先に表示する(bool failed) => OnUi(async () =>
    {
        var settings = Path.Combine(Root, "settings.json");
        new UpdateSettings { LastVersion = failed ? "0.8.0" : "0.7.0", Pending = failed ? "0.8.1" : null }.Save(settings);
        var busy = true;
        using var vm = new UpdateViewModel(new Updater(Root, handler: new Server()), settings, "0.8.0", true,
            Shell, Log, () => busy, () => false);
        await vm.StartAsync(true);
        Assert.False(vm.IsOpen);
        busy = false;
        vm.ShowWaiting();
        Assert.True(vm.IsOpen);
        Assert.Equal(failed ? UpdateStep.Failed : UpdateStep.Done, vm.Step);
        Assert.Contains(failed ? "できません" : "完了", vm.Heading);
        vm.CloseCommand.Execute(null);
        Assert.True(vm.IsOpen && vm.IsFound);
        vm.CloseCommand.Execute(null);
        Assert.False(vm.IsOpen);
    });

    [Fact]
    public Task 再確認で最新版なら古い通知を出さない() => OnUi(async () =>
    {
        var server = new Server();
        var busy = true;
        using var vm = new UpdateViewModel(new Updater(Root, handler: server), Path.Combine(Root, "settings.json"),
            "0.8.0", true, Shell, Log, () => busy, () => false);
        await vm.StartAsync(false);
        Assert.False(vm.IsOpen);
        server.Available = false;
        await vm.CheckCommand.ExecuteAsync(null);
        busy = false;
        vm.ShowWaiting();
        Assert.False(vm.IsOpen);
    });
}
