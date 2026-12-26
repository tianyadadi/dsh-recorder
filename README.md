# 鲸语 JingYu — Windows 桌面录音 / 录屏悬浮球

桌面常驻小程序：一个可拖动的小鲸鱼娘悬浮球，点开就能**录音**、**录屏（含声音）**、区域录屏、截图。
不依赖 DeepSeek Harness，关掉 DSH 也能用；文件落到本地，不联网、不上传。

## 功能

- **录音**：麦克风 WAV（`音频文件/mic-时间.wav`）
- **录屏**：屏幕 H.264 + AAC 的 MP4（`视频/screen-时间.mp4`），支持全屏与拖框区域
- **声音来源三选一**（菜单单击循环切换，`source.txt` 保存）：
  - 麦克风（WASAPI）
  - 电脑声（WASAPI loopback 录默认播放设备，自动跟随耳机 / 扬声器）
  - 麦克风 + 电脑声（两路混音；麦克风走声纹过滤 + DeepFilterNet AI 降噪）
- **录音/录屏声音总开关**（`mic_on.txt`）
- **全局快捷键**（菜单项上直接显示）：

| 功能 | 快捷键 |
|---|---|
| 开始 / 停止录音 | `Ctrl+Alt+A` |
| 开始 / 停止全屏录屏 | `Ctrl+Alt+R` |
| 开始 / 停止区域录屏 | `Ctrl+Alt+V` |
| 区域截图 | `Ctrl+Alt+S` |
| 全屏截图 | `Ctrl+Alt+T` |

- 贴边隐藏：拖到屏幕四边会自动贴边并换成对应姿态的 Q 版形象（上吊绳 / 下趴着撑脸 / 左右挥手），鼠标悬停展开成正常浮窗
- 窗口区域按人物透明轮廓生成：透明处不占窗口、鼠标可穿透
- 托盘图标常驻，左/右键弹出菜单

## 运行环境

- Windows 10 / 11（x64）
- .NET Framework 4.8（系统自带，无需安装 SDK）
- 便携版 ffmpeg：放在程序目录 `ffmpeg\bin\ffmpeg.exe`（不加入 PATH）
- 可选：语音处理依赖（放在程序目录，自行准备）
  - `models/eres2netv2.onnx` + `pyenv\Scripts\python.exe`（sherpa-onnx 声纹过滤）
  - `bin/deep-filter.exe` + `models/bd.rnnn` / `models/std.rnnn`（DeepFilterNet 降噪）
  - `models/my_voice.wav`（自己的 10 秒声纹样本，缺失时跳过声纹过滤）
  - 缺少上述组件时自动降级：仍可录音、录屏、录电脑声

## 快速开始

1. 下载 / 构建后双击 `JingYu.exe`（或桌面快捷方式「鲸语」）
2. 桌面出现悬浮球，单击弹出菜单，选项后面直接标着快捷键
3. 需要切换麦克风：点「麦克风：系统默认（点击切换）」；切换声音来源：点「声音来源：xxx（点击切换）」
4. 输出默认在 `%USERPROFILE%\Videos\鲸语\`（可在 `config.ini` 的 `root=` 指定根目录，如 `root=D:\我的录屏`）

## 项目结构

```
Recorder.cs          主程序（WinForms 悬浮球 + 菜单 + 录制/合并逻辑）
WasapiRecorder.cs    WASAPI 采集（麦克风 / loopback 电脑声）
voiceprint_filter.py 声纹过滤（sherpa-onnx，输出 48kHz）
app.ico / tray.ico   exe/桌面图标、托盘图标
models/              形象素材（whale_girl*.png）与模型（自行放置，不进仓库）
config.example.ini   输出目录配置示例 → 复制为 config.ini
```

运行时状态文件（不进仓库）：`config.ini`、`source.txt`、`mic.txt`、`mic_on.txt`、`position.txt`、`_recorder.log`。

## 构建

```bat
cd /d <项目目录>
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe ^
  /win32icon:app.ico /out:JingYu.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll Recorder.cs WasapiRecorder.cs
```

## 已知限制

- 独占全屏的 3D 游戏里置顶窗会被盖住（系统限制）；建议游戏开「无边框窗口」。
- 不插耳机外放时，麦克风会拾到扬声器里的游戏声/队友声（混音里会出现两份、发浑）；想干净就戴耳机。
- 录屏默认 30fps、H.264 ultrafast；改 `Recorder.cs` 里 ffmpeg 参数可调。
- **只录成 MP4，不做直播推流**（推流请用 OBS 等）。

## 安全边界

- 不写注册表、不装服务、不装驱动、不改系统目录
- 不注入、不 Hook、不替换 DLL，不触碰系统应用
- 只读：屏幕画面、麦克风、系统默认播放设备的 loopback
- 只写：输出根目录与程序自身目录
- 不联网上传任何数据

## 更新日志

### 2026-12-26 · 声音来源三选一 + 修复录屏无声

- 菜单新增「声音来源：麦克风 / 电脑声 / 麦克风+电脑声」（单击循环切换，`source.txt` 保存）；「录屏声音：开/关」为总开关
- 电脑声走 WASAPI loopback 录默认播放设备（自动跟随耳机/扬声器），无声音的静默段自动补静音保证时长
- 麦克风轨仍走声纹过滤 + DeepFilterNet 降噪，与电脑声两路 amix 混合（电脑声不加增益）
- 修复：`voiceprint_filter.py` 原来输出 16kHz，DeepFilterNet 只认 48k，导致录屏音轨整段静音；现统一重采样回 48kHz
- 菜单项显示快捷键（Ctrl+Alt+A 录音 / R 全屏录屏 / V 区域录屏 / S 区域截图 / T 全屏截图）
- 菜单的「麦克风 / 声音来源 / 录屏声音 / 定时截图」改为单击循环切换，菜单保持打开
- 贴边形象按方向切换：顶部吊绳、底部趴着撑脸、左/右挥手；所有状态与浮窗同尺寸 88×101
- 托盘 / 桌面图标换成 Q 版鲸鱼娘（`tray.ico` 趴着整身、`app.ico` 捧花）
- 窗口 Region 按人物 alpha 轮廓生成，透明处不占窗口、鼠标可穿透；悬停展开不再被拉扁

### 2026-12-16 · 录屏增强

- 录屏时自动隐藏悬浮球：开始录制隐藏、停止立即恢复
- 新增 `Ctrl+Alt+V` 区域录屏；区域录制改用 crop 滤镜（修复部分环境输出 0 字节）
- 录完自动清理中间文件（`vp_*.wav` 等），目录只留 MP4 成品
- 新增「录屏声音：开 / 关」开关（`mic_on.txt`）

## 许可证与第三方组件

本项目源码采用 MIT 许可证（见 LICENSE）。运行时用到的第三方组件各自遵循其许可证：
便携版 ffmpeg（GPL/LGPL，自备）、DeepFilterNet、sherpa-onnx、3D-Speaker / eres2netv2 模型（见各自仓库）。
模型与二进制不随本仓库分发。

## 关键词

windows, screen-recorder, audio-recorder, wasapi, loopback, system-audio, microphone, desktop-app, csharp, winforms, floating-widget, deepfilternet, sherpa-onnx, voiceprint, deepseek-harness
