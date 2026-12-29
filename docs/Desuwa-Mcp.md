# Desuwa.Mcp 壁纸创作

独立的 stdio 进程。一个连接维护一份内存草稿，启动时为空白场景。它复用宿主注册、场景序列化、预览和打包服务，不启动桌面外壳，不连接正在运行的可视化编辑器。默认只注册内置插件。

## 启动

在仓库根目录用 .NET 10 SDK 构建。

```powershell
dotnet build Desuwa.Mcp -c Release
```

在支持 stdio 的客户端添加以下配置，按实际位置替换两个绝对路径。启动编译好的 DLL，可避免构建日志进入协议流。

```json
{
  "mcpServers": {
    "desuwa": {
      "command": "dotnet",
      "args": [
        "D:/src/Desuwa/Desuwa.Mcp/bin/Release/net10.0/Desuwa.Mcp.dll",
        "--workspace", "D:/DesuwaDrafts"
      ]
    }
  }
}
```

使用专用、可信、单进程独占的工作目录，勿指向日常使用的壁纸库。可附加 `--plugins <目录>` 加载可信插件。插件运行本机代码，场景预览也会实例化组件。这里没有进程沙箱，不要加载不可信内容。依赖桌面后台服务的插件可能无法独立运行。

## 给 Agent 的第一个任务

> 打开 TidalLight，先看 1920×1080 原图和布局。保留山脊和日轮，把时钟改成 24 小时制，留出左侧 320 DIP 放图标。分别检查 16:9 和 21:9，裁剪放大时钟附近，确认文字没被切掉。保存为 tide-v2，导出壁纸包，告诉我还需要在真机检查什么。

1. 用 `scene.open` 选择 template（Blank、GradientClock、FluidDashboard、TidalLight）或通过 name 重开已保存的草稿。未保存时需显式 discard 才能切换。
2. 用 `scene.inspect` 取 revision 和原生 JSON。通过 `catalog.search` 查插件类型或预制件，再用 `catalog.describe` 查完整类型 ID 的字段、默认值、枚举、驱动槽与布局参数。缺省字段可能未写入 JSON。
3. 用 `scene.patch` 一次提交 1–256 个有序操作。下面的请求可直接用于全新连接。实际编辑请使用最新 revision。

```json
{
  "revision": 1,
  "operations": [
    {"op":"createElement","parent":"root","type":"desuwa.core:clock","name":"Time","as":"$c","fields":{"format":"HH:mm"}},
    {"op":"setPlacement","target":"$c","fields":{"left":90,"top":80,"width":360,"height":145}},
    {"op":"addModifier","target":"$c","type":"desuwa.core:typography","as":"$t","fields":{"fontSize":80}},
    {"op":"setField","target":"$t/foreground","field":"kind","value":"solid"},
    {"op":"setField","target":"$t/foreground","field":"color","value":"#FFFF7700"},
    {"op":"addModifier","target":"$c","type":"desuwa.core:opacity","as":"$o"},
    {"op":"createVariable","name":"Alpha","kind":"number","value":0.8,"as":"$alpha"},
    {"op":"setDriverStack","target":"$o","field":"opacity","drivers":[{"variable":"$alpha"}]},
    {"op":"expose","target":"$alpha","name":"Opacity"}
  ]
}
```

别名仅在本批有效。返回的 ids 可用于后续操作，固定子对象可用 GUID/字段名寻址。setOwned 接收原生子对象记录或列表。move 在同一集合内按零基索引重排。驱动栈按顺序替换，空数组清除。instantiatePrefab 使用注册表中的插件预制件 ID。其余操作见工具描述。

4. 用 `scene.validate` 检查引用和参数，用 `scene.measure` 获取场景坐标中的宿主包围盒。用 `scene.render` 获取相同信息和 PNG，可传 `{"width":1920,"height":1080,"crop":[80,60,400,200]}`。裁剪只影响图片。单边上限 8192，总像素最多 16777216。一次预览创建一个新的预览会话，时间、动画和实时数据会变化。
5. 失败批次不改变草稿。过期时重新 inspect。用 `scene.undo` / `scene.redo` 回退或恢复整批，最多回退 32 批。两者均传 revision 并返回新版本。打开场景会清空历史。
6. `scene.save` 和 `scene.export` 都接受 revision 和不带路径、后缀的 name。前者写入工作目录的 name.json，覆盖需 overwrite。后者生成不可覆盖的 name.desu.zip，可交给 Desuwa 导入。导出不会保存草稿。退出时内存草稿丢失。

## 素材与内置模板

把媒体文件放入工作目录的 inbox/，用 `assets.list` 查看候选文件、已导入素材和草稿。传文件名给 `assets.import`，把返回的 value 整体用作图片画刷等资源字段。导入独立于草稿历史。场景拒绝外部文件引用，分享时使用包含依赖的壁纸包。

模板从 SceneTemplates.Create 读入独立副本。确认设计后仍需把选定结果接入宿主的内置模板入口，MCP 不会改写 C# 或替换现有模板。Linux 预览需要 DejaVu Sans 与 DejaVu Sans Mono，中文另需对应字体。请在目标机器复核字体、视频、GPU 特效和桌面交互。
