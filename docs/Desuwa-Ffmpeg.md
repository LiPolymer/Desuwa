# Desuwa · FFmpeg 视频

同一视频元素在一个会话内共享解码器、媒体时钟、音频输出和最新帧邮箱。封面复用静帧解码入口，不开启音频设备或 GPU。

## 透明素材

- 默认「跟随视频」保留源透明度：ProRes 4444 等直接解出 alpha；WebM VP8/VP9 alpha 交给 libvpx 软件解码。普通视频无需迁移。
- 「左彩图 / 右灰度遮罩」显式选择 MP4/MOV 中单轨 H.264 SDR 8-bit 4:2:0。经过视频裁切后的左右两幅各自宽高均为偶数；左半为颜色，右半为遮罩，黑透明、白不透明。范围使用视频声明，默认 limited range。不会按宽高比猜模式。
- 同一码流的颜色和遮罩可一并由 D3D11VA 解码。正常路径将解码纹理切片复制到可采样 NV12 纹理，再合成预乘 RGBA，不经 CPU 回读。左/上存在需要物理应用的裁切、或导入失败时可回读；启动无共享纹理桥/无硬解设备则使用软件。普通 SDR 的 P010 支持输出；不承诺 HDR 色调映射或 HEVC 辅助 alpha。
- 看「诊断 → 实际解码器 / 最近输出」。要验证真正的打包硬解，应见 **FFmpeg D3D11VA · 色彩+遮罩 / GPU**，而不是软件解码或仅 GPU 合成。

## 本地开发依赖

将与应用同架构的 FFmpeg 7.1 LGPL 共享库放到应用旁的 `ffmpeg/` 中，或设置本次运行的 `DESUWA_FFMPEG_DIR` 指向信任的绝对路径。无需 ffmpeg.exe。六个 DLL：`avutil-59.dll`、`swresample-5.dll`、`swscale-8.dll`、`avcodec-61.dll`、`avformat-61.dll`、`avfilter-10.dll`。构建需启用本地 file 协议、所需封装与解码器、abuffer/atempo/abuffersink，按需启用 libvpx 和 d3d11va。

win-x64 开发可核对 [FFmpeg-Builds 固定版](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-07-31-14-10) 的 `ffmpeg-n7.1.5-12-g1fdbca85aa-win64-lgpl-shared-7.1.zip`，SHA-256 `0f376f96fb38554ccefb1b2ae9c7c6a7b351f0e60a372b38262c320e8392c5d0`。此前离线核对 ZIP 和必需 PE 的架构、导入、libvpx 与 D3D11VA 编译能力；没有运行该 Windows 构建，也不能用于 ARM64。不将开发归档视作可直接再分发的依赖。

## 来源与分发

[OhMyLockScreen add5130](https://github.com/HelloWRC/OhMyLockScreen/commit/add5130) 仅作架构参考，透明 WebM 在该版本的软件解码不等于本项目的打包硬解。Desuwa 的接线、解码与着色器独立编写。托管绑定 [FFmpeg.AutoGen 7.1.1](https://www.nuget.org/packages/FFmpeg.AutoGen/7.1.1) 的[对应源码](https://github.com/Ruslan-B/FFmpeg.AutoGen/tree/d90d69ba6287e040ea09e68e0fc66c641ec77a34)和 LGPL 3／其引用的 GPL 3 文本是第三方声明，不更改本项目许可证；发布时保持独立可替换的 DLL。

不自动下载或发布原生 FFmpeg，运行时只接受明确的 LGPL 构建。参考 [FFmpeg 原始 7.1.6 源码](https://ffmpeg.org/releases/ffmpeg-7.1.6.tar.xz)、[Windows 候选源码](https://github.com/FFmpeg/FFmpeg/tree/1fdbca85aaea513c9cc6c14d347f76543346d3da)和[构建定义](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a99e8230eae00d1cee38f23076a7a1f55cd984e2)。另行分发前须核对实际构建配置、精确对应源码及构建材料、所有依赖及版权和许可通知、可替换性；参见 [FFmpeg 官方清单](https://ffmpeg.org/legal.html)。不默认接受 GPL/nonfree 构建。

## Windows 验收

在真实 D3D11 GPU 上播放有三段 0/50/100% 遮罩的 H.264，把视频放在纯色图层上检查输出。诊断必须同时显示真正的 D3D11VA 打包解码与 GPU 输出，并用系统 Video Decode 引擎交叉验证。测试双屏只共享一个播放器，检查禁用 GPU 后软件呈现、暂停恢复、音量、静音、变速与循环。Linux 像素和交叉发布不能替代这一步。
