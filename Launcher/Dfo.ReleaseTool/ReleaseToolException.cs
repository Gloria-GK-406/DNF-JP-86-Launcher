namespace Dfo.ReleaseTool;

/// <summary>可预期的发布错误（参数、输入、输出冲突）。消息直接展示给操作者，一律中文。</summary>
public sealed class ReleaseToolException : Exception
{
    public ReleaseToolException(string message)
        : base(message)
    {
    }

    public ReleaseToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>命令行用法错误：未知命令、缺少参数、参数值非法。</summary>
public sealed class UsageException : Exception
{
    public UsageException(string message)
        : base(message)
    {
    }
}
