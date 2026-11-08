namespace Dfo.Launcher.Updates.Tests.Mocks;

/// <summary>测试用临时目录，结束时删除；文件被短暂占用时重试几次，仍失败就留给系统清理。</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string category)
    {
        this.Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), category, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.Path);
    }

    public string Path { get; }

    public string PathOf(string relative) =>
        System.IO.Path.Combine(this.Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public string WriteFile(string relative, byte[] content)
    {
        var path = this.PathOf(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose()
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(this.Path); attempt++)
        {
            try
            {
                Directory.Delete(this.Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
