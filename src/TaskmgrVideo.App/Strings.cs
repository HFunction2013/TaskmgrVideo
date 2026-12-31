using System.Globalization;
using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>Tiny two-language string table (English default, 简体中文 optional).</summary>
internal static class Strings
{
    public static bool Chinese { get; set; }

    public static void Apply(Language language)
    {
        Chinese = language switch
        {
            Language.Chinese => true,
            Language.English => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh",
        };
    }

    private static string T(string en, string zh) => Chinese ? zh : en;

    public static string AppName => "TaskmgrVideo";

    public static string TrayPlay => T("Play video", "播放视频");

    public static string TrayStop => T("Stop", "停止播放");

    public static string TrayChoose => T("Choose video…", "选择视频…");

    public static string TrayLoop => T("Loop", "循环播放");

    public static string TrayFit => T("Fit", "缩放方式");

    public static string FitName(FitMode mode) => mode switch
    {
        FitMode.Contain => T("Contain (letterbox)", "适应（留边）"),
        FitMode.Cover => T("Cover (fill, crop)", "铺满（裁切）"),
        _ => T("Stretch", "拉伸"),
    };

    public static string TrayStyle => T("Style", "样式");

    public static string StyleName(EdgeStyle style) => style switch
    {
        EdgeStyle.Neon => T("Edge outline only", "仅边缘线条"),
        _ => T("Plain video", "原始画面"),
    };

    public static string TrayEdgeColor => T("Edge color", "边缘颜色");

    public static string ColorName(EdgeColor color) => color switch
    {
        EdgeColor.White => T("White", "白色"),
        EdgeColor.Amber => T("Amber", "琥珀"),
        _ => T("Taskmgr blue", "任务管理器蓝"),
    };

    public static string TrayStrength => T("Edge strength", "边缘强度");

    public static string StrengthName(EdgeStrength strength) => strength switch
    {
        EdgeStrength.Low => T("Low", "低"),
        EdgeStrength.High => T("High", "高"),
        _ => T("Medium", "中"),
    };

    public static string TrayBackdrop => T("Backdrop", "背景压暗");

    public static string BackdropName(Backdrop backdrop) => backdrop switch
    {
        Backdrop.Light => T("Light", "浅"),
        Backdrop.Strong => T("Strong", "深"),
        _ => T("Off", "关"),
    };

    public static string TrayAdvanced => T("Advanced", "高级");

    public static string TrayStatus => T("Status", "状态");

    public static string TrayFfmpegPath => T("FFmpeg", "FFmpeg 路径");

    public static string TraySetFfmpeg => T("Set ffmpeg path…", "设置 ffmpeg 路径…");

    public static string TrayDownloadFfmpeg => T("Download FFmpeg…", "下载 FFmpeg…");

    public static string TrayRestartElevated => T("Restart as administrator", "以管理员身份重启");

    public static string MsgElevationFailed => T(
        "Could not restart elevated. Right-click TaskmgrVideo.exe and choose \"Run as administrator\".",
        "重启失败。请右键 TaskmgrVideo.exe，选择“以管理员身份运行”。");

    public static string TraySelfTest => T("Renderer self-test (3 s)", "渲染自检（3 秒）");

    public static string TraySaveFrame => T("Save current frame…", "保存当前画面…");

    public static string MsgFrameNotSaved => T(
        "This renderer keeps the frame on the GPU, so it cannot be exported. Switch the backend to GDI to capture a frame.",
        "当前渲染后端把画面留在 GPU 上，无法导出。把渲染后端切到 GDI 后再试。");

    public static string TrayBackendLabel => T("Renderer", "渲染后端");

    public static string BackendName(OverlayBackend backend) => backend switch
    {
        OverlayBackend.Child => T("External overlay (CPURacer-style)", "外部叠加窗口（CPURacer 同款）"),
        OverlayBackend.Direct2D => T("External overlay (CPURacer-style)", "外部叠加窗口（CPURacer 同款）"),
        _ => T("GDI layered (compatible)", "GDI 分层（兼容）"),
    };

    public static string TrayLogWindow => T("Debug log window", "调试日志窗口");

    public static string LogWindowTitle => T("TaskmgrVideo – debug log", "TaskmgrVideo – 调试日志");

    public static string LogClear => T("Clear", "清空");

    public static string LogCopy => T("Copy", "复制");

    public static string LogFollow => T("Follow output", "自动滚动");

    public static string LogEmptyHint => T(
        "No entries yet. Start playback, or watch here while the player looks for the Taskmgr chart.",
        "暂时没有日志。开始播放，或在这里观察播放器查找任务管理器图表的过程。");

    public static string LogCounterFormat => T("{0} lines in buffer / {1} total", "缓冲 {0} 行 / 累计 {1} 行");

    public static string TrayDebugBorder => T("Debug border", "调试描边");

    public static string TrayLanguage => T("Language", "语言");

    public static string TrayExit => T("Exit", "退出");

    public static string MsgAlreadyRunning =>
        T("TaskmgrVideo is already running — use the tray icon.", "TaskmgrVideo 已在运行，请查看托盘图标。");

    public static string MsgNoVideo => T(
        "Pick a video file first (tray → Choose video…).",
        "请先选择视频文件（托盘 → 选择视频…）。");

    public static string MsgVideoMissing => T(
        "The selected video no longer exists. Pick another one.",
        "所选视频已不存在，请重新选择。");

    public static string MsgNoFfmpeg => T(
        "ffmpeg.exe was not found.\n\nPut ffmpeg.exe next to TaskmgrVideo.exe (or in an 'ffmpeg' subfolder), add it to PATH, or point Advanced → Set ffmpeg path… at it.",
        "未找到 ffmpeg.exe。\n\n请把 ffmpeg.exe 放到 TaskmgrVideo.exe 同目录（或 ffmpeg 子目录），加入 PATH，或用「高级 → 设置 ffmpeg 路径…」指定。");

    public static string MsgOverlayFailed => T(
        "The overlay window could not be created.",
        "无法创建覆盖窗口。");

    public static string MsgDecodeFailed(string detail) => T(
        "FFmpeg stopped:\n\n" + detail,
        "FFmpeg 解码中断：\n\n" + detail);

    public static string StatusIdle => T("Idle — ready", "空闲");

    public static string StatusWaitingChart => T("Waiting for Task Manager chart", "等待任务管理器图表");

    public static string StatusNoFfmpeg => T("FFmpeg not found", "未找到 FFmpeg");

    public static string StatusPlaying => T("Playing", "播放中");

    public static string StatusBuffering => T("Buffering…", "缓冲中…");

    public static string StatusPaused => T("Paused", "已暂停");
}