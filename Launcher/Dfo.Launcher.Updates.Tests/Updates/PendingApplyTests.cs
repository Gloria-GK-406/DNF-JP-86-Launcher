using Dfo.Launcher.Updates.Content;

namespace Dfo.Launcher.Updates.Tests.Updates;

/// <summary>
/// 未提交的应用记录 <c>applying.json</c>：应用中断后有效版本又变了时，检查更新把记录版本也当作旧列表，取差异并集。
/// </summary>
public sealed class PendingApplyTests : IDisposable
{
    private readonly GameFixture game = new();

    public void Dispose() => this.game.Dispose();

    private static Dictionary<string, byte[]> V1() => new()
    {
        ["Script.pvf"] = GameFixture.Bytes("pvf 1"),
        ["a.dat"] = GameFixture.Bytes("a 1"),
        ["b.dat"] = GameFixture.Bytes("b 1"),
        ["same.dat"] = GameFixture.Bytes("same"),
    };

    /// <summary>a 变更、b 删除、新增 c。</summary>
    private static Dictionary<string, byte[]> V2() => new()
    {
        ["Script.pvf"] = GameFixture.Bytes("pvf 2"),
        ["a.dat"] = GameFixture.Bytes("a 2"),
        ["c.dat"] = GameFixture.Bytes("c 2"),
        ["same.dat"] = GameFixture.Bytes("same"),
    };

    /// <summary>a、b 回到 v1 的内容，c 不存在，新增 d。</summary>
    private static Dictionary<string, byte[]> V3() => new()
    {
        ["Script.pvf"] = GameFixture.Bytes("pvf 3"),
        ["a.dat"] = GameFixture.Bytes("a 1"),
        ["b.dat"] = GameFixture.Bytes("b 1"),
        ["d.dat"] = GameFixture.Bytes("d 3"),
        ["same.dat"] = GameFixture.Bytes("same"),
    };

    private Task<ContentCheckResult> CheckAsync(string manifest) =>
        new ContentUpdateChecker(StubGatewayHandler.ServingContent(manifest).CreateClient(), this.game.Trust)
            .CheckAsync(this.game.GameDirectory, CancellationToken.None);

    [Fact]
    public async Task InterruptedOlderApplyIsUnionedIntoTheDiff()
    {
        var v1 = this.game.Manifest("1.0", V1());
        var v2 = this.game.Manifest("1.1", V2());
        var v3 = this.game.Manifest("1.2", V3());
        this.game.WriteInstalled(v1);
        InstallState.WriteApplying(this.game.GameDirectory, "1.1", v2);

        var result = await this.CheckAsync(v3);

        Assert.Equal(ContentCheckStatus.UpdateAvailable, result.Status);
        var plan = result.Plan!;

        // 只比 installed（v1）只会下 PVF 与 d；a、b 可能已被 v2 改掉或删掉，也要下载。
        Assert.Equal(["Script.pvf", "a.dat", "b.dat", "d.dat"], plan.Downloads.Select(d => d.File.Path).Order(StringComparer.Ordinal));

        // c 只在 v2 里出现过，也要删除；但只来自记录，应用时内容是 v2 的才删。
        Assert.Equal(["c.dat"], plan.Deletes);
        Assert.Equal([GameFixture.Sha256(GameFixture.Bytes("c 2"))], Assert.Single(plan.RecordOnlyDeletes, pair => pair.Key == "c.dat").Value);
        Assert.Equal("1.1", Assert.Single(result.Pending).Version);
    }

    [Fact]
    public async Task PathRemovedByInstalledAndRecordIsUnconditional()
    {
        // installed（v2）与记录（1.1.5）都列出 c，目标 v3 没有：c 来自 installed，照常删除，不需要哈希相符。
        var v2 = this.game.Manifest("1.1", V2());
        var v25 = this.game.Manifest("1.1.5", new Dictionary<string, byte[]>(V2()) { ["c.dat"] = GameFixture.Bytes("c 2.5"), ["e.dat"] = GameFixture.Bytes("e") });
        var v3 = this.game.Manifest("1.2", V3());
        this.game.WriteInstalled(v2);
        InstallState.WriteApplying(this.game.GameDirectory, "1.1.5", v25);

        var plan = (await this.CheckAsync(v3)).Plan!;

        Assert.Equal(["c.dat", "e.dat"], plan.Deletes.Order(StringComparer.Ordinal));
        Assert.Equal(["e.dat"], plan.RecordOnlyDeletes.Keys);
    }

