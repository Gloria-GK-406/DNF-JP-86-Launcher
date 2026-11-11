using Dfo.Launcher.Shell;
using Microsoft.AspNetCore.Components;

namespace Dfo.Launcher.Components;

public enum LauncherView
{
    Home,
    Changelog,
    Settings,
}

/// <summary>A component that re-renders whenever the launcher shell's state changes.</summary>
public abstract class ShellComponent : ComponentBase, IDisposable
{
    [Inject]
    protected LauncherShell Shell { get; set; } = default!;

    protected override void OnInitialized() => this.Shell.Changed += this.HandleShellChanged;

    /// <summary>Runs on the renderer's thread before the re-render a shell change triggers.</summary>
    protected virtual void OnShellChanged()
    {
    }

    public virtual void Dispose()
    {
        this.Shell.Changed -= this.HandleShellChanged;
        GC.SuppressFinalize(this);
    }

    private void HandleShellChanged() => _ = this.InvokeAsync(() =>
    {
        this.OnShellChanged();
        this.StateHasChanged();
    });
}
