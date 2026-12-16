# Desuwa · FFmpeg 视频

同一视频元素在一个会话内共享解码器、媒体时钟、音频输出和最新帧邮箱。封面复用静帧解码入口，不开启音频设备或 GPU。

## 透明素材

- 视频元素可勾选「禁用透明通道」，显示素材自身的完整彩色画面（不会把透明区填成指定底色）。默认不勾选；WebM 在此模式下不解码透明通道。播放和首帧预览都使用该设置。

- 视频元素直接识别源文件的透明度。透明 VP9 WebM 可以在支持此码流的 Windows GPU 上用 D3D11VA 分别解码彩色帧与 Matroska BlockAdditional 中的遮罩帧。播放器按时间戳与可见尺寸配对；GPU 分别采样彩色纹理与完整范围的遮罩亮度，再输出预乘透明图像。
- 两路无法硬解或不能可靠配对时，从当前播放位置重新打开为 libvpx 软件解码，不把无 Alpha 的原生 VP9 解码结果显示为不透明。只有呈现路径失败而硬解纹理仍可读取时，可保留两路硬解并回读合成。透明 VP8 WebM、ProRes 4444 等保留原生软件透明；不承诺 HEVC Alpha、HDR 或特定 GPU 的 VP9 支持。
- 已移除实验性的左右拼接遮罩。旧场景仍可打开；旧选项不再保存，原视频如不带原生透明度，就按完整画幅不透明播放。要恢复原有透明外观，请替换为真正带 Alpha 的视频素材。
- 「诊断 → 实际解码器 / 最近输出」中的 **FFmpeg D3D11VA · VP9 色彩+Alpha / GPU** 分别说明两路确实收到硬解帧、输出确实走 GPU。CPU 输出不等同于软解；看到 libvpx 则是软件解码。

## 原生依赖与构建获取

应用默认从应用旁的 `ffmpeg/` 加载同架构的 FFmpeg 7.1 LGPL 共享库，或从本次运行的 `DESUWA_FFMPEG_DIR` 指向的信任绝对路径加载。无需 `ffmpeg.exe`。六个 DLL：`avutil-59.dll`、`swresample-5.dll`、`swscale-8.dll`、`avcodec-61.dll`、`avformat-61.dll`、`avfilter-10.dll`。构建需启用本地 file 协议、所需封装与解码器、abuffer/atempo/abuffersink，按需启用 libvpx 和 d3d11va。

`win-x64` 构建与发布默认通过 `Desuwa.Media/Native.props` 自动下载并校验 [FFmpeg-Builds 固定版](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-07-31-14-10) 的 `ffmpeg-n7.1.5-12-g1fdbca85aa-win64-lgpl-shared-7.1.zip`（SHA-256 `0f376f96fb38554ccefb1b2ae9c7c6a7b351f0e60a372b38262c320e8392c5d0`），缓存于 `Desuwa.Media/obj/ffmpeg/`，并将六个 DLL 复制到输出和发布目录的 `ffmpeg/` 下、`LICENSE.txt` 复制到 `licenses/FFmpeg-LICENSE.txt`（保持独立可替换，不打入单文件）。可通过 `-p:DesuwaFetchFfmpeg=false` 关闭自动获取，或用 `DesuwaFfmpegZipUrl`、`DesuwaFfmpegCacheDir` 覆盖地址与缓存路径；本地非发布构建若已设置 `DESUWA_FFMPEG_DIR` 会自动跳过下载。非 `win-x64` 目标（如 `win-arm64`）会在构建与发布时输出警告并跳过自动获取，需手动提供对应架构的共享库。此前离线核对过该 ZIP 与必需 PE 的架构、导入、libvpx 与 D3D11VA 编译能力，不能用于 ARM64。

## 来源与分发

[Matroska Block Addition 映射](https://www.matroska.org/technical/block_additional_mappings.html)与 [FFmpeg 7.1 的 libvpx 实现](https://ffmpeg.org/doxygen/7.1/libvpxdec_8c_source.html)说明 VP9 遮罩的数据来源。[OhMyLockScreen](https://github.com/HelloWRC/OhMyLockScreen/commit/8752a03)仅作能力参考，Desuwa 的解码配对与着色器独立编写。托管绑定 [FFmpeg.AutoGen 7.1.1](https://www.nuget.org/packages/FFmpeg.AutoGen/7.1.1) 的[对应源码](https://github.com/Ruslan-B/FFmpeg.AutoGen/tree/d90d69ba6287e040ea09e68e0fc66c641ec77a34)和 LGPL 3／其引用的 GPL 3 文本是第三方声明，不更改本项目许可证；发布时保持独立可替换的 DLL。

`win-x64` 默认在构建与发布时自动拉取并随 `ffmpeg/` 输出上述固定 LGPL 共享库（独立可替换，不打入单文件），运行时只接受明确的 LGPL 构建。参考 [FFmpeg 原始 7.1.6 源码](https://ffmpeg.org/releases/ffmpeg-7.1.6.tar.xz)、[Windows 候选源码](https://github.com/FFmpeg/FFmpeg/tree/1fdbca85aaea513c9cc6c14d347f76543346d3da)和[构建定义](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a99e8230eae00d1cee38f23076a7a1f55cd984e2)。对外正式分发前须核对实际构建配置、精确对应源码及构建材料、所有依赖及版权和许可通知、可替换性；参见 [FFmpeg 官方清单](https://ffmpeg.org/legal.html)。不默认接受 GPL/nonfree 构建。

## Windows 验收

1. 在实际 D3D11 GPU 上导入带 0/50/100% 透明区域的 VP9 WebM，并叠在纯色元素上。检查完全透明、半透明和不透明区域、移动渐变边缘；记录诊断中的 **FFmpeg D3D11VA · VP9 色彩+Alpha / GPU**，与系统「Video Decode」利用率对照。
2. 暂停恢复、切换素材后恢复，并观察至少两个循环接缝；两路不得错位或残留上一轮内容。壁纸视频没有手动跳转控件；能触发的话，另检查硬件恢复后按当前进度重新定位。
3. 使用没有 VP9 硬解能力的适配器启动，确认诊断切换到 libvpx 且透明像素保持一致。再分别测普通不透明视频、透明 VP8/ProRes 与同元素双屏共享；有音轨时也验证音量、静音和循环。
4. Linux 像素验证或 Windows 交叉发布都不能替代真实 Windows 显卡测试。

## 播放同步组

- 视频检查器中的「同步组」默认留空。选择建议，或输入名称并按 Enter 提交；名称区分大小写，首尾空白忽略。只有元素上的名称写入场景；没有独立的组配置文件。退出组时提交空名称即可。
- 同一个正在运行的桌面中，来自不同壁纸场景的同名组共用一个 1× 单调时钟。每组在首次使用时创建，运行中即使没人播放也继续计时；重启后按元素配置重新创建。独立的预览场景不会修改桌面的时钟。
- 同步的是媒体秒数，不要求相同帧率或片长。每个成员独立解码，按各自的「循环播放」设置取模或停在末帧；屏幕各自呈现，不保证同一刷新帧上翻页。组内不使用元素的独播倍速，退出组后恢复该设置。
