using System.Security.Cryptography;
using System.Text;
using Dfo.Launcher.Gateway.Services;
using Dfo.Launcher.Gateway.Storage;

namespace Dfo.Launcher.Gateway.Admin;

/// <summary>
/// 运营后台唯一账号（RQ-016、BD-005）：PBKDF2-SHA256 哈希，随机 16 字节盐，比较用固定时间。
/// 明文密码只在内存里经过，不写库、不写日志。
/// </summary>
public sealed class AdminAccountService(AdminAccountRepository repository, GatewayDatabase database)
{
    public const int Iterations = 210_000;
    public const int SaltBytes = 16;
    public const int HashBytes = 32;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 256;

    public bool IsInitialized => repository.Get() is not null;

    /// <summary>密码长度 8–256 个字符，不能含控制字符（换行等）。不合格时抛 <see cref="GatewayValidationException"/>。</summary>
    public static void ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            throw new GatewayValidationException("password", $"密码至少 {MinPasswordLength} 个字符。");
        }

        if (password.Length > MaxPasswordLength)
        {
            throw new GatewayValidationException("password", $"密码不能超过 {MaxPasswordLength} 个字符。");
        }

        if (password.Any(char.IsControl))
        {
            throw new GatewayValidationException("password", "密码不能包含控制字符。");
        }
    }

    /// <summary>还没有账号时用 <paramref name="password"/> 创建；已有账号时什么都不做并返回 false。</summary>
    public bool CreateIfMissing(string password)
    {
        ValidatePassword(password);
        var account = Hash(password);
        return database.Write(transaction =>
        {
            if (repository.Get(transaction) is not null)
            {
                return false;
            }

            repository.Save(transaction, account);
            return true;
        });
    }

    /// <summary>设置新密码（没有账号时创建）。旧会话随之失效（见 <see cref="GetSessionStamp"/>）。</summary>
    public void SetPassword(string password)
    {
        ValidatePassword(password);
        var account = Hash(password);
        database.Write(transaction => repository.Save(transaction, account));
    }

    /// <summary>密码正确时返回当前会话戳，否则（含没有账号）返回 null。</summary>
    public string? Verify(string? password)
    {
        var account = repository.Get();
        if (account is null || password is null || password.Length > MaxPasswordLength)
        {
            return null;
        }

        return Matches(account, password) ? ComputeStamp(account) : null;
    }

    /// <summary>
    /// 当前账号的会话戳：由盐与哈希派生，每次改密码都会变。登录时写进 Cookie，
    /// 每个请求都与库里的值比对，改密码后旧 Cookie 立即失效。没有账号时为 null。
    /// </summary>
    public string? GetSessionStamp() => repository.Get() is { } account ? ComputeStamp(account) : null;

    public static AdminAccount Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return new AdminAccount(Convert.ToBase64String(hash), Convert.ToBase64String(salt), Iterations);
    }

    public static bool Matches(AdminAccount account, string password)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(password);
        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(account.Salt);
            expected = Convert.FromBase64String(account.PasswordHash);
        }
        catch (FormatException)
        {
            return false;
        }

        if (account.Iterations < 1 || expected.Length == 0)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, account.Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static string ComputeStamp(AdminAccount account)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(account.Salt + ":" + account.PasswordHash));
        return Convert.ToHexStringLower(bytes.AsSpan(0, 16));
    }
}
