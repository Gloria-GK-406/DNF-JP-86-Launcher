using System.Globalization;
using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>AC-037 的规划部分：全量哈希找出缺失与改动的受管文件，不碰不在列表中的文件。</summary>
public sealed class ContentRepairPlannerTests : IDisposable
{
    private readonly GameFixture game = new();

    public void Dispose() => this.game.Dispose();

    private static Dictionary<string, byte[]> Files() => new()
    {
        ["Script.pvf"] = GameFixture.Bytes("pvf"),
        ["DNF.exe"] = GameFixture.Bytes("exe"),
        ["ImagePacks2/a.NPK"] = GameFixture.Bytes("npk a"),
        ["ImagePacks2/b.NPK"] = GameFixture.Bytes("npk b"),
        ["中文/说明.txt"] = GameFixture.Bytes("说明"),
    };

    [Fact]
    public async Task PlanContainsExactlyMissingAndModifiedManagedFiles()
    {
        var target = this.game.Verify(this.game.Manifest("1.0", Files()));
        this.game.WriteFiles(Files());
        File.Delete(this.game.PathOf("ImagePacks2/a.NPK"));
        this.game.WriteFile("ImagePacks2/b.NPK", GameFixture.Bytes("npk B")); // 大小相同、内容不同
        this.game.WriteFile("ImagePacks2/unmanaged.NPK", GameFixture.Bytes("mod"));
        var before = this.game.Snapshot();

        var plan = await new ContentRepairPlanner().PlanAsync(this.game.GameDirectory, target, null, null, CancellationToken.None);

        Assert.True(plan.IsRepair);
        Assert.Null(plan.InstalledVersion);
        Assert.Equal("1.0", plan.TargetVersion);
        Assert.Equal(["ImagePacks2/a.NPK", "ImagePacks2/b.NPK"], plan.Downloads.Select(d => d.File.Path));
        Assert.Empty(plan.Deletes);
        Assert.False(plan.PvfMismatch);
        Assert.Equal(before, this.game.Snapshot());
    }

    [Fact]
    public async Task DeletesComeOnlyFromOldListAndRespectProtect()
    {
        var oldFiles = new Dictionary<string, byte[]>(Files())
        {
            ["removed/old.dat"] = GameFixture.Bytes("old"),
            ["config/user.cfg"] = GameFixture.Bytes("cfg"),
        };
        var installed = this.game.Verify(this.game.Manifest("0.9", oldFiles)).Manifest;
        var target = this.game.Verify(this.game.Manifest("1.0", Files(), protect: ["Launcher.ini", ".dnfupdate/**", "config/**"]));
        this.game.WriteFiles(oldFiles);
        this.game.WriteFile("unlisted.dat", GameFixture.Bytes("x"));

        var plan = await new ContentRepairPlanner().PlanAsync(this.game.GameDirectory, target, installed, null, CancellationToken.None);

        Assert.Equal("0.9", plan.InstalledVersion);
        Assert.Empty(plan.Downloads);
        Assert.Equal(["removed/old.dat"], plan.Deletes);
    }

    [Fact]
    public async Task ModifiedPvfIsMarked()
    {
        var target = this.game.Verify(this.game.Manifest("1.0", Files()));
        this.game.WriteFiles(Files());
        this.game.WriteFile("Script.pvf", GameFixture.Bytes("PVF"));

        var plan = await new ContentRepairPlanner().PlanAsync(this.game.GameDirectory, target, null, null, CancellationToken.None);

        Assert.Equal("Script.pvf", Assert.Single(plan.Downloads).File.Path);
        Assert.True(plan.PvfMismatch);
    }

    [Fact]
    public async Task LockedManagedFileCountsAsMismatch()
    {
        var target = this.game.Verify(this.game.Manifest("1.0", Files()));
        this.game.WriteFiles(Files());
        using var locked = new FileStream(this.game.PathOf("DNF.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var plan = await new ContentRepairPlanner().PlanAsync(this.game.GameDirectory, target, null, null, CancellationToken.None);

        Assert.Equal("DNF.exe", Assert.Single(plan.Downloads).File.Path);
    }

    [Fact]
    public async Task ProgressCoversAllFilesAndBytes()
    {
        var files = Files();
        var target = this.game.Verify(this.game.Manifest("1.0", files));
        this.game.WriteFiles(files);
        var progress = new RecordingProgress<RepairScanProgress>();

        await new ContentRepairPlanner().PlanAsync(this.game.GameDirectory, target, null, progress, CancellationToken.None);

        var total = files.Values.Sum(content => content.LongLength);
        var last = progress.Reports[^1];
        Assert.Equal(new RepairScanProgress(files.Count, files.Count, total, total, null), last);
        Assert.Equal(0, progress.Reports[0].ScannedFiles);
        Assert.Equal(
            Enumerable.Range(0, files.Count + 1),
            progress.Reports.Select(report => report.ScannedFiles).Distinct());
    }

    [Fact]
    public async Task CancellationStopsScanPromptly()
    {
        var files = Enumerable.Range(0, 50).ToDictionary(
            i => string.Create(CultureInfo.InvariantCulture, $"data/{i:D2}.dat"),
            i => GameFixture.Bytes(string.Create(CultureInfo.InvariantCulture, $"file {i}")));
        var target = this.game.Verify(this.game.Manifest("1.0", files));
        this.game.WriteFiles(files);
        using var cancellation = new CancellationTokenSource();
        var progress = new RecordingProgress<RepairScanProgress>(report =>
        {
            if (report.ScannedFiles == 3)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ContentRepairPlanner().PlanAsync(this.game.GameDirectory, target, null, progress, cancellation.Token));

        Assert.Equal(3, progress.Reports.Max(report => report.ScannedFiles));
    }
}
