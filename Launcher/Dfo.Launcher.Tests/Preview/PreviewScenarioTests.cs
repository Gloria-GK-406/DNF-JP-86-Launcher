using Bunit;
using Dfo.Launcher.Components;
using Dfo.Launcher.Preview;
using Dfo.Launcher.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Launcher.Tests.Preview;

/// <summary><c>--preview</c> 的每个场景都用真实界面渲染，确认能起来、不抛异常，并且显示该场景应有的状态。</summary>
public sealed class PreviewScenarioTests
{
    [Theory]
    [InlineData("ready", "服务器正常", "游戏已是最新", "开始游戏")]
    [InlineData("update", "服务器正常", "发现新版本 0.2.13", "更新")]
    [InlineData("downloading", "服务器正常", "正在下载 0.2.13", "暂停")]
    [InlineData("offline", "无法连接", "无法连接服务器", "开始游戏")]
    [InlineData("banner", "服务器正常", "游戏已是最新", "开始游戏")]
    [InlineData("maintenance", "维护中", "服务器维护中", "开始游戏")]
    [InlineData("pvf", "服务器不可用", "服务器数据与客户端版本不一致，暂时无法登录", "开始游戏")]
    [InlineData("repair", "服务器正常", "没有找到版本信息", "重建版本信息")]
    [InlineData("largerepair", "服务器正常", "没有找到版本信息", "重建版本信息")]
    [InlineData("largeupdate", "服务器正常", "请从网盘下载完整客户端", "无法开始游戏")]
    [InlineData("notgame", "服务器正常", "当前目录不是游戏客户端", "无法开始游戏")]
    public void Every_scenario_renders_its_state(string scenario, string capsule, string progress, string primary)
    {
        Assert.Contains(scenario, PreviewOptions.Scenarios);
        using var context = new BunitContext();
        var environment = PreviewServices.Create(new PreviewOptions(scenario), AppContext.BaseDirectory, new FakeWindow());
        try
        {
            context.Services.AddSingleton(environment.Shell);
            context.Services.AddSingleton(environment.Feed);
            var app = context.Render<LauncherApp>();

            app.WaitForAssertion(
                () =>
                {
                    Assert.Equal(capsule, app.Find(".srv span").TextContent);
                    Assert.Equal(progress, app.Find(".pl b").TextContent);
                    Assert.Equal(primary, app.Find(".primary").TextContent);
                },
                TimeSpan.FromSeconds(10));
            if (scenario == "banner")
            {
                app.WaitForAssertion(() => Assert.Equal("立即重启", app.Find(".banner button").TextContent), TimeSpan.FromSeconds(10));
            }
            else
            {
                Assert.Empty(app.FindAll(".banner"));
            }

            if (scenario == "offline")
            {
                app.WaitForAssertion(() => Assert.StartsWith("加载失败", app.Find(".feed .empty").TextContent), TimeSpan.FromSeconds(10));
            }
            else
            {
                app.WaitForAssertion(() => Assert.NotEmpty(app.FindAll(".slide")), TimeSpan.FromSeconds(10));
            }
        }
        finally
        {
            environment.Shell.Dispose();
            environment.Resources.Dispose();
        }
    }
}
