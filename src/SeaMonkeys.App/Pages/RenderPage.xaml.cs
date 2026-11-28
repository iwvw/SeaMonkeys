using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SeaMonkeys.Core.Servers;

namespace SeaMonkeys.App.Pages;

public sealed partial class RenderPage : Page, INotifyPropertyChanged
{
    private bool syncing;
    private bool busy;
    private bool previewValid;
    private string? selectedReplayPath;
    private string? lastResultPath;
    private CancellationTokenSource? cts;
    private DateTimeOffset renderStartedAt;
    private readonly List<HistoryOption> historyOptions = new();

    public RenderPage()
    {
        InitializeComponent();
        Loaded += (_, _) => OnLoaded();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StatusText { get; private set; } = string.Empty;

    private void OnLoaded()
    {
        syncing = true;

        var s = AppSettings.Current;
        CodecBox.SelectedIndex = Math.Clamp(s.RenderCodec, 0, 2);
        MaxSizeBox.Value = s.RenderMaxSizeMiB;
        VideoLengthBox.Value = s.RenderVideoLengthSeconds;
        DataCacheSwitch.IsOn = s.RenderUseDataCache;
        PlayerNamesSwitch.IsOn = s.RenderShowPlayerNames;
        ShipNamesSwitch.IsOn = s.RenderShowShipNames;
        ChineseNamesSwitch.IsOn = s.RenderChineseShipNames;
        CapturePointsSwitch.IsOn = s.RenderShowCapturePoints;
        BuildingsSwitch.IsOn = s.RenderShowBuildings;
        CameraSwitch.IsOn = s.RenderShowCameraDirection;
        ArmamentSwitch.IsOn = s.RenderShowArmament;
        KillFeedSwitch.IsOn = s.RenderShowKillFeed;
        SpeedTrailsSwitch.IsOn = s.RenderShowSpeedTrails;
        ShipConfigSwitch.IsOn = s.RenderShowShipConfig;
        StatsPanelSwitch.IsOn = s.RenderShowStatsPanel;
        ChatSwitch.IsOn = s.RenderShowChat;

        historyOptions.Clear();
        foreach (BattleHistoryEntry entry in BattleHistoryRepository.Current.Entries)
        {
            historyOptions.Add(new HistoryOption(
                $"{(entry.StartTime == DateTimeOffset.MinValue ? "时间未知" : entry.StartTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))} · {entry.MapName} · {entry.Mode}",
                entry.ReplayPath,
                entry.StartTime));
        }

        HistoryBox.ItemsSource = null;
        HistoryBox.ItemsSource = historyOptions;
        previewValid = false;
        syncing = false;

        RefreshToolStatus();
        SetStatus(historyOptions.Count == 0 ? "可导入回放，或先打一局" : $"共 {historyOptions.Count} 局历史可选");

        // 自动选中第一个带有效回放的历史对局；SelectionChanged 会触发预览。
        HistoryOption? first = historyOptions.FirstOrDefault(
                o => ReplayFileLocator.IsReplayFile(o.ReplayPath) && File.Exists(o.ReplayPath))
            ?? historyOptions.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.ReplayPath));
        if (first is not null)
        {
            HistoryBox.SelectedItem = first;
        }
        else
        {
            selectedReplayPath = null;
            UpdateActionState();
        }
    }

    private void SetStatus(string text)
    {
        StatusText = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
    }

    private void RefreshToolStatus()
    {
        if (ReplayRenderer.IsInstalled)
        {
            ToolStatusText.Text = $"已安装：{ReplayRenderer.ToolPath}";
            DownloadToolButton.Content = "重新下载";
        }
        else
        {
            ToolStatusText.Text = "未安装。渲染工具约 27MB，从 GitHub 下载（受加速前缀影响）。";
            DownloadToolButton.Content = "下载渲染工具";
        }
    }

    /// <summary>根据工具/回放/预览状态刷新按钮可用性。</summary>
    private void UpdateActionState()
    {
        bool installed = ReplayRenderer.IsInstalled;
        bool hasReplay = !string.IsNullOrWhiteSpace(selectedReplayPath) && File.Exists(selectedReplayPath);

        PreviewButton.IsEnabled = installed && hasReplay && !busy;
        RenderButton.IsEnabled = installed && hasReplay && !busy && previewValid;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        HistoryBox.IsEnabled = !busy;
        ImportReplayButton.IsEnabled = !busy;
        DownloadToolButton.IsEnabled = !busy;
    }

    /// <summary>参数或来源变化后，已生成的预览失效，需重新预览才能导出。</summary>
    private void InvalidatePreview()
    {
        previewValid = false;
        RenderStatusText.Text = "参数已更改，请重新预览后再导出";
        UpdateActionState();
    }

    private void History_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || HistoryBox.SelectedItem is not HistoryOption option)
        {
            return;
        }

        string? gamePath = AppSettings.Current.GamePath;
        if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath))
        {
            gamePath = GameLocator.FindGamePath();
        }

        string? replay = ReplayFileLocator.Resolve(option.ReplayPath, option.StartTime, gamePath);
        if (replay is null)
        {
            selectedReplayPath = null;
            SourceText.Text = "该局还没有可渲染的回放文件(对局结束后才生成),请稍后再试或手动导入";
            InvalidatePreview();
            RenderStatusText.Text = "该局暂无可用回放文件,请打完这局后再试,或手动导入";
            PreviewPlaceholder.Text = "该局暂无回放文件";
            PreviewPlaceholder.Visibility = Visibility.Visible;
            PreviewImage.Visibility = Visibility.Collapsed;
            return;
        }

        if (!string.Equals(replay, option.ReplayPath, StringComparison.Ordinal))
        {
            option.ReplayPath = replay;
            BattleHistoryRepository.Current.UpdateReplayPath(option.StartTime, replay);
        }

        selectedReplayPath = replay;
        SourceText.Text = replay;
        InvalidatePreview();
        _ = PreviewAsync();
    }

    private async void ImportReplay_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".wowsreplay");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder;

            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.Current.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            Windows.Storage.StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            selectedReplayPath = file.Path;
            HistoryBox.SelectedItem = null;
            SourceText.Text = file.Path;
            InvalidatePreview();
            await PreviewAsync();
        }
        catch (Exception ex)
        {
            ReportError("导入回放", ex);
        }
    }

    private void Codec_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (syncing)
        {
            return;
        }

        AppSettings.Current.RenderCodec = Math.Clamp(CodecBox.SelectedIndex, 0, 2);
        AppSettings.Current.Save();
        InvalidatePreview();
    }

    private void MaxSize_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (syncing || double.IsNaN(args.NewValue))
        {
            return;
        }

        AppSettings.Current.RenderMaxSizeMiB = (int)args.NewValue;
        AppSettings.Current.Save();
        InvalidatePreview();
    }

    private void VideoLength_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (syncing || double.IsNaN(args.NewValue))
        {
            return;
        }

        AppSettings.Current.RenderVideoLengthSeconds = (int)args.NewValue;
        AppSettings.Current.Save();
        InvalidatePreview();
    }

    private void Toggle_Changed(object sender, RoutedEventArgs e)
    {
        if (syncing)
        {
            return;
        }

        var s = AppSettings.Current;
        s.RenderShowPlayerNames = PlayerNamesSwitch.IsOn;
        s.RenderShowShipNames = ShipNamesSwitch.IsOn;
        s.RenderChineseShipNames = ChineseNamesSwitch.IsOn;
        s.RenderShowCapturePoints = CapturePointsSwitch.IsOn;
        s.RenderShowBuildings = BuildingsSwitch.IsOn;
        s.RenderShowCameraDirection = CameraSwitch.IsOn;
        s.RenderShowArmament = ArmamentSwitch.IsOn;
        s.RenderShowKillFeed = KillFeedSwitch.IsOn;
        s.RenderShowSpeedTrails = SpeedTrailsSwitch.IsOn;
        s.RenderShowShipConfig = ShipConfigSwitch.IsOn;
        s.RenderShowStatsPanel = StatsPanelSwitch.IsOn;
        s.RenderShowChat = ChatSwitch.IsOn;
        s.RenderUseDataCache = DataCacheSwitch.IsOn;
        s.Save();
        InvalidatePreview();
    }

    private async void DownloadTool_Click(object sender, RoutedEventArgs e)
    {
        busy = true;
        UpdateActionState();
        RenderStatusText.Text = "准备下载…";

        bool ok;
        try
        {
            var log = new Progress<string>(text => RenderStatusText.Text = text);
            ok = await ReplayRenderer.InstallAsync(log);
        }
        catch (Exception ex)
        {
            ok = false;
            ReportError("下载渲染工具", ex);
        }
        finally
        {
            busy = false;
        }

        RefreshToolStatus();
        RenderStatusText.Text = ok ? "渲染工具安装完成" : "渲染工具安装失败，请检查加速前缀或网络";
        UpdateActionState();

        if (ok && selectedReplayPath is not null)
        {
            _ = PreviewAsync();
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await PreviewAsync();
        }
        catch (Exception ex)
        {
            ReportError("预览", ex);
        }
    }

    /// <summary>渲染单帧预览；成功后启用导出。</summary>
    private async Task PreviewAsync()
    {
        if (busy || !TryGetReplay(out string replay))
        {
            return;
        }

        busy = true;
        previewValid = false;
        UpdateActionState();
        RenderProgressBar.IsIndeterminate = true;
        RenderProgressBar.Value = 0;
        RenderProgressBar.Visibility = Visibility.Visible;
        RenderStatusText.Text = "准备预览…";
        PreviewPlaceholder.Visibility = Visibility.Visible;
        PreviewPlaceholder.Text = "正在加载游戏数据并渲染预览帧…";
        PreviewImage.Visibility = Visibility.Collapsed;

        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SeaMonkeys", "render-preview");

        try
        {
            if (Directory.Exists(dir))
            {
                foreach (string old in Directory.GetFiles(dir, "preview_*.png"))
                {
                    try
                    {
                        File.Delete(old);
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }

        string lastLog = string.Empty;
        string? png;
        try
        {
            var log = new Progress<string>(text =>
            {
                lastLog = text;
                string? friendly = FriendlyLog(text);
                if (friendly is not null)
                {
                    RenderStatusText.Text = friendly;
                }
            });
            png = await ReplayRenderer.PreviewAsync(replay, dir, log);
        }
        catch (Exception ex)
        {
            busy = false;
            RenderProgressBar.Visibility = Visibility.Collapsed;
            RenderProgressBar.IsIndeterminate = false;
            PreviewPlaceholder.Text = "预览失败";
            PreviewPlaceholder.Visibility = Visibility.Visible;
            RenderStatusText.Text = $"预览失败:{ex.Message}";
            ReportError("预览", ex);
            UpdateActionState();
            return;
        }

        busy = false;
        RenderProgressBar.Visibility = Visibility.Collapsed;
        RenderProgressBar.IsIndeterminate = false;

        if (png is not null)
        {
            PreviewImage.Source = new BitmapImage(new Uri(png));
            PreviewImage.Visibility = Visibility.Visible;
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            previewValid = true;
            RenderStatusText.Text = "预览完成，可导出视频";
        }
        else
        {
            PreviewPlaceholder.Text = "预览失败";
            PreviewPlaceholder.Visibility = Visibility.Visible;
            RenderStatusText.Text = string.IsNullOrEmpty(lastLog)
                ? "预览失败，请确认游戏路径与回放文件有效"
                : $"预览失败：{lastLog}";
        }

        UpdateActionState();
    }

    private async void Render_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await RenderCoreAsync();
        }
        catch (Exception ex)
        {
            RenderStatusText.Text = $"渲染失败:{ex.Message}";
            ReportError("渲染视频", ex);
        }
        finally
        {
            cts?.Dispose();
            cts = null;
            busy = false;
            RenderProgressBar.Visibility = Visibility.Collapsed;
            UpdateActionState();
        }
    }

    private async Task RenderCoreAsync()
    {
        if (!previewValid)
        {
            RenderStatusText.Text = "请先预览单帧，确认效果后再导出";
            return;
        }

        if (!TryGetReplay(out string replay))
        {
            return;
        }

        string suggested = Path.GetFileNameWithoutExtension(replay) + ".mp4";
        var save = new Windows.Storage.Pickers.FileSavePicker();
        save.FileTypeChoices.Add("视频", new List<string> { ".mp4" });
        save.SuggestedFileName = suggested;
        save.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.VideosLibrary;

        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.Current.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(save, hwnd);

        Windows.Storage.StorageFile? file = await save.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        cts = new CancellationTokenSource();
        busy = true;
        renderStartedAt = DateTimeOffset.Now;
        UpdateActionState();
        ResultPanel.Visibility = Visibility.Collapsed;
        RenderProgressBar.IsIndeterminate = false;
        RenderProgressBar.Visibility = Visibility.Visible;
        RenderProgressBar.Value = 0;
        RenderStatusText.Text = "开始渲染…(先加载游戏数据,约 15 秒)";

        var progress = new Progress<RenderProgress>(p =>
        {
            RenderProgressBar.Value = p.Fraction;
            TimeSpan elapsed = DateTimeOffset.Now - renderStartedAt;
            string text = $"{StageLabel(p.Stage)} {p.Frame}/{p.Total}（{p.Fraction:P0}）· 已用 {FormatDuration(elapsed)}";
            if (p.Fraction > 0.02 && p.Fraction < 1)
            {
                double remaining = elapsed.TotalSeconds * (1 - p.Fraction) / p.Fraction;
                text += $" · 剩余约 {FormatDuration(TimeSpan.FromSeconds(remaining))}";
            }

            RenderStatusText.Text = text;
        });

        string? mp4 = await ReplayRenderer.RenderAsync(replay, file.Path, progress, null, cts.Token);

        cts.Dispose();
        cts = null;
        busy = false;
        RenderProgressBar.Visibility = Visibility.Collapsed;

        if (mp4 is not null)
        {
            lastResultPath = mp4;
            long mb = 0;
            try
            {
                mb = new FileInfo(mp4).Length / (1024 * 1024);
            }
            catch (Exception ex)
            {
                ReportError("读取渲染结果", ex);
            }
            ResultText.Text = $"渲染完成：{Path.GetFileName(mp4)}（{mb} MB）";
            ResultPanel.Visibility = Visibility.Visible;
            RenderStatusText.Text = mp4;
        }
        else
        {
            RenderStatusText.Text = "渲染失败或被取消";
        }

        UpdateActionState();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        cts?.Cancel();
    }

    private bool TryGetReplay(out string replay)
    {
        replay = selectedReplayPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(replay) || !File.Exists(replay))
        {
            RenderStatusText.Text = "请先选择或导入一个有效的回放文件";
            return false;
        }

        return true;
    }

    private async void OpenResult_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (lastResultPath is null || !File.Exists(lastResultPath))
            {
                return;
            }

            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(lastResultPath);
            await Windows.System.Launcher.LaunchFileAsync(file);
        }
        catch (Exception ex)
        {
            ReportError("打开结果文件", ex);
        }
    }

    private void OpenResultFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (lastResultPath is null || !File.Exists(lastResultPath))
            {
                return;
            }

            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{lastResultPath}\"");
        }
        catch (Exception ex)
        {
            ReportError("打开结果目录", ex);
        }
    }

    private static void ReportError(string where, Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SeaMonkeys");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "render-error.log"),
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} [{where}] {ex}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    /// <summary>渲染阶段名转为中文。</summary>
    private static string StageLabel(string stage) => stage.ToLowerInvariant() switch
    {
        "rendering" => "渲染",
        "encoding" => "编码",
        "muxing" => "封装",
        "dumping" => "导出帧",
        "processing" => "处理",
        "decoding" => "解码",
        "writing" => "写入",
        "video" => "视频",
        _ => stage,
    };

    /// <summary>把耗时格式化为中文短文本。</summary>
    private static string FormatDuration(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        if (value.TotalSeconds < 60)
        {
            return $"{(int)value.TotalSeconds} 秒";
        }

        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours} 时 {value.Minutes} 分"
            : $"{value.Minutes} 分 {value.Seconds} 秒";
    }

    /// <summary>把渲染工具的日志行映射为可读的预览阶段提示。</summary>
    private static string? FriendlyLog(string line)
    {
        if (line.Contains("Dumping build", StringComparison.OrdinalIgnoreCase))
        {
            return "提取游戏数据(首次约 30 秒)…";
        }

        if (line.Contains("Parsing replay", StringComparison.OrdinalIgnoreCase))
        {
            return "解析回放…";
        }

        if (line.Contains("Loading game data", StringComparison.OrdinalIgnoreCase))
        {
            return "加载游戏数据…";
        }

        if (line.Contains("Loading game params", StringComparison.OrdinalIgnoreCase))
        {
            return "解析游戏参数(首次约 15 秒)…";
        }

        if (line.Contains("Loading entity specs", StringComparison.OrdinalIgnoreCase))
        {
            return "加载舰船定义…";
        }

        if (line.Contains("Loading fonts and icons", StringComparison.OrdinalIgnoreCase))
        {
            return "加载字体与图标…";
        }

        return null;
    }

    private sealed class HistoryOption(string display, string replayPath, DateTimeOffset startTime)
    {
        public string Display { get; } = display;

        public string ReplayPath { get; set; } = replayPath;

        public DateTimeOffset StartTime { get; } = startTime;

        public override string ToString() => Display;
    }
}
