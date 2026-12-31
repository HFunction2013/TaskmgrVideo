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

- **解码交给 FFmpeg**：`rawvideo` 管道，并提前解码进预读缓冲，慢帧不再造成卡顿
- **`edgedetect` 与 `lut` 在滤镜图里完成**，播放器只负责上传灰度掩码
- **Direct2D** 把掩码变成预乘像素，用任务管理器的蓝色描边
- 覆盖窗口**不抢焦点、不吃鼠标**，任务管理器照常操作
- **同时播放声音**：另起一路 FFmpeg 把音轨解成 16 位立体声 PCM，送进系统默认输出设备（waveOut）；音量和静音键即时生效，没有音轨的视频保持静音

## 效果

| FFmpeg 解出的原始帧 | 同帧经边缘化之后 |
|---|---|
| ![source](docs/preview-source.png) | ![edges](docs/preview-edge.png) |

右图是播放器的真实输出（边缘掩码用任务管理器蓝着色，合成在深色背景上）。
示例素材来自 [picsum.photos](https://picsum.photos)。

下面这张是端到端工作流在 GitHub Actions 的 `windows-2022` 真实桌面上截的图——
霓虹线稿正画在实时的任务管理器 CPU 图表上：

![在 CI 桌面上实际运行的 TaskmgrVideo](docs/ci-e2e.png)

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

### 键盘快捷键

仅在任务管理器窗口处于前台且已加载视频时生效；播放器只接管下面这些键（不会再传给任务管理器），
其它键照常透传。

| 按键 | 作用 |
|---|---|
| `Space` | 暂停 / 继续（画面停在最后一帧，不会消失） |
| `→` / `←` | 前进 / 后退 5 秒 |
| `↑` / `↓` | 音量 +5 / −5（0–100，默认 100） |
| `M` | 静音开关 |

## 渲染后端

画面由外部叠加窗口绘制，实现与 [CS-LX/CPURacer](https://github.com/CS-LX/CPURacer) 的
`NativeExternalOverlay` 一一对应：

- `WS_POPUP` 窗口，扩展样式 `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`
- `DwmExtendFrameIntoClientArea(hwnd, -1, -1, -1, -1)`，把整个客户区变成玻璃，Direct2D 的逐像素 alpha 才真正显示
- `SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA)`，不再用 `UpdateLayeredWindow` 拷 DIB
- 每帧 `Clear` 成透明的 Direct2D `ID2D1HwndRenderTarget`

这正是已知能在那批“所有旧后端都画不出来”的 Windows 10 上出画的配置。

| 后端 | 绘制方式 | 说明 |
| --- | --- | --- |
| **外部叠加窗口**（默认） | CPURacer 同款置顶分层窗口 + DWM 玻璃 + Direct2D | 参考实现 |
| GDI 分层（兼容） | 置顶分层窗口，`UpdateLayeredWindow` | 仅保留，因为它能把合成结果导出成 PNG |

1.x 写入的 `Backend` 配置在加载时会自动迁移到外部叠加窗口。

## 实现要点

```text
TaskmgrTracker ──图表矩形──▶ LayoutMath ──解码尺寸──▶ FfmpegDecoder
      │                          │                        │
      │                     目标绘制矩形            预乘 BGRA 帧
      │                          ▼                        ▼
      └────────────────────▶ VideoOverlay ◀──── 预读缓冲中的帧 ┘
```

- `TaskmgrTracker` 找到 `TaskManagerWindow` → 最大的可见子窗口 `CvChartWindow`，缓存句柄，
  只有句柄失效才重新枚举；每帧成本是四次轻量查询
- `LayoutMath` 按视频宽高比把图表矩形映射过去，解码分辨率封顶约 1280×720，放大交给 Direct2D
- `FfmpegDecoder` 每个会话一个 FFmpeg 进程 + 读帧线程。FFmpeg **不再**按实时速度限速
  （去掉了 `-re`），而是尽量快地解码、跑滤镜，把帧塞进有界的预读缓冲 `FrameBuffer`
  （起播前先攒 0.5 秒，队列上限 1 秒且总内存不超过 64 MB）；队列满了读帧线程阻塞，
  FFmpeg 随之卡在管道写上，不会空转浪费 CPU
- UI 定时器按墙钟以目标帧率向缓冲要「该显示的那一帧」：解码跟不上就把时钟钉在最新一帧
  （稍微慢放，而不是跳帧）；界面卡顿则丢掉过时帧跟上节拍；覆盖层隐藏后再出现会直接跳到最新一帧；
  不循环的短片会先把缓冲区播完再报告结束。读帧线程用 256 项查找表把帧转成预乘 BGRA，
  UI 线程只拷贝要画的那一帧
- 滤镜链顺序为 `scale` →（`format=gray`、`edgedetect`、`dilation`、`lut`）→ `fps`，
  把 `fps` 放到最后，它重复出来的帧就不用再跑一遍边缘检测；对比度/亮度并进 `lut`，
  整条链只用 LGPL 滤镜（不含 `eq`），随包附带的 LGPL FFmpeg 也能直接工作
- 音频由另一路 FFmpeg 解码（`-vn -ac 2 -ar 44100 -f s16le pipe:1`），经 5 个 60 ms 的
  waveOut 环形缓冲播放；音量和静音在读取线程里以软件增益施加到每个数据块上
- 改变任务管理器窗口尺寸时，只有几何稳定约 0.5 秒才重建管道，并从当前播放位置续播
- 调试日志窗口播放时每秒一行，其中 `buf 队列/容量 skip 丢弃 under 解码欠帧` 反映预读缓冲状态

## 构建

```powershell
.\build.cmd                 # Debug
.\build.cmd Release         # Release
.\test.cmd                  # 单元测试 + 真实 FFmpeg 解码测试
.\pack-release.cmd          # 生成 dist\ 下四个压缩包（设置 FFMPEG_DIR 才会带上内置 FFmpeg）
```

需要 .NET 8 SDK。App 项目是 `net8.0-windows`（WinForms + Vortice Direct2D），
`TaskmgrVideo.Logic` 是纯 `net8.0`，所以滤镜图、布局计算、解码管道都能在任意系统上跑测试。

## 端到端检查（CI）

`.github/workflows/e2e.yml` 是手动触发（`workflow_dispatch`）的任务，跑在真实 Windows 桌面
（`windows-2022`）上：`tools/e2e/run-e2e.ps1` 启动任务管理器并用 UI Automation 切到
「性能 → CPU」，以无人值守方式运行播放器，截取桌面与图表区域截图，再从日志里确认真的出帧了。
日志、截图、任务管理器窗口树和 `summary.txt` 都会作为工作流产物上传。

harness 使用的无人值守参数：

```powershell
TaskmgrVideo.exe --e2e <秒数> [--video <文件>] [--ffmpeg <ffmpeg.exe>] [--log <文件>]
```

它会自动开始播放，不弹任何对话框、不打开日志窗口（以免把前台抢走），把调试日志写到 `--log`，
运行指定秒数后退出。

## 已知限制

- 覆盖层跟随当前可见的性能图表（CPU、内存……），不限定 CPU 页
- 窗口被切到后台时只是暂停渲染：解码把预读缓冲填满（≤ 1 秒）后就停在管道上等着；
  要彻底省 CPU 请在托盘点「停止播放」
- 声音走系统默认输出设备；没有音轨（或机器没有输出设备）时自动静音播放
- 快捷键由低级键盘钩子处理：任务管理器在前台且已加载视频时，空格 / 方向键 / M 归播放器

## 致谢

“在任务管理器上画画”的思路与分层 / Direct2D 窗口做法来自
[CS-LX/CPURacer](https://github.com/CS-LX/CPURacer)（CPU 曲线上的月球车）和
[svr2kos2/TaskmgrPlayer](https://github.com/svr2kos2/TaskmgrPlayer)。
本项目保留窗口部分，把游戏换成了 FFmpeg 边缘视频管道。

MIT 许可。