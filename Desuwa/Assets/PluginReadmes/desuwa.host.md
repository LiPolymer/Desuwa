# Desuwa 主界面

负责通过统一的 `PluginBuilder.Page(...)` 导航契约注册 Desuwa 宿主窗口的内置页面：

- **壁纸库** (`desuwa.host:gallery`)：管理、预览并向多台显示器应用壁纸场景。
- **素材库** (`desuwa.host:assets`)：统一管理本地图片、视频与图片集合。
- **插件** (`desuwa.host:plugins`)：查看、启用/禁用、安装或移除外部插件。
- **运行诊断** (`desuwa.host:diagnostics`)：实时监控进程 CPU / GPU / 内存与媒体解码状态。
- **设置** (`desuwa.host:settings`)：配置外观、多显示器帧率上限、开机自启与行为偏好。
