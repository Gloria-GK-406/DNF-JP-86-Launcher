using Dfo.Launcher.Gateway.Storage;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Downloads;

/// <summary>授权 key 从哪里来。</summary>
public enum CosCredentialSource
{
    None,

    /// <summary>后台填写并验证通过，存在数据库里。</summary>
    Admin,

    /// <summary>配置节 <c>Gateway:Cos</c>（通常是环境变量）。</summary>
    Config,
}

/// <summary>当前生效的授权 key。<see cref="Generation"/> 每次更换加一，缓存可据此失效。</summary>
public sealed record CosCredentialState(
    CosCredentials? Credentials,
    CosCredentialSource Source,
    DateTimeOffset? SavedAt,
    string? VerifiedVersion,
    long Generation)
{
    public static CosCredentialState Empty { get; } = new(null, CosCredentialSource.None, null, null, 0);
}

/// <summary>
/// 当前生效的授权 key：后台保存过就用后台的，否则用配置节 <c>Gateway:Cos</c>（四项齐全时）。
/// 后台保存后立即替换，不用重启网关。
/// </summary>
public sealed class CosCredentialStore
{
    private readonly CosCredentialRepository repository;
    private readonly CosOptions options;
    private readonly Lock gate = new();
    private CosCredentialState? state;

    public CosCredentialStore(CosCredentialRepository repository, IOptions<GatewayOptions> options)
    {
        this.repository = repository;
        this.options = options.Value.Cos;
    }

    public CosCredentialState Current
    {
        get
        {
            var current = Volatile.Read(ref this.state);
            if (current is not null)
            {
                return current;
            }

            lock (this.gate)
            {
                return this.state ??= this.Build(generation: 1);
            }
        }
    }

    /// <summary>后台保存之后调用：重新读取数据库并让签发器改用新 key。</summary>
    public CosCredentialState Reload()
    {
        lock (this.gate)
        {
            var next = this.Build((this.state?.Generation ?? 0) + 1);
            Volatile.Write(ref this.state, next);
            return next;
        }
    }

    private CosCredentialState Build(long generation)
    {
        if (this.repository.Load() is { } saved)
        {
            return new CosCredentialState(saved.Credentials, CosCredentialSource.Admin, saved.SavedAt, saved.VerifiedVersion, generation);
        }

        if (this.options.Enabled)
        {
            var credentials = new CosCredentials(
                this.options.Bucket!.Trim(), this.options.Region!.Trim(), this.options.SecretId!.Trim(), this.options.SecretKey!.Trim());
            return new CosCredentialState(credentials, CosCredentialSource.Config, null, null, generation);
        }

        return CosCredentialState.Empty with { Generation = generation };
    }
}
