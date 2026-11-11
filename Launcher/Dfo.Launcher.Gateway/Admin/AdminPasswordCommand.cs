using System.Text;
using Dfo.Launcher.Gateway.Services;

namespace Dfo.Launcher.Gateway.Admin;

/// <summary>
/// 命令行 <c>reset-admin-password</c>：从标准输入读新密码（不经命令行参数，以免出现在进程列表里），
/// 设置后旧会话全部失效。没有账号时等同于创建账号。
/// </summary>
public static class AdminPasswordCommand
{
    public const string Name = "reset-admin-password";

    /// <param name="input">标准输入；每行一个密码。</param>
    /// <param name="interactive">交互终端：显示提示并要求输入两次。输入被重定向时只读第一行、不提示。</param>
    /// <returns>进程退出码：0 成功，1 输入缺失、两次不一致、首尾带空白或密码不合格。</returns>
    public static int Run(TextReader input, bool interactive, TextWriter output, TextWriter error, AdminAccountService accounts)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(accounts);

        if (interactive)
        {
            output.Write("新密码：");
        }

        var password = input.ReadLine();
        if (password is null)
        {
            error.WriteLine("没有从标准输入读到密码。");
            return 1;
        }

        if (interactive)
        {
            output.Write("再输入一次：");
            if (!string.Equals(password, input.ReadLine(), StringComparison.Ordinal))
            {
                error.WriteLine("两次输入的密码不一致，未修改。");
                return 1;
            }
        }

        if (HasSurroundingWhitespace(password))
        {
            error.WriteLine("密码首尾不能有空格等空白字符，未修改。用 echo 管道输入时，| 前不要留空格。");
            return 1;
        }

        try
        {
            accounts.SetPassword(password);
        }
        catch (GatewayValidationException exception)
        {
            error.WriteLine(exception.Message + "未修改。");
            return 1;
        }

        output.WriteLine("后台密码已设置，已登录的会话全部失效。");
        return 0;
    }

    // 首尾空白多半是输入时带进来的（如 Windows 下 echo pw | ... 会带上行尾空格），登录时却很难照样输入。
    private static bool HasSurroundingWhitespace(string password) =>
        password.Length > 0 && (char.IsWhiteSpace(password[0]) || char.IsWhiteSpace(password[^1]));
}

/// <summary>交互终端里读一行而不回显（退格可删除）。只实现 <see cref="ReadLine"/>。</summary>
internal sealed class MaskedConsoleReader(TextWriter echo) : TextReader
{
    public override string? ReadLine()
    {
        var builder = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                echo.WriteLine();
                return builder.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                builder.Append(key.KeyChar);
            }
        }
    }
}
