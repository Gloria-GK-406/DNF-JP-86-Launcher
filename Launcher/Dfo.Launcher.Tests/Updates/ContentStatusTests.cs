using Dfo.Launcher.Updates;
using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Tests.Updates;

public sealed class ContentStatusTests
{
    [Fact]
    public void Snapshot_fields_are_carried_over_and_only_up_to_date_can_start_the_game()
    {
        var progress = new DownloadProgress(100, 40, 10, TimeSpan.FromSeconds(6), "Script.pvf", 1, 3);
        var status = ContentStatus.From(new ContentUpdaterSnapshot
        {
            State = ContentUpdaterState.Failed,
            Download = progress,
            ErrorCode = DownloadErrors.DownloadFailed,
            Message = "下载失败",
            CanRetry = true,
            InstalledVersion = "0.2.12",
            TargetVersion = "0.2.13",
        });

        Assert.Equal(
            new ContentStatus(ContentUpdaterState.Failed, "0.2.12", "0.2.13", 0, 0, progress, null, DownloadErrors.DownloadFailed, "下载失败", true),
            status);
        Assert.False(status.CanStartGame);
        Assert.True(ContentStatus.From(new ContentUpdaterSnapshot { State = ContentUpdaterState.UpToDate }).CanStartGame);
    }

    [Theory]
    [InlineData(ContentUpdaterState.Checking, true)]
    [InlineData(ContentUpdaterState.Scanning, true)]
    [InlineData(ContentUpdaterState.Downloading, true)]
    [InlineData(ContentUpdaterState.Applying, true)]
    [InlineData(ContentUpdaterState.Paused, false)]
    [InlineData(ContentUpdaterState.UpdateAvailable, false)]
    [InlineData(ContentUpdaterState.Failed, false)]
    public void Busy_states_are_the_ones_an_operation_is_running_in(ContentUpdaterState state, bool busy) =>
        Assert.Equal(busy, new ContentStatus(state).IsBusy);
}
