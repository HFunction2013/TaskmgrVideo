# TaskmgrVideo

在 **Windows 任务管理器性能图表里播放视频** —— FFmpeg 解码，边缘检测把画面变成霓虹线稿，
再用一个点击穿透的覆盖窗口画在实时 CPU 曲线之上。

```text
任务管理器 → 性能 → CPU
┌───────────────────────────────────────────────┐
│  %  利用率                                     │
│  100 ┤                                         │
│      │      ╱╲    ┌─┐   ╱╲        ← 你的视频   │
│   50 ┤  ╱╲ ╱  ╲   │ │  ╱  ╲   ╱╲    被抽成边缘 │
│      │ ╱  V    ╲__╱ ╲_╱    ╲_╱  ╲             │
│    0 ┴──────────────────────────────────────   │
└───────────────────────────────────────────────┘
```

- **解码交给 FFmpeg**：`rawvideo` 管道 + `-re`，按原始帧率实时出帧
- **`edgedetect` 与 `eq` 在滤镜图里完成**，播放器只负责上传灰度掩码
- **Direct2D** 把掩码变成预乘像素，用任务管理器的蓝色描边
- 覆盖窗口**不抢焦点、不吃鼠标**，任务管理器照常操作

## 效果

| FFmpeg 解出的原始帧 | 同帧经边缘化之后 |
|---|---|
| ![source](docs/preview-source.png) | ![edges](docs/preview-edge.png) |

