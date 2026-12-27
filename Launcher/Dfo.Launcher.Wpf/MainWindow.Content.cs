using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dfo.Launcher.Components;
using Dfo.Launcher.Content;
using Dfo.Launcher.Shell;

namespace Dfo.Launcher.Wpf;

public partial class MainWindow
{
    private async Task LoadNewsAsync()
    {
        if (this.loadingNews)
        {
            return;
        }

        this.loadingNews = true;
        this.RenderNews();
        try
        {
            this.news = await this.feed.GetNewsAsync(this.lifetime.Token);
        }
        catch (OperationCanceledException) when (this.closed)
        {
            return;
        }

        if (this.closed)
        {
            return;
        }

        this.loadingNews = false;
        this.featured = this.news?.Where(item => item is { Kind: NewsKind.Event, Featured: true }).Take(5).ToArray() ?? [];
        this.carousel.Stop();
        this.FeaturedPanel.Visibility = Show(this.featured.Length > 0);
        this.FeaturedDots.Children.Clear();
        if (this.featured.Length > 0)
        {
            this.ShowSlide(0);
        }

        if (this.featured.Length > 1)
        {
            this.carousel.Start();
        }

        this.RenderNews();
    }

    private void ShowSlide(int index)
    {
        this.slide = index;
        var item = this.featured[index];
        this.FeaturedTitle.Text = item.Title;
        this.FeaturedSummary.Text = item.Summary;
        this.FeaturedDots.Children.Clear();
        if (this.featured.Length == 1)
        {
            return;
        }

        for (var i = 0; i < this.featured.Length; i++)
        {
            var slideIndex = i;
            var button = new Button
            {
                Content = i == index ? "●" : "○",
                Style = (Style)this.FindResource("Nav"),
                Padding = new Thickness(5, 0, 5, 0),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"第 {i + 1} 张");
            button.Click += (_, _) => this.ShowSlide(slideIndex);
            this.FeaturedDots.Children.Add(button);
        }
    }

    private void RenderNews()
    {
        NewsRow[] rows = this.news?.Where(item => item.Kind == this.selectedNews).Take(5)
            .Select(item => new NewsRow(item, Format.Kind(item.Kind).Label, Format.ShortDate(item.Date))).ToArray() ?? [];
        this.NewsList.ItemsSource = rows;
        this.NewsMessage.Visibility = Show(rows.Length == 0);
        this.NewsRetry.Visibility = Show(!this.loadingNews && this.news is null);
        this.NewsStatus.Text = this.loadingNews ? "正在加载…" : this.news is null ? "加载失败" : "暂无内容";
    }

    private void SelectNews(object sender, RoutedEventArgs e)
    {
        var tab = (Button)sender;
        this.selectedNews = tab == this.NoticeTab ? NewsKind.Notice : NewsKind.Event;
        this.MarkSelected(tab, this.NoticeTab, this.EventTab);
        this.RenderNews();
    }

    private async void RetryNews(object sender, RoutedEventArgs e) => await this.LoadNewsAsync();

    private void OpenFeatured(object sender, RoutedEventArgs e) => this.OpenNewsItem(this.featured[this.slide]);