    [Theory]
    [InlineData("c 2", false)]
    [InlineData("用户自己的文件", true)]
    public async Task RecordOnlyDeleteRemovesFileOnlyWhenItHasTheRecordedContent(string content, bool kept)
    {
        // v1 → v2 中断，c（只在 v2 里）可能已写入；有效版本变为 v3 后，c 是记录里的内容才删，否则视为用户的文件。
        var v1 = this.game.Manifest("1.0", V1());
        var v2 = this.game.Manifest("1.1", V2());
        var v3 = this.game.Manifest("1.2", V3());
        this.game.WriteFiles(V1());
        this.game.WriteInstalled(v1);
        InstallState.WriteApplying(this.game.GameDirectory, "1.1", v2);
        this.game.WriteFile("c.dat", GameFixture.Bytes(content));
        var plan = (await this.CheckAsync(v3)).Plan!;
        foreach (var download in plan.Downloads)
        {
            var staged = ContentStaging.GetFinishedPath(this.game.GameDirectory, download.File.Sha256);
            Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
            File.WriteAllBytes(staged, V3()[download.File.Path]);
        }

        var result = await new ContentApplier(new StubProbe()).ApplyAsync(this.game.GameDirectory, plan, null, CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.Equal(kept, File.Exists(this.game.PathOf("c.dat")));
        if (kept)
        {
            Assert.Equal(GameFixture.Bytes(content), File.ReadAllBytes(this.game.PathOf("c.dat")));
        }

        foreach (var (path, bytes) in V3())
        {
            Assert.Equal(bytes, File.ReadAllBytes(this.game.PathOf(path)));
        }

        Assert.Equal(v3, File.ReadAllText(InstallState.GetPath(this.game.GameDirectory)));
        Assert.Same(PendingApply.None, InstallState.ReadPending(this.game.GameDirectory));
    }

    [Fact]
    public async Task StaleRecordsNotNewerThanInstalledAreIgnoredAndRemoved()
    {
        // 提交后清除记录失败留下的残留：版本不大于 installed。检查结果为 UpToDate，不会每次都报需要更新。
        var v1 = this.game.Manifest("1.0", V1());
        var v2 = this.game.Manifest("1.1", V2());
        this.game.WriteFiles(V2());
        this.game.WriteFile("b.dat", GameFixture.Bytes("用户自己的 b"));
        this.game.WriteInstalled(v2);
        this.game.WriteFile(".dnfupdate/applying.json", GameFixture.Bytes(v1));
        this.game.WriteFile(".dnfupdate/applying-1.1.json", GameFixture.Bytes(v2));

        var first = await this.CheckAsync(v2);

        Assert.Equal(ContentCheckStatus.UpToDate, first.Status);
        Assert.Empty(first.Pending);
        Assert.False(File.Exists(InstallState.GetApplyingPath(this.game.GameDirectory)));
        Assert.False(File.Exists(this.game.PathOf(".dnfupdate/applying-1.1.json")));
        Assert.Equal(ContentCheckStatus.UpToDate, (await this.CheckAsync(v2)).Status);
        Assert.Equal(GameFixture.Bytes("用户自己的 b"), File.ReadAllBytes(this.game.PathOf("b.dat")));
    }

    [Fact]
    public async Task StaleRecordThatCannotBeDeletedIsStillIgnored()
    {
        var v1 = this.game.Manifest("1.0", new Dictionary<string, byte[]>(V1()) { ["old.dat"] = GameFixture.Bytes("old") });
        var v2 = this.game.Manifest("1.1", V2());
        var v3 = this.game.Manifest("1.2", V3());
        this.game.WriteFiles(V2());
        this.game.WriteInstalled(v2);
        var stale = this.game.WriteFile(".dnfupdate/applying.json", GameFixture.Bytes(v1));

        using (new FileStream(stale, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(ContentCheckStatus.UpToDate, (await this.CheckAsync(v2)).Status);
            Assert.True(File.Exists(stale));

            // 目标变化时同样不把它并入差异：只有 installed（v2）相对 v3 的删除，记录里的 old.dat 不进删除集合。
            var plan = (await this.CheckAsync(v3)).Plan!;
            Assert.Equal(["c.dat"], plan.Deletes);
            Assert.Empty(plan.RecordOnlyDeletes);
        }

        Assert.Equal(ContentCheckStatus.UpToDate, (await this.CheckAsync(v2)).Status);
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public async Task PendingRecordOfTargetVersionResumesNormally()
    {
        var v1 = this.game.Manifest("1.0", V1());
        var v2 = this.game.Manifest("1.1", V2());
        this.game.WriteInstalled(v1);
        InstallState.WriteApplying(this.game.GameDirectory, "1.1", v2);

        var result = await this.CheckAsync(v2);

        Assert.Equal(["Script.pvf", "a.dat", "c.dat"], result.Plan!.Downloads.Select(d => d.File.Path).Order(StringComparer.Ordinal));
        Assert.Equal(["b.dat"], result.Plan.Deletes);
    }

    [Fact]
    public async Task LeftoverRecordOfInstalledVersionIsHarmless()
    {
        var v1 = this.game.Manifest("1.0", V1());
        this.game.WriteFiles(V1());
        this.game.WriteInstalled(v1);
        InstallState.WriteApplying(this.game.GameDirectory, "1.0", v1);

        Assert.Equal(ContentCheckStatus.UpToDate, (await this.CheckAsync(v1)).Status);
    }

    [Fact]
    public async Task CorruptPendingRecordNeedsRepair()
    {
        var v1 = this.game.Manifest("1.0", V1());
        this.game.WriteFiles(V1());
        this.game.WriteInstalled(v1);
        this.game.WriteFile(".dnfupdate/applying.json", GameFixture.Bytes("{ not json"));

        var result = await this.CheckAsync(v1);

        Assert.Equal(ContentCheckStatus.NeedsRepair, result.Status);
        Assert.Equal(RepairReason.CorruptPending, result.RepairReason);
        Assert.False(result.AllowsGameStart);
        Assert.NotNull(result.Target);
    }

    [Fact]
    public void NewRecordPreservesOlderDifferentVersionAndClearRemovesAll()
    {
        var v2 = this.game.Manifest("1.1", V2());
        var v3 = this.game.Manifest("1.2", V3());
        InstallState.WriteApplying(this.game.GameDirectory, "1.1", v2);
        InstallState.WriteApplying(this.game.GameDirectory, "1.1", v2); // 同版本：不另存
        InstallState.WriteApplying(this.game.GameDirectory, "1.2", v3);

        var pending = InstallState.ReadPending(this.game.GameDirectory);

        Assert.False(pending.Corrupt);
        Assert.Equal(["1.1", "1.2"], pending.Manifests.Select(record => record.Version).Order(StringComparer.Ordinal));
        Assert.Equal(v3, File.ReadAllText(InstallState.GetApplyingPath(this.game.GameDirectory)));
        Assert.Equal(v2, File.ReadAllText(this.game.PathOf(".dnfupdate/applying-1.1.json")));

        this.game.WriteFile(".dnfupdate/other.json", [1]);
        InstallState.ClearPending(this.game.GameDirectory);

        Assert.Same(PendingApply.None, InstallState.ReadPending(this.game.GameDirectory));
        Assert.True(File.Exists(this.game.PathOf(".dnfupdate/other.json")));
    }

    [Fact]
    public async Task RepairPlanDeletesFilesOnlyListedInPendingRecord()
    {
        var v2 = this.game.Manifest("1.1", V2());
        var v3 = this.game.Manifest("1.2", V3());
        this.game.WriteFiles(V3());
        this.game.WriteFile("c.dat", GameFixture.Bytes("c 2"));
        this.game.WriteFile("unmanaged.dat", [1]);
        InstallState.WriteApplying(this.game.GameDirectory, "1.1", v2);
        var pending = InstallState.ReadPending(this.game.GameDirectory);

        var plan = await new ContentRepairPlanner().PlanAsync(
            this.game.GameDirectory,
            this.game.Verify(v3),
            installed: null,
            [.. pending.Manifests.Select(record => record.Manifest)],
            progress: null,
            CancellationToken.None);

        Assert.Empty(plan.Downloads);
        Assert.Equal(["c.dat"], plan.Deletes);
        Assert.Equal(["c.dat"], plan.RecordOnlyDeletes.Keys);
    }
}
