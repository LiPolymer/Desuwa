# Desuwa.Mcp 壁纸创作

共编当前壁纸时，直接连接编辑器提供的 **Streamable HTTP** 服务，不需要启动 `Desuwa.Mcp.exe`。独立草稿仍用 **stdio** 和 `--workspace`，无需启动桌面外壳，默认只注册内置插件。使用非自包含发行版时，需要安装 .NET 10 和 ASP.NET Core 10 运行时。

## 与助手共编

1. 打开壁纸编辑器，点击撤销按钮左侧的 **MCP 协作** 连接图标，选择 **允许请求连接**。服务默认关闭，只监听 `127.0.0.1:17321`。如果提示端口被占用，先关闭占用端口的程序，不要连接未经确认的服务。
2. 将编辑器显示的地址复制到支持 Streamable HTTP 的客户端。例如：

```json
{
  "mcpServers": {
    "desuwa": {
      "type": "http",
      "url": "http://127.0.0.1:17321/mcp"
    }
  }
}
```

3. 让助手调用 `editor.attach`（无需参数）。核对双方显示的六位配对码，在编辑器选择 **只读** 或 **允许编辑**，让助手在同一 MCP 会话中再次调用 `editor.attach`。一次只授权一个会话。只读也能看到场景内容、本地路径和壁纸画面，请仅授权可信客户端。
4. 例如：「我负责背景，你调整我选中的时钟。先用 `editor.selection` 和 `scene.inspect(target)` 看选区，再用 `editor.capture` 看真实画面。不要改变我的选区，调完用 `editor.highlight` 指给我看。」`editor.reveal` 还会展开并滚动场景树。`scene.tree`、`scene.search`、`scene.measure` 分别返回层级、匹配项和当前显示器的 DIP 边界。截图只含场景，默认最长边 1600 像素，上限 2048。
5. `editor.context` 返回当前版本和忙碌状态。`scene.patch` 传读取时的 revision 和下方同格式的 operations，一批对应一次 Ctrl+Z。不同字段可合并，`setField` 还可用 `expected` 指定旧值。遇到冲突先重新读取，勿直接换版本重试。手势或输入未结束时请等待。`editor.changes(revision)` 返回两次读取之间的变化，保留最近 16 个版本；过期后重新读取。助手只能撤销或重做自己位于栈顶的操作。
6. 配对请求两分钟内有效，授权后 30 分钟未调用工具需重新配对。`editor.detach` 或删除 MCP 会话只释放授权；在协作菜单可以暂停读写或关闭监听，退出编辑器也会关闭服务。修改直接进入编辑器，沿用原有保存机制。实时模式不提供替换草稿、导入文件、另存和导出工具。

## 创作脚本

创作脚本仅通过 MCP 工具提供给 Agent。代码是同步 JavaScript 函数体，使用 `return` 返回结果。脚本不会嵌入壁纸，结果是普通组件、修饰器、变量和驱动器。

实时 HTTP 和独立 stdio 客户端使用相同工具：

- `script.describe()` 获取简短帮助，`script.describe({type:"clock"})` 查询字段和默认值。`script.describe({typescript:true})` 获取当前插件的类型声明，保存为 `desuwa.d.ts` 即可在外部编辑器使用。
- `script.evaluate({code})` 仅查询，适合过滤后返回少量结果。`return scene.elements("clock").map(e => [e.name, e.get("format")]);`
- `script.execute({revision,code})` 需要编辑授权和当前版本号。脚本在快照上运行，提交前再检查版本及权限；如有冲突，重新读取后再决定是否执行。返回 `{revision, operations, result}`，无操作时不产生撤销记录。

例如，在空白画布上创建一组共享透明度变量的时钟：

```js
const group = scene.create("container", { name: "时钟组" });
group.place({ left: 20, top: 20, width: 640, height: 180 });
const alpha = scene.variable("透明度", "number", 0.8);
for (let i = 0; i < 3; i++) {
    const clock = group.create("clock", { name: `时钟 ${i+1}`, format: "HH:mm" });
    clock.place({ left: i*210, top: 40, width: 200, height: 80 });
    clock.modifier("opacity").drive("opacity", [driver.variable(alpha)]);
}
return { group, count: group.children.length };
```

`scene.root` 是根容器，`scene.elements()` 按层级遍历非根元素，`scene.get(id)` 按 ID 查找。核心类型可省略 `desuwa.core:`，第三方类型使用完整 ID。用 `.set(...)`、`.place(...)`、`.rename(...)` 等方法写入，不要直接给属性赋值。返回新对象或它的 `.id` 可获得提交后的 GUID。`scene.patch(op)` 追加原生操作，原生操作不会回写到脚本的查询视图。

实时模式的 `scene.selection`、`canvas` 和 `.bounds` 来自执行前的当前显示器，单位为 DIP；新建元素要在提交后重新查询布局。独立模式没有选区，`canvas` 和 `.bounds` 为 `null`。

脚本不提供 CLR、文件、网络、动态求值或异步 API。单次最多 65,536 个代码字符、1,024 项操作；解释器限制 200,000 条语句、2 秒、32 MiB 分配和 128 层递归。这是进程内解释器的资源限制，不是操作系统沙箱。只执行可信代码；插件仍由宿主加载并执行。

## 独立草稿：启动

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

## 独立草稿：给 Agent 的第一个任务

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
