using Dfo.Launcher.Gateway.Services;
using Microsoft.Extensions.Options;

namespace Dfo.Launcher.Gateway.Admin;

/// <summary>
/// 启动时初始化后台账号：还没有账号且配置了 <c>Gateway:Admin:InitialPassword</c> 时创建；
/// 已有账号时忽略该配置。两者都没有时管理 API 一律拒绝，登录返回 <c>admin_not_initialized</c>。
/// 初始密码不合格（太短等）时启动失败，避免带着一个意料之外的状态运行。
/// </summary>
public sealed class AdminAccountInitializer(
    AdminAccountService accounts,
    IOptions<GatewayOptions> options,
    ILogger<AdminAccountInitializer> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var initialPassword = options.Value.Admin.InitialPassword;
        if (accounts.IsInitialized)
        {
            if (!string.IsNullOrEmpty(initialPassword))
            {
                logger.LogInformation("后台账号已存在，忽略 Gateway:Admin:InitialPassword。");
            }

            return Task.CompletedTask;
        }

        if (string.IsNullOrEmpty(initialPassword))
        {
            logger.LogWarning(
                "还没有后台账号：设置 Gateway__Admin__InitialPassword 后重启，或运行 reset-admin-password 命令。管理 API 在此之前一律拒绝。");
            return Task.CompletedTask;
        }

        try
        {
            AdminAccountService.ValidatePassword(initialPassword);
        }
        catch (GatewayValidationException exception)
        {
            throw new InvalidOperationException($"Gateway:Admin:InitialPassword 不合格：{exception.Message}", exception);
        }

        if (accounts.CreateIfMissing(initialPassword))
        {
            logger.LogInformation("已用 Gateway:Admin:InitialPassword 创建后台账号。");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
