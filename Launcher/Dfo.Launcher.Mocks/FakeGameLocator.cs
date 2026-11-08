using System.Reflection;

namespace Dfo.Launcher.Mocks;

/// <summary>
/// 找到构建出来的假 <c>DNF.exe</c>。路径在构建本项目时由 MSBuild 取自 FakeGame 项目的
/// <c>GetTargetPath</c> 并写入程序集元数据。
/// </summary>
public static class FakeGameLocator
{
    public const string LaunchFileName = "fake-dnf-launch.json";

    public const string StopFileName = "fake-dnf.stop";

    private const string MetadataKey = "FakeGameTargetPath";

    /// <summary>FakeGame 的构建输出目录。</summary>
    public static string OutputDirectory
    {
        get
        {
            var targetPath = typeof(FakeGameLocator).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .SingleOrDefault(attribute => attribute.Key == MetadataKey)?.Value;
            if (string.IsNullOrEmpty(targetPath))
            {
                throw new InvalidOperationException($"程序集元数据缺少 {MetadataKey}，请重新构建 Dfo.Launcher.Mocks。");
            }

            return Path.GetDirectoryName(targetPath)!;
        }
    }

    public static string ExecutableName => OperatingSystem.IsWindows() ? "DNF.exe" : "DNF";

    /// <summary>构建输出里的 <c>DNF.exe</c>。直接运行它会锁住构建输出，测试应先用 <see cref="CopyTo"/> 复制出去。</summary>
    public static string ExecutablePath => Path.Combine(OutputDirectory, ExecutableName);

    /// <summary>把假游戏的全部输出文件复制到 <paramref name="directory"/>，返回复制后的可执行文件路径。</summary>
    public static string CopyTo(string directory)
    {
        var source = OutputDirectory;
        if (!File.Exists(Path.Combine(source, ExecutableName)))
        {
            throw new FileNotFoundException($"找不到假游戏程序，请先构建 Dfo.Launcher.FakeGame：{source}", ExecutableName);
        }

        Directory.CreateDirectory(directory);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)), overwrite: true);
        }

        return Path.Combine(directory, ExecutableName);
    }
}
