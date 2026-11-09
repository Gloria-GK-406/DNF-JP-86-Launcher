using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Dfo.Launcher.Mocks;

/// <summary>
/// 给 <see cref="MockCdn"/> 用的文件提供器：文件内容以允许删除的共享方式打开。
/// 静态文件中间件拿到带 <see cref="IFileInfo.PhysicalPath"/> 的文件时，由 Kestrel 按路径发送，
/// 打开方式是 <see cref="FileShare.ReadWrite"/>（不含 <see cref="FileShare.Delete"/>），
/// 句柄要到响应体写完之后才关；调用方读完响应体时句柄可能还开着，此时删除文件会因共享冲突失败。
/// 这里把 <see cref="IFileInfo.PhysicalPath"/> 置空，让中间件改走 <see cref="IFileInfo.CreateReadStream"/>，
/// 并在打开时带上 <see cref="FileShare.Delete"/>：任何时候删除文件都能成功，之后的请求得到 404，
/// 正在发送的响应照常读完已打开的内容。
/// </summary>
internal sealed class DeletableFileProvider(IFileProvider inner) : IFileProvider
{
    public IFileInfo GetFileInfo(string subpath)
    {
        var file = inner.GetFileInfo(subpath);
        return file is { Exists: true, IsDirectory: false, PhysicalPath: { Length: > 0 } path }
            ? new DeletableFileInfo(file, path)
            : file;
    }

    public IDirectoryContents GetDirectoryContents(string subpath) => inner.GetDirectoryContents(subpath);

    public IChangeToken Watch(string filter) => inner.Watch(filter);

    private sealed class DeletableFileInfo(IFileInfo inner, string path) : IFileInfo
    {
        public bool Exists => inner.Exists;

        public long Length => inner.Length;

        public string? PhysicalPath => null;

        public string Name => inner.Name;

        public DateTimeOffset LastModified => inner.LastModified;

        public bool IsDirectory => false;

        // bufferSize 1 关闭 FileStream 自身的缓冲，复制时由中间件提供缓冲区。
        public Stream CreateReadStream() => new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }
}
