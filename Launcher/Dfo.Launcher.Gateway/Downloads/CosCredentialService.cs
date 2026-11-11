using System.Security.Cryptography;
using Dfo.Launcher.Contracts.Manifests;
using Dfo.Launcher.Gateway.Releases;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Downloads;

/// <summary>验证的一项结论。<see cref="Status"/>：<c>ok</c>、<c>bad</c>（不能保存）或 <c>warn</c>（可以保存，但要注意）。</summary>
public sealed record CosCheck(string Status, string Text)
{
    public static CosCheck Ok(string text) => new("ok", text);

    public static CosCheck Bad(string text) => new("bad", text);

    public static CosCheck Warn(string text) => new("warn", text);
}

/// <summary>
/// 验证结果。通过时带 <see cref="VerificationId"/>：保存时只交这个编号，保存的就是这次验证过的那组值，
/// 密钥不用再传一遍。编号 <see cref="CosCredentialService.VerificationLifetime"/> 后失效。
/// </summary>
public sealed record CosVerifyResult(bool Ok, IReadOnlyList<CosCheck> Checks, string? VerificationId, string? Version);

/// <summary>
/// 后台的授权 key：验证、保存（立即生效）。验证拿当前有效版本测试：对象都在这个存储桶上；
/// 用这把 key 签名抽查几个对象能下载；不带签名访问应被拒绝（存储桶是私有的，否则只提醒）。
/// 还没有游戏版本时改为签名列一次存储桶。
/// </summary>
public sealed class CosCredentialService(
    CosCredentialStore store,
    CosCredentialRepository repository,
    CosUrlSigner signer,
    CdnClient cdn,
    ContentVersionService versions,
    GatewayDatabase database,
    AuditService audit,
    TimeProvider timeProvider)
{
    public static readonly TimeSpan VerificationLifetime = TimeSpan.FromMinutes(10);

    /// <summary>签名抽查的对象数：第一个、中间一个、最后一个。</summary>
    public const int SpotCheckCount = 3;

    private readonly Lock gate = new();
    private readonly Dictionary<string, Pending> pending = new(StringComparer.Ordinal);

    public CosCredentialState Current => store.Current;

    /// <summary>格式不对时抛带字段错误的 <see cref="GatewayValidationException"/>；否则实际访问存储桶并给出结论。</summary>
    public async Task<CosVerifyResult> VerifyAsync(
        string? bucket, string? region, string? secretId, string? secretKey, CancellationToken cancellationToken = default)
    {
        var candidate = CosCredentials.Validate(bucket, region, secretId, secretKey);
        var effective = versions.GetEffective();
        var manifest = effective is null ? null : VersionRules.Parse<ContentManifest>(effective.ManifestJson, "版本文件");
        var checks = new List<CosCheck>();
        bool ok;
        if (manifest is null || manifest.Files.Count == 0)
        {
            var root = new Uri($"https://{candidate.Host}/");
            var result = await cdn.GetFirstByteAsync(signer.Sign(root, candidate, trafficLimit: false).Url, cancellationToken).ConfigureAwait(false);
            ok = result.Ok;
            checks.Add(ok ? CosCheck.Ok("签名访问存储桶成功（还没有游戏版本，没有可以抽查的对象）") : CosCheck.Bad("签名访问存储桶被拒绝：" + Explain(result)));
        }
        else
        {
            ok = await this.CheckVersionAsync(candidate, manifest, checks, cancellationToken).ConfigureAwait(false);
        }

        string? verificationId = null;
        if (ok)
        {
            verificationId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var now = timeProvider.GetUtcNow();
            lock (this.gate)
            {
                this.Purge(now);
                this.pending[verificationId] = new Pending(candidate, manifest?.Version, now + VerificationLifetime);
            }
        }

        return new CosVerifyResult(ok, checks, verificationId, manifest?.Version);
    }

    /// <summary>保存验证通过的那组值并立即生效，写操作记录。编号不存在或已过期时抛 <see cref="GatewayValidationException"/>。</summary>
    public CosCredentialState Save(string? verificationId)
    {
        Pending? verified = null;
        lock (this.gate)
        {
            this.Purge(timeProvider.GetUtcNow());
            if (verificationId is not null)
            {
                this.pending.Remove(verificationId, out verified);
            }
        }

        if (verified is null)
        {
            throw new GatewayValidationException("verificationId", "验证结果已失效，请重新验证。");
        }

        var replacing = store.Current.Credentials is not null;
        var credentials = verified.Credentials;
        database.Write(transaction =>
        {
            repository.Save(transaction, new SavedCosCredentials(credentials, timeProvider.GetUtcNow(), verified.Version));
            audit.Append(transaction, replacing ? AuditActions.CosReplace : AuditActions.CosAdd, $"{credentials.Bucket} {credentials.SecretIdMask}");
        });
        return store.Reload();
    }

    private async Task<bool> CheckVersionAsync(CosCredentials candidate, ContentManifest manifest, List<CosCheck> checks, CancellationToken cancellationToken)
    {
        var foreign = manifest.Files.Select(manifest.GetObjectUri).FirstOrDefault(uri => !CosUrlSigner.CanSign(uri, candidate));
        if (foreign is not null)
        {
            checks.Add(CosCheck.Bad($"当前有效版本 {manifest.Version} 的对象在 {foreign.Host}，不在这个存储桶上"));
            return false;
        }

        checks.Add(CosCheck.Ok($"当前有效版本 {manifest.Version} 的对象在这个存储桶上"));
        var picks = PickSpotChecks(manifest.Files);
        foreach (var file in picks)
        {
            var url = signer.Sign(manifest.GetObjectUri(file), candidate, trafficLimit: false).Url;
            var result = await cdn.GetFirstByteAsync(url, cancellationToken).ConfigureAwait(false);
            if (!result.Ok)
            {
                checks.Add(CosCheck.Bad($"签名链接下载 {file.Path} 被拒绝：{Explain(result)}"));
                return false;
            }
        }

        checks.Add(CosCheck.Ok($"签名链接抽查 {manifest.Version} 的 {picks.Count} 个对象，均可下载"));

        var direct = await cdn.GetFirstByteAsync(manifest.GetObjectUri(picks[0]), cancellationToken).ConfigureAwait(false);
        checks.Add(direct.StatusCode == 403
            ? CosCheck.Ok("不带签名访问被拒绝，存储桶是私有的")
            : direct.Ok
                ? CosCheck.Warn("不带签名也能下载：存储桶是公共读，额度管不住直接下载")
                : CosCheck.Warn($"不带签名访问的结果无法判断：{direct.Detail}"));
        return true;
    }

    /// <summary>第一个、中间一个、最后一个文件（去重）。</summary>
    private static List<ManifestFile> PickSpotChecks(IReadOnlyList<ManifestFile> files)
    {
        var indexes = new SortedSet<int> { 0, files.Count / 2, files.Count - 1 };
        return [.. indexes.Take(SpotCheckCount).Select(index => files[index])];
    }

    /// <summary>把常见的 COS 错误码翻成运营看得懂的话。</summary>
    private static string Explain(CdnCheckResult result)
    {
        var detail = result.Detail ?? string.Empty;
        string? hint =
            detail.Contains("SignatureDoesNotMatch", StringComparison.Ordinal) ? "SecretKey 不对"
            : detail.Contains("InvalidAccessKeyId", StringComparison.Ordinal) ? "SecretId 不存在或已被禁用"
            : detail.Contains("AccessDenied", StringComparison.Ordinal) ? "这把 key 没有读取这个存储桶的权限"
            : detail.Contains("NoSuchBucket", StringComparison.Ordinal) ? "存储桶不存在，检查存储桶名和地域"
            : detail.Contains("NoSuchKey", StringComparison.Ordinal) ? "对象不存在"
            : null;
        return hint is null ? detail : $"{hint}（{detail}）";
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var expired in this.pending.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToList())
        {
            this.pending.Remove(expired);
        }
    }

    private sealed record Pending(CosCredentials Credentials, string? Version, DateTimeOffset ExpiresAt);
}