    private void OpenNews(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: NewsItem item })
        {
            this.OpenNewsItem(item);
        }
    }

    private void OpenNewsItem(NewsItem item)
    {
        this.openedNews = item;
        this.RenderOverlay();
    }

    private async Task LoadLogAsync()
    {
        if (this.loadingLog)
        {
            return;
        }

        this.loadingLog = true;
        this.LogMessage.Visibility = Visibility.Visible;
        this.LogRetry.Visibility = Visibility.Collapsed;
        this.LogStatus.Text = "正在加载…";
        IReadOnlyList<ChangelogItem>? entries;
        try
        {
            entries = await this.feed.GetChangelogAsync(this.lifetime.Token);
        }
        catch (OperationCanceledException) when (this.closed)
        {
            return;
        }

        if (this.closed)
        {
            return;
        }

        this.loadingLog = false;
        this.loadedLog = entries is not null;
        var rows = entries?.Select(item => new LogRow(item, $"{Format.Kind(item.Kind).Label}   {Format.LongDate(item.Date)}")).ToArray() ?? [];
        this.Versions.ItemsSource = rows;
        this.Versions.SelectedIndex = rows.Length > 0 ? 0 : -1;
        this.LogMessage.Visibility = Show(rows.Length == 0);
        this.LogRetry.Visibility = Show(entries is null);
        this.LogStatus.Text = entries is null ? "加载失败" : "暂无更新日志";
    }

    private async void RetryLog(object sender, RoutedEventArgs e) => await this.LoadLogAsync();

    private void SelectVersion(object sender, SelectionChangedEventArgs e)
    {
        var selection = this.Versions.SelectedItem as LogRow;
        this.LogDetails.Visibility = Show(selection is not null);
        if (selection is not null)
        {
            this.LogTitle.Text = selection.Item.Version;
            this.LogCaption.Text = selection.Caption;
            this.LogNotes.Text = selection.Item.Notes;
            this.LogDetails.ScrollToTop();
        }
    }

    private void RenderOverlay()
    {
        this.visiblePrompt = this.shell.Prompt;
        var content = this.shell.Content;
        var presentation = this.visiblePrompt switch
        {
            ContentPromptKind.Rebuild => new OverlayText(content.Message ?? "没有找到版本信息", "",
                $"将逐个校验本地文件，与最新版本 {content.TargetVersion} 对比，只下载缺失或不一致的文件。",
                "重建版本信息", true),
            ContentPromptKind.DownloadTooLarge => new OverlayText($"需要下载 {Format.Megabytes(content.DownloadBytes)}", "",
                content.IsRepair
                    ? $"{content.DownloadFiles} 个文件缺失或与最新版本 {content.TargetVersion} 不一致，{content.Message}"
                    : $"更新到 {content.TargetVersion} 需要下载 {content.DownloadFiles} 个文件，{content.Message}",
                "知道了"),
            ContentPromptKind.NotGameDirectory => new OverlayText(content.Message ?? "当前目录不是游戏客户端", "",
                "请把启动器放到游戏客户端目录里再运行。", "知道了"),
            _ when this.openedNews is { } item => new OverlayText(item.Title,
                item.Kind == NewsKind.Event
                    ? $"活动 · {Format.EventPeriod(item.StartsAt, item.EndsAt)}"
                    : $"公告 · {item.Date?.ToString("yyyy-MM-dd")}", item.Summary ?? "", "关闭"),
            _ => null,
        };

        if (presentation is null)
        {
            this.Overlay.Visibility = Visibility.Collapsed;
            this.Workspace.IsEnabled = true;
            if (this.overlayReturnFocus is { } focus)
            {
                this.overlayReturnFocus = null;
                Keyboard.Focus(focus);
            }

            return;
        }

        if (this.Overlay.Visibility != Visibility.Visible)
        {
            this.overlayReturnFocus = Keyboard.FocusedElement;
        }

        this.OverlayTitle.Text = presentation.Title;
        this.OverlayCaption.Text = presentation.Caption;
        this.OverlayBody.Text = presentation.Body;
        this.OverlayAction.Content = presentation.Action;
        this.OverlayLater.Visibility = Show(presentation.CanDefer);
        this.Workspace.IsEnabled = false;
        this.Overlay.Visibility = Visibility.Visible;
        this.OverlayAction.Focus();
    }

    private async void AcceptOverlay(object sender, RoutedEventArgs e)
    {
        if (this.visiblePrompt is not null)
        {
            await this.shell.AcceptPromptAsync();
        }
        else
        {
            this.openedNews = null;
        }

        if (!this.closed)
        {
            this.RenderOverlay();
        }
    }

    private void DismissOverlay(object sender, RoutedEventArgs e)
    {
        this.shell.DismissPrompt();
        this.RenderOverlay();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && this.Overlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            if (this.visiblePrompt is not null)
            {
                this.shell.DismissPrompt();
            }
            else
            {
                this.openedNews = null;
            }

            this.RenderOverlay();
        }
    }

    private sealed record NewsRow(NewsItem Item, string Kind, string Date);
    private sealed record LogRow(ChangelogItem Item, string Caption);
    private sealed record OverlayText(string Title, string Caption, string Body, string Action, bool CanDefer = false);
}
