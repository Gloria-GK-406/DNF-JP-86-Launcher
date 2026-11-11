using System.Text;

// 输出被重定向（CI 日志、管道）时统一用 UTF-8，免得中文提示按本机代码页编码成乱码；
// 直接输出到控制台时不动控制台代码页。
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
var stdout = Console.IsOutputRedirected
    ? new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true }
    : Console.Out;
var stderr = Console.IsErrorRedirected
    ? new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true }
    : Console.Error;
return Dfo.ReleaseTool.ReleaseToolCli.Run(args, stdout, stderr);
