# Desuwa · 运行时与类调用图

按 `SceneId → SceneSession → SceneSurface → ElementContext` 追踪一张壁纸。框内实线表示创建或调用，虚线表示通知、回调或读取；框间箭头标出跨阶段的入口。相同类名在不同阶段表示同一对象的不同职责，不代表额外实例。

Windows 视频播放和封面需要与应用架构匹配的 `libmpv-2.dll`（[mpv 0.42.0 官方 Windows LGPL 版](https://github.com/mpv-player/mpv/releases/tag/v0.42.0)，x64 或 ARM64）。开发构建自动下载并验证，`-p:DesuwaFetchLibMpv=false` 可关闭。`dotnet publish` 不捆绑此库；将 DLL 放到应用程序旁即可启用，也可替换为接口兼容的版本。请勿把开发输出目录作为安装包分发。官方发布页将该二进制标为 LGPLv3；另行再分发前须核对库及依赖的对应源码、构建说明、版权声明与许可条款。

视频与图片均可在「插值算法」选择邻近、双线性、中等或高质量，切换时不中断播放。未保存该选项的旧场景保持视频双线性、图片邻近。多屏共享播放时，按活动屏中最大的显示需求输出画面；明显缩小时可先缩小合成纹理，邻近采样和原尺寸显示不做这一步。

```mermaid
flowchart TB
    subgraph boot["01 · Desuwa 启动与注册"]
        direction TB
        app[App] -->|Initialize| loader[PluginLoader]
        loader -->|Load| plugins[CorePlugin / MissingContentPlugin]
        plugins -->|Register| builder[PluginBuilder]
        builder --> registry["PluginRegistry<br/>元素、布局、修饰器、服务、迁移"]
        app -->|OnFrameworkInitializationCompleted| env["AppSettings · SceneLibrary · MainWindow"]
        env --> desktop[DesktopService]
        env --> mv[MainViewModel]
        registry --> desktop
        mv --> pages["GalleryViewModel · DiagnosticsViewModel"]
    end

    subgraph mount["02 · 桌面挂载与逐屏策略"]
        direction TB
        ds[DesktopService] -->|Enable| av[AvaloniaDesktopHost]
        av -->|Start / Attach| coup["DesktopCoupCoordinator<br/>Windows 桌面、拓扑、输入"]
        av -.->|窗口工厂| make[DesktopService.CreateDesktopWindow]
        make -->|ResolveSceneId| slots["DisplayAssignmentStore<br/>DisplaySlot.Wallpaper"]
        make -->|Create| mounts[DesktopMountManager]
        mounts -->|Acquire / ReleaseSurface| runtime[SceneRuntimePool]
        mounts -->|CreateSurface| ss1[SceneSession]
        mounts --> entry["MountedMonitor<br/>Instance · DesktopWindow · Surface"]
        entry -->|Window.Content| surface1[SceneSurface]
        mounts -->|Configure| policy[DesktopPlaybackPolicy]
        policy -->|Evaluate| pause[WallpaperPauseMonitor]
        policy -->|SetAutomaticPause / 帧率模式| surface1
        entry -.->|Closed| mounts
        av -.->|UnderlayPointerObserved| ds
        ds -->|PreviewPointer| surface1
    end

    subgraph data["03 · 实例与文档所有权"]
        direction TB
        pool[SceneRuntimePool] -->|Acquire 按场景 ID 复用| instance[SceneRuntimeInstance]
        pool -->|TryPrepareReload / CommitReload| replacement["替换实例 · 独立 Session"]
        swap[DesktopMountManager.Swap] -->|Replace / Commit 或回滚| replacement
        instance --> storage[ScenePersistence]
        storage -->|Load / Save| file[SceneFile]
        file --> codec[SceneSerializer]
        storage --> doc["SceneDocument<br/>Root · Element · Arrangement · Modifier"]
        doc -.->|SceneObserver 通知| storage
        instance --> session[SceneSession]
        session -->|Document| doc
        session --> services["SessionServices.GetService<br/>PluginRegistry.CreateService"]
        session -->|CreateSurface / Dispose| surfaces["SceneSurface × N<br/>由 Session 统一计数与回收"]
        pool -->|最后一屏退出| retire["Retire · Flush · DisposeSessionOnly"]
        retire -->|保存失败保留唯一写入者| pending[PendingStorage]
    end

    subgraph edit["04 · 编辑与图库的不同入口"]
        direction TB
        editor[DesktopService] -->|Open| es[EditorSession]
        es -->|SetEditing| live["正在挂载的 SceneSession<br/>共用原文档和各屏 Surface"]
        es -->|每屏输入画布| overlay[EditorOverlayWindow]
        es -->|Add| workspace[EditorWorkspace]
        overlay -->|Canvas| workspace
        workspace -->|每屏| layer["EditorLayer · GizmoSlot"]
        es --> tools["InspectorSession · HierarchyCommands"]
        tools -->|属性和结构变更| live
        gallery[GalleryViewModel] --> previews[GalleryPreviews]
        previews -->|缓存命中| cache[CoverCache]
        previews -->|CreateAsync| preview[GalleryPreview]
        preview -->|新建隔离会话| gallerySession["SceneSession<br/>Preview 或 Thumbnail"]
        preview -->|LoadAsync| still["PreviewMedia · PreviewFrame<br/>缩略图静态，动态预览至多一路静音视频"]
    end

    subgraph tree["05 · Framework 每屏挂载树"]
        direction TB
        surface[SceneSurface] -->|Document.Root| host[ElementHost]
        host --> ctx["ElementContext<br/>Parent · Lifetime · Services · Clock"]
        host -->|注册表工厂 / Mount| view["元素 View · IElementView"]
        view --> container[ContainerView]
        container --> arrangement[ArrangementHost]
        arrangement -->|CreatePresenter| layout["IArrangementPresenter<br/>Free · Stack · Grid"]
        arrangement -->|Reconcile 子元素，复用已有 Host| host
        host -->|Start / Reconcile| chain[ModifierChain]
        chain --> mod["ModifierMount · ModifierContext<br/>包装层与 Runtime"]
        surface -.->|PresentationChanged / PausedChanged| ctx
        ctx -.->|InvalidatePresentation| filters["祖先上下文 · FilterLayer"]
        host -->|Dispose| stop["Context.End · Lifetime.Cancel · Unmount"]
    end

    subgraph frame["06 · 会话级调度与逐屏呈现 · UI 线程"]
        direction TB
        owner[SceneSession] --> scheduler[SceneScheduler]
        scheduler --> clock["SceneClock<br/>Stopwatch · 截止时间优先队列"]
        wake[SceneWakeup] -->|Schedule / Cancel| clock
        clock -.->|期限变更| plan[SceneScheduler.Reschedule]
        pacer["FramePacer × N<br/>挂载、可见、最小化、暂停"] -->|UpdateVisibility| scheduler
        scheduler -->|有可呈现表面才 SetRunning| clock
        pacer -->|需求变化| plan
        plan -.->|读取 NextDeadline 和各屏 NextFrame| select{"最近期限"}
        select -->|无需求| idle[停止排帧与计时]
        select -->|未来期限| timer["SceneTimer · 单次唤醒<br/>Windows 10 1803+：高分辨率等待计时器<br/>其他平台：长等待用 DispatcherTimer"]
        timer -.->|OnTimer 回到 UI 线程重算| plan
        timer -.->|到期则先 DispatchDue，不必空绘制| due
        select -->|到期或平台粗计时的近期窗口| raf["TopLevel.RequestAnimationFrame<br/>共享 Avalonia MediaContext"]
        raf -.-> pulse[SceneScheduler.Pulse]
        pulse -->|1. DispatchDue 处理新增到期项| due["到期回调：ImagePlayback.Wake"]
        due -->|发布变化| request[ElementContext.RequestFrame]
        request -->|合并同一 Owner 和 Callback| pacer
        pulse -->|2. 本轮有需求的各屏| deliver[FramePacer.Deliver]
        deliver -->|到期的一次性请求| present["VideoView.Present / ImagePresentation.Present"]
        deliver -->|正 delta，最多 100 ms| tick["ElementContext.FrameTick<br/>ModifierContext.FrameTick"]
        present --> draw["InvalidateVisual → Avalonia Render"]
        tick --> draw
        pulse -->|3. 重算下次期限| plan
    end

    subgraph media["07 · CorePlugin 共享内容与局部交互"]
        direction TB
        vv["VideoView × N"] -->|Acquire / Release| vs[VideoPlaybackService]
        vs -->|按 VideoElement 引用| vp["VideoPlayback<br/>UpdateDemand 取活跃屏最高需求"]
        vp -->|Update| engine["Desuwa.Media · MpvPlayer<br/>单一音频源与播放时钟"]
        engine -->|按需求渲染或跳过| output[VideoOutput]
        output -->|D3D11| gpu["Desuwa.Graphics.Avalonia<br/>GpuTexturePool · GpuBridge"]
        gpu -->|合成线程快照| bitmap[Bitmap]
        output -->|软件输出| bitmap
        bitmap -->|发布最新帧| buffer[VideoImage]
        vv -->|Present 时 Acquire / Release| buffer
        vv -->|FrameAvailable| request
        probe["导入与封面 · VideoProbe"] -->|静音提取首帧| engine
        vp -.->|Publish / FrameAvailable| vv
        iv[ImageView / SlideshowView] -->|Acquire| ims[ImagePlaybackService]
        ims -->|每个视图| ip[ImagePresentation]
        ims -->|按元素引用| im["ImagePlayback<br/>GIF 帧时长、换片与渐变相位"]
        im -->|Advance| ab[AnimatedBitmapPlayer]
        im -->|Schedule| iw[SceneWakeup]
        im -.->|Publish / Request| ip
        ip -->|手动暂停时冻结| snap[FrameSnapshot]
        rt[RotateRuntime / FloatRuntime] --> phases[MotionPhases]
        phases -.->|Elapsed| sc[SceneClock]
        hover["Hover / Parallax"] -.->|局部指针与帧回调| local[ModifierContext]
    end

    subgraph stats["08 · 只读诊断"]
        direction TB
        diag[DiagnosticsViewModel] -->|CreateSampler| factory[DesktopService]
        diag -->|Sample| sample[DesktopSampler]
        factory --> sample
        sample -.->|每屏统计| counters["SceneSurface.DeliveredFrames<br/>VideoView.PresentedFrames"]
        sample -.->|按引用去重| metrics["VideoPlaybackMetrics<br/>解码器、更新、跳过、发布、软件输出字节"]
        diag --> report["DiagnosticsPage · Report"]
    end

    boot -->|DesktopService.Enable| mount
    mount -->|按 sceneId 获取实例| data
    data -->|编辑复用，图库另建| edit
    data -->|SceneSession.CreateSurface| tree
    tree -->|可见性、期限与呈现请求| frame
    frame -->|生产与交付的具体实现| media
    media -.->|读取计数，不订阅 FrameTick| stats
```
