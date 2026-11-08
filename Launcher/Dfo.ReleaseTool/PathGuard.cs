namespace Dfo.ReleaseTool;

internal static class PathGuard
{
    /// <summary>输出目录不能等于或位于源目录之内，否则会把上次的产物当成内容扫描进去。</summary>
    public static void EnsureOutputOutsideSource(string source, string output)
    {
        var sourceFull = Normalize(source);
        var outputFull = Normalize(output);
        if (outputFull.StartsWith(sourceFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReleaseToolException($"输出目录不能位于源目录之内：{output}");
        }
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
}
