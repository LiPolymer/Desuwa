# 网页合成实验（`ava_webview`）

在「添加元素 → 壁纸 → 网页合成实验」添加实验卡片。离开编辑器后，Windows 实际桌面通过官方 WebView 显示带斜纹、文字和 CSS 脉冲点的内置离线测试卡。编辑器、图库和缩略图只显示占位，不创建浏览器。进入编辑、暂停、移除元素或换场景后停用当前浏览器；恢复时重新创建。其他平台、缺少运行库或拿不到离屏适配器时只显示占位。

## 这条分支在测什么

固定使用 MIT 的 [Avalonia.Controls.WebView 12.1.2](https://www.nuget.org/packages/Avalonia.Controls.WebView/12.1.2)，需要 Windows 10 1809 或更新及 [Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download-section)。通过 `EnvironmentRequested` 选 `ExperimentalOffscreen`，只接受官方 Windows WebView2 composition adapter，不回退原生 HWND。官方实现从 WebView2 composition controller 把帧转入可写位图，再经 Avalonia `CompositionCustomVisual` 绘制；不是给普通原生子窗口换个父级，也不是零拷贝 GPU 输出。见 [该版本宿主源码](https://github.com/AvaloniaUI/Avalonia.Controls.WebView/blob/12.1.2/src/Avalonia.Controls.WebView/NativeWebViewCompositorHost.cs)。

这是渲染实验，**不接收任意 URL 或自定义 HTML**。官方适配器会安装网页消息脚本，但公开控件没有完整的下载、权限、子帧和外部协议策略钩子；Desuwa 不连接任何网页消息处理。测试卡没有脚本、链接、表单或外部资源，有 CSP，只允许内联样式；应用取消非 `about:blank` 导航及弹窗。禁用输入和 DevTools，关闭系统账号 SSO；请求 InPrivate，独享 Desuwa 实验数据目录，不复用 Edge 用户配置。是否支持并应用 InPrivate 仍由安装的运行库决定；这个限制不允许引入外部内容。

## Windows 上怎么验

1. 加入测试卡，在它上面叠一块半透明纯色形状。退出编辑后，确认斜纹和脉冲从上层透出来，而不是网页整个覆盖扁平画布。
2. 给实验元素或父容器加圆角裁切、旋转和透明度，再实际运行桌面。确认文字和斜纹随变换，圆角外不漏像素。
3. 在实际 WorkerW 壁纸窗口验收，不只用独立 Avalonia 窗口。换场景、暂停恢复，再试跨屏与混合 DPI。
4. 分别做系统桌面截图和应用有效运行表面的捕获，核对是否包括网页。图库预览和缩略图故意只显示占位，不算合成失败。
5. 断网重复：内置卡片不需要站点或资源；未安装、或离屏适配器失败，应是占位而不是普通 HWND。

Linux Headless 能验证注册、场景往返和占位；Windows 交叉发布能验证编译和产物依赖。它们不证明实际网页像素、遮罩、WorkerW 或截图。
