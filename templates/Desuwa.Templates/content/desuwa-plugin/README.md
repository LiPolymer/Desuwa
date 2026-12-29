# Desuwa Plugin Template

TemplateDescription

## 本地调试

1. 在 Desuwa 仓库中运行 `tools/deployDevBuild.ps1`，将调试版宿主部署到本地并配置用户级环境变量 `DESUWA_DEV_BUILD_DIR`（重启 Rider / 终端后生效）。
2. 直接按 **F5**（使用 `Properties/launchSettings.json` 中的 `Desuwa` 配置），宿主会通过 `--extPlugDir` 加载当前输出目录中的插件。

## 打包分发（`.desup`）

```powershell
dotnet build -c Release -t:PackDesuwaPlugin
```

产物位于 `bin/Release/DesuwaPlugin-0.1.0.desup`，可直接在 Desuwa「插件」页面拖入或通过「从本地安装…」安装。
