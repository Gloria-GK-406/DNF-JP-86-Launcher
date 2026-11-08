using System.Text.Json;

// 假 DNF.exe：在工作目录写 fake-dnf-launch.json 记录启动参数，然后每 200ms 检查一次
// fake-dnf.stop，出现就删掉并退出 0；被结束进程时直接退出。
const string LaunchFileName = "fake-dnf-launch.json";
const string StopFileName = "fake-dnf.stop";

var workingDirectory = Environment.CurrentDirectory;
var launch = new
{
    args,
    commandLine = Environment.CommandLine,
    workingDirectory,
    startedAt = DateTimeOffset.UtcNow,
    pid = Environment.ProcessId,
};

// 先写临时文件再改名，读取方不会看到写了一半的内容。
var launchPath = Path.Combine(workingDirectory, LaunchFileName);
var temporaryPath = launchPath + ".tmp";
File.WriteAllText(temporaryPath, JsonSerializer.Serialize(launch, new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    WriteIndented = true,
}));
File.Move(temporaryPath, launchPath, overwrite: true);

var stopPath = Path.Combine(workingDirectory, StopFileName);
while (true)
{
    if (File.Exists(stopPath))
    {
        try
        {
            File.Delete(stopPath);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 写入方还占着文件，下一轮再删。
        }
    }

    Thread.Sleep(200);
}