右图是播放器的真实输出（边缘掩码用任务管理器蓝着色，合成在深色背景上）。
示例素材来自 [picsum.photos](https://picsum.photos)。

## 环境要求

- Windows 10 2004 (20H1) / Windows 11，x64
- [FFmpeg](https://ffmpeg.org/download.html)：`ffmpeg.exe`（可选 `ffprobe.exe`）——用 `with-ffmpeg` 包时已内置，无需另装
- 四种发布包任选：
  - `TaskmgrVideo-<ver>-win-x64.zip` —— **约 1 MB**，需要 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0)
  - `TaskmgrVideo-<ver>-win-x64-with-ffmpeg.zip` —— **约 70 MB**，同上，另附内置 FFmpeg（LGPL 共享构建）
  - `TaskmgrVideo-<ver>-win-x64-standalone.zip` —— **约 66 MB**，自包含，不需要装任何运行时
  - `TaskmgrVideo-<ver>-win-x64-standalone-with-ffmpeg.zip` —— **约 135 MB**，同上，另附 FFmpeg

  电脑上已经装了 FFmpeg（在 `PATH` 里）就用小包；没装或不想折腾就用 `with-ffmpeg` 包，解压即用。内置的二进制放在 exe 同级的 `ffmpeg\` 目录，会被自动优先使用；这点体积基本全是 libavcodec，不是播放器本身。

`ffmpeg.exe` 放在以下任一位置即可：

1. `TaskmgrVideo.exe` 同目录，或 `ffmpeg\`、`ffmpeg\bin\`、`tools\` 子目录
2. 任意 `PATH` 目录
3. 或用「高级 → 设置 ffmpeg 路径…」指定

## 使用

1. 解压后运行 `TaskmgrVideo.exe`（常驻托盘）
2. 打开 **任务管理器 → 性能 → CPU**
3. 托盘 → **选择视频…**，再点 **播放视频**（或双击托盘图标）
4. 切到任务管理器：图表在前台时自动开始播放，任务管理器失去焦点时自动隐藏

托盘菜单：

| 菜单项 | 作用 |
|---|---|
| 播放视频 / 停止播放 | 启动或结束解码会话 |
| 选择视频… | 选择源文件（mp4 / mkv / mov / webm / avi / gif …） |
| 循环播放 | 循环（默认开） |
| 缩放方式 | 铺满（裁切，默认）· 适应（留边）· 拉伸 |
| 样式 | 仅边缘线条（默认）· 原始画面 |
| 边缘颜色 | 任务管理器蓝（默认）· 白色 · 琥珀 |
| 边缘强度 | 低 · 中 · 高，控制保留多少细节 |
| 背景压暗 | 关 · 浅 · 深 |
| 高级 | 状态、FFmpeg 路径、调试描边、**调试日志窗口**、语言（English / 简体中文） |

配置保存在 `%APPDATA%\TaskmgrVideo\settings.json`。

## 渲染后端

画面由三种叠加后端之一绘制（托盘菜单 → **渲染后端**）：

| 后端 | 绘制方式 | 说明 |
| --- | --- | --- |
| **图表子窗口**（默认） | `WS_CHILD` 子窗口挂进 `CvChartWindow`，用 `UpdateLayeredWindow` 做透明度混合 | 不与任务管理器争置顶，旧版 Windows 10 上唯一可靠的后端 |
| GDI 分层（兼容） | 置顶分层窗口，`UpdateLayeredWindow` | 仅作保留；部分系统上任务管理器永远盖住它，什么都看不到 |
| Direct2D（快） | 置顶分层窗口，Direct2D hwnd 渲染目标 | 快，但在部分 Windows 10 版本上完全没有输出 |

子窗口在追踪器拿到图表句柄后的第一个 tick 创建。`WS_CHILD` 窗口不能直接以别的进程的窗口为
父窗口创建（会返回错误 5），所以先建无父弹出窗口、再 `SetParent` 挂进图表。创建失败只写调试
日志，不再静默退回置顶窗口。置顶后端每秒检查一次 z 序，发现任务管理器压在上面就重新抬升自己。

## 诊断

**高级 → 渲染自检（3 秒）** 会用与视频完全相同的绘制路径铺一块纯色实心块，即使暂停播放、即使
任务管理器不在前台也会绘制。铺块期间它会回读桌面像素并写一行日志：

```text
[probe] screen under overlay: match 100.0% (want 12,125,187, got 13,124,186) | z-order me #3 taskmgr #7 | taskmgr topmost=False | dpi 96 | overlay gdi=visible ...
```

`match` 接近 100% 说明像素确实上了屏，问题只可能在描边遮罩；`match` 很低且 `taskmgr` 的 z 序
排在前面，说明窗口被盖住了。1.4.2 之前写入的 `"Backend": "Gdi"` 配置会在加载时自动迁移到图表子窗口。

## 实现要点

```text
TaskmgrTracker ──图表矩形──▶ LayoutMath ──解码尺寸──▶ FfmpegDecoder
      │                          │                        │
      │                     目标绘制矩形            预乘 BGRA 帧
      │                          ▼                        ▼
      └────────────────────▶ VideoOverlay ◀──── 最新一帧 ┘
```

- `TaskmgrTracker` 找到 `TaskManagerWindow` → 最大的可见子窗口 `CvChartWindow`，缓存句柄，
  只有句柄失效才重新枚举；每帧成本是四次轻量查询
- `LayoutMath` 按视频宽高比把图表矩形映射过去，解码分辨率封顶约 1280×720，放大交给 Direct2D
- `FfmpegDecoder` 每个会话一个 FFmpeg 进程 + 读帧线程，用 256 项查找表转预乘 BGRA 后在锁内发布，
  渲染慢就丢帧，不会越积越卡
- 改变任务管理器窗口尺寸时，只有几何稳定约 0.5 秒才重建管道，并从当前播放位置续播

## 构建

```powershell
.\build.cmd                 # Debug
.\build.cmd Release         # Release
.\test.cmd                  # 单元测试 + 真实 FFmpeg 解码测试
.\pack-release.cmd          # 生成 dist\ 下四个压缩包（设置 FFMPEG_DIR 才会带上内置 FFmpeg）
```

需要 .NET 8 SDK。App 项目是 `net8.0-windows`（WinForms + Vortice Direct2D），
`TaskmgrVideo.Logic` 是纯 `net8.0`，所以滤镜图、布局计算、解码管道都能在任意系统上跑测试。

## 已知限制

- 覆盖层跟随当前可见的性能图表（CPU、内存……），不限定 CPU 页
- 窗口被切到后台时不会停止解码，需要省 CPU 请在托盘点「停止播放」
- 音频被忽略（`-an`）

## 致谢

“在任务管理器上画画”的思路与分层 / Direct2D 窗口做法来自
[CS-LX/CPURacer](https://github.com/CS-LX/CPURacer)（CPU 曲线上的月球车）和
[svr2kos2/TaskmgrPlayer](https://github.com/svr2kos2/TaskmgrPlayer)。
本项目保留窗口部分，把游戏换成了 FFmpeg 边缘视频管道。

MIT 许可。