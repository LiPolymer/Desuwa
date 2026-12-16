# 网页元素（Windows）

在「添加元素 → 壁纸 → 网页」添加。选中元素，在检查器输入绝对 HTTP(S) 网址，点「应用」或按 Enter，留空可清除。编辑画布、封面和图库预览只显示占位，不访问网站；离开编辑器后，实际运行的 Windows 桌面才加载。进入编辑、解除挂载或暂停会关闭当前网页，恢复时重新加载已保存的地址。

## 边界

- 原生 HWND 网页不参与 Avalonia 的像素合成。请用不与其他元素重叠的轴对齐矩形；不支持网页本身的透明度、裁剪、遮罩、旋转或画布截图，也不保证与其他绘制层的 Z 顺序。Explorer 仍负责桌面输入；此元素不提供浏览器工具栏或交互模式开关。
- 只允许不含凭据的 HTTP(S) 页面导航；拒绝弹窗、外部协议、下载和网页权限。不提供脚本桥、宿主对象、本地文件映射或 DevTools。页面静音；使用 Desuwa 独立数据目录下的 InPrivate 控制器，不复用 Edge 或其他应用登录配置。
- 非 Windows、无运行库、初始化/导航失败时显示占位。微软 [WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download-section) 由系统或用户安装，本项目不内置或自动安装运行库。

## 依赖与来源

依照 [BeyondDimension/Avalonia.WebView2，785b366](https://github.com/BeyondDimension/Avalonia.WebView2/tree/785b36643f7fd92dd3789b9311d8ffa8354895e9) 的 HWND/控制器边界方案，用当前 Avalonia 12 API 编写了精简的宿主，保留其 MIT 声明。项目的 [2025 年 Avalonia 包](https://www.nuget.org/packages/WebView2.Avalonia/1.0.3240.44-preview.250526.1) 是针对 Avalonia 11 的，不加载其包装 DLL：VisualRoot 与焦点回调签名不再兼容。Windows 只引用它配套的 [WebView2.NativeAssets.Win32 1.0.3240.44-d250526.1](https://www.nuget.org/packages/WebView2.NativeAssets.Win32/1.0.3240.44-d250526.1)；原生 loader 与微软 Core SDK 的许可和声明随产物输出，不包含 CEF 或完整浏览器。

Windows 上默认构建 Windows TFM。从其他平台交叉发布时使用 `dotnet publish Desuwa/Desuwa.csproj -c Release -r win-x64 -p:DesuwaWindowsWebView=true`；普通跨平台构建仅含占位。

## Windows 实机验收

安装 Evergreen，添加 `https://example.com/`；选择、移动、编辑地址时应只见占位，离开编辑后才见网页。切换场景、暂停恢复、重进编辑，并在不同 DPI 的显示器上核对边框、遮盖和桌面输入范围，确认无遗留窗口。另测缺运行库、HTTP(S) 重定向及被拦截的弹窗/下载/外部协议。Linux Headless 和 Windows 交叉发布都不能替代实际 Windows 挂载。
