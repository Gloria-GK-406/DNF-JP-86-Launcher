using System.Security.Cryptography;

namespace Dfo.Launcher.Standalone.Tests;

/// <summary>合法 token 一律运行时随机生成，仓库里不出现任何 token 值。</summary>
internal static class TestTokens
{
    /// <summary>48 位十六进制，合法。</summary>
    public static string Create() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
}
