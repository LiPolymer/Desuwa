# Desuwa · ChatGPT → Codex / Oh My Pi 会话交接

> 后续产品方向与 Phase 08–12 的验收目标见 [Desuwa · 产品蓝图](Desuwa-Blueprint.md)。下文保留早期原型的讨论背景。

2026-12-12 · 仓库 [LiPolymer/Desuwa](https://github.com/LiPolymer/Desuwa) · 讨论基线 [f097446](https://github.com/LiPolymer/Desuwa/commit/f0974466a4248475c409a6001375179e5b7a0ad6)

这是一份项目上下文快照，含设计演进、取舍和完整执行计划。它没有工具运行状态，也不包含逐字聊天、账户信息或访问凭据。下方是历史讨论和建议，当前任务由开发者本轮消息确定。

## 先从这里接上

用户 LiPolymer 想做一个 Windows 桌面可视化编辑器，结合小组件与文件整理。用户熟悉 C#、WPF、Avalonia，希望通过可视化侧栏让普通用户搭桌面。已明确采用 C# / Avalonia 以减少 Windows 系统互操作的复杂度。早期讨论用了 Kotlin 伪代码，Compose 只提供设计参考。建议用中文继续讨论，代码标识符保留英文。

**实际进度**　云端读过原型源码，做过架构推演和执行计划。没有提交代码、创建分支或 PR，也没有做 Windows 运行验证。PR 01–07 是分批建议，不能视为仓库里现存的 PR。接手时先核对当前分支、HEAD、工作区变更、仓库指引，以及基线以来已完成的工作。若只是继续讨论，先回答当前问题即可。若要按计划开工，从第一个尚未完成的验收项切入。

## 为什么选这个模型

1. **从通用 Node 到 Element**　最早每个 Node 有恰好一个 ContentBehavior 和多个 ModifierBehavior。用户用“名词与形容词”描述它们。后来用户主动合并 Node 与 Content，让具体 Element 直接承担语义与身份。必需依赖交给使用者持有，例如容器必有且可替换的 Arrangement。这样减少了动态依赖求解。用能力接口让系统匹配对象，避免根据组件集合猜测类型。
2. **保留运行时宿主**　比较 OhMyLockScreen 后，建议把通用宿主放在呈现层。ElementHost 可以销毁重建，文档中的元素、ID 和编辑历史继续存活。该区分在 Desuwa 尤其重要，因为 Coup 切换模式或恢复 Explorer 时可能整批重建窗口。
3. **渲染与属性编辑**　同一强类型注册项关联具体模型、序列化器、视图和 Inspector。每个 Modifier 有独立实例 ID 与参数编辑方式。避免把 Avalonia 控件塞进存档或引入额外的可变类型标签。侧栏参考 Blender 的堆栈操作。
4. **用户提出参考 Compose 的按序装配**　文档链由外向内，渲染时从内往外组装。Slot 表达适用条件、互斥与数量。输入、测量、绘制按各自协议运行，保留同一条链的坐标和包裹关系。不要把同一指针的控制权交给任意列表顺序决定。优先验证 Avalonia 原生控件能做到的范围。
5. **时钟是检验架构的反例**　时钟知道时区与格式，容器知道排列算法，时钟在某个布局中的位置属于父子关系。运行时看到的位置可以包含吸附和动画，存档只记提交值。把动画停在半途保存、捕获丢失、换父后撤销，都用来检验所有权是否清晰。
6. **目录是第二个反例**　文件夹会在应用之外改变。文档持有来源绑定与局部覆盖，目录提供当前内容，运行时组合出显示树。布局撤销不能修改磁盘。用户若要自动归类或真实文件移动，需要另行决定冲突和文件操作语义。

## 尚可调整的提案

多屏共享同一文档、Underlay 只读、首版不移动真实文件、使用一个新增生产类库、分七批交付，都是规划建议。尚未决定每屏独立内容、目录项目的长期身份、真实文件操作和插件协议。不要将建议解释成开发者已经批准所有实现细节。

早期原稿在工具外也能理解，所有关键取舍已写在上面。对照源码可读 [OMLS 的宿主](https://github.com/HelloWRC/OhMyLockScreen/blob/4a08613a3db5cdb7f0f416b1ce8a6db13c31a468/OhMyLockScreen.Shared/Controls/Scene/ComponentPresenter.cs)、[有序装饰器](https://github.com/HelloWRC/OhMyLockScreen/blob/4a08613a3db5cdb7f0f416b1ce8a6db13c31a468/OhMyLockScreen.Shared/Controls/UI/DecoratorChain.cs) 以及 [Compose 的 Modifier 顺序](https://developer.android.com/develop/ui/compose/layouts/constraints-modifiers)。OMLS 用预定义优先级，Desuwa 希望用户能在编辑器里直接重排效果。

## 本地续接建议

将本文件放在仓库根目录，在同一目录二选一运行。若在 Dev Container 运行，确保文件在挂载目录里。无需修改 AGENTS.md。下面的示例只读核对项目，后续可直接继续对话。

```powershell
codex "阅读 Desuwa-Handoff.md，核对当前仓库与交接基线的差异，概括尚未解决的设计问题。先不要改代码。"
omp "@Desuwa-Handoff.md" "核对当前仓库与交接基线的差异，概括尚未解决的设计问题。先不要改代码。"
```

在 Linux 容器中，建议将纯 .NET 和 Headless 结果与 Windows Explorer 实测分开记录。若想在后续会话间再次交接，可在文件末尾追加当前 HEAD、工作区改动、已通过的测试、未验证的行为、下一步。

---


# Desuwa 执行计划 · 从桌面宿主到可编辑场景

**目标版本**　首个可试用原型　·　**基线**　[main @ f097446](https://github.com/LiPolymer/Desuwa/tree/f0974466a4248475c409a6001375179e5b7a0ad6)　·　**计划日期**　2026-12-12

> 在一个半透明整理框里放一只时钟和一个实时文件夹。用户能拖动、换布局、调整效果顺序、撤销、保存、重开。切换桌面模式或重启 Explorer 后，仍能继续编辑同一份场景。

第一轮先实现 **一只可以跨窗口重建的时钟**。它能验证现有 Coup 宿主、场景归属、坐标和实例释放。第二轮用一条可排序的 Modifier 链验证编辑器。第三轮才引入文件系统与多种布局。

本文是基于源码的实施建议。所有复选框均待执行，拟议的类型、参数、测试和文件路径均为新工作。未在 Windows 上构建或运行基线。

## 1. 从现有代码出发

基线有三个项目，目标均为 .NET 10。应用使用 Avalonia 12.2.1 和 CommunityToolkit.Mvvm 8.4.2。沿用现有版本与 MVVM 方案。仓库还没有场景文档、测试项目或 CI 工作流。

| 现有入口 | 已有行为 | 对第一版的约束 |
|---|---|---|
| [Program.cs](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa/Program.cs#L12-L48) · [CoupAppBuilderExtensions.cs](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup.Avalonia/CoupAppBuilderExtensions.cs#L5-L19) | 支持 `--transparent` 和四种合成首选项，有回退路径 | 保留诊断能力，分开记录请求的模式与实际透明度，避免把首选项当作实测后端 |
| [App.StartDesktop](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa/App.axaml.cs#L31-L96) | 用 `MonitorId` 缓存各屏 VM，窗口由工厂创建，最后一个 Detached 窗口关闭触发退出 | 在创建 host 前建立应用级会话。窗口工厂只绑定视图，避免在工厂内反复读盘或创建共享订阅 |
| [AvaloniaDesktopHost](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup.Avalonia/AvaloniaDesktopHost.cs#L70-L95) · [重建路径](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup.Avalonia/AvaloniaDesktopHost.cs#L324-L415) | `Start()` 直接进入 ProgmanTakeover。切换模式、挂载恢复都可能关闭整批窗口 | 编辑会话跨窗口存活。新增启动模式参数时保留无参入口的原有行为 |
| [窗口管理](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup.Avalonia/AvaloniaDesktopHost.cs#L434-L547) | 内部关闭会先解绑 host 自己的 Closed 处理器。Detached 窗口按工作区限制为至多 960 × 640 DIP | 每个窗口自有显式释放入口。小窗口只改变预览投影，不能把压缩后的位置写回配置 |
| [MainWindow](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa/Views/MainWindow.axaml.cs#L72-L127) · [MainViewModel](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa/ViewModels/MainViewModel.cs#L47-L82) | 已有 DragToken、指针捕获、边界投影和屏幕像素换算。拖动中会连续写入 VM | 借用捕获与投影逻辑。新的场景拖拽在释放时只提交一次，原诊断 Token 保留对照 |
| [UnderlayPointerSample](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup/Models/UnderlayPointerSample.cs#L1-L3) · [采样合并](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup.Avalonia/AvaloniaDesktopHost.cs#L243-L269) | 样本只有屏幕位置和滚轮增量，宿主合并样本后派发 | Underlay 只读展示。可选光效只消费位置，禁止用样本推断按下、松开或拖放 |
| [监视器枚举](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup/MonitorTopologyManager.cs#L45-L59) · [热键与模式](https://github.com/LiPolymer/Desuwa/blob/f0974466a4248475c409a6001375179e5b7a0ad6/Desuwa.Coup/Models/CoupModels.cs#L5-L67) | 有屏幕边界、工作区和 DPI。默认紧急脱离键为 Ctrl+Shift+Alt+D | 屏幕句柄只用于当前连接，持久化只用逻辑输出 ID。保留紧急脱离与可见退出按钮 |

## 2. 产品边界与模式

首版按 Windows 桌面、单用户、本地 JSON、一份活动文档规划。建议 MVP 将同一份场景投影到各屏，编辑共享，交互状态各自独立。副屏独立内容和跨屏搬移留到下一版。这样拔屏时不会丢场景，也不会把短期的 HMONITOR 当成长期身份。

| 宿主模式 | 首版用途 | 输入与回退 |
|---|---|---|
| Detached | 编辑、属性侧栏、撤销、故障恢复 | 真实 Avalonia 输入。Esc 取消当前手势。提供回到桌面、诊断和退出入口 |
| ProgmanTakeover | 展示与真实桌面交互验证 | 先验证实际点击、焦点、捕获和透明区域。通过后开放明确的“编辑”开关，未通过时从 Detached 编辑 |
| WallpaperUnderlay | 只读展示 | 不截取桌面上的文件操作。通过紧急热键回到 Detached。热键注册失败时，在切入前提供独立可用的退出路径，否则保持 Detached |

**默认取舍**　开发和自动化预览显式使用拟新增的 `--detached`。保留当前无参启动语义用于对照，发布前单独决定产品默认模式。首版不自动隐藏系统图标，不对实际文件做移动、删除或重命名。原有图标开关留在诊断页，测试结束恢复测试前状态。

## 3. 代码放在哪里

只给业务新增一个生产类库 `Desuwa.Scene`。Avalonia 适配、编辑界面和目录实现先留在应用内。现有两个 Coup 项目不引用场景模型。

| 路径（拟议） | 职责 | 禁止持有 |
|---|---|---|
| `Desuwa.Scene/Model` | SceneDocument、Element、强类型 Arrangement、Placement、ModifierSpec、稳定 ID | Avalonia 控件、原生句柄、时钟或目录订阅 |
| `Desuwa.Scene/Editing` | 验证、命令、撤销栈、状态快照、布局迁移 | Window、指针捕获、IO 副作用 |
| `Desuwa.Scene/Serialization` | 版本化 JSON、显式类型 ID、未知记录保留 | CLR 程序集名、反射激活任意类型 |
| `Desuwa/Runtime` | SceneSession、每窗 SceneSurface、ElementHost、渲染注册和 Modifier 装配 | 对 Win32 挂载细节的依赖 |
| `Desuwa/Editor` | 选择、场景树、Inspector、手势预览、诊断开关 | 独立维护的第二棵可写场景树 |
| `Desuwa/Infrastructure` | SceneStore、DirectorySource、共享时钟、UI 调度 | 直接改动文档集合或绑定具体窗口 |
| `Desuwa.Coup.Avalonia` | 沿用窗口工厂、模式与拓扑恢复，按需增加初始模式重载 | Inspector、Element、文件分类规则 |
| `Desuwa.Coup` | 保持 Win32 边界，原生问题有独立复现后再改 | Avalonia 控件和业务对象 |

### 状态与生命周期

- **应用级**　`SceneSession` 持有当前不可变文档、修订号、Undo/Redo、保存队列和数据源。由 `App` 创建，在最终退出时释放。多个窗口对一次修改观察到同一修订号。
- **窗口级**　每次 `CreateWindow` 创建新的 `SceneSurface`，持有视图树、悬浮、当前拖动和取消令牌。每个视图有独立的 Avalonia 控件，禁止将一个控件放到两棵视觉树。窗口关闭时取消手势、解绑会话并释放节点。旧回调即使晚到也不能影响新窗口。
- **元素级**　`ElementId` 标识对象，`ModifierId` 标识一次挂载，类型 ID 用于注册与序列化。复制子树时重新分配实体和修饰器 ID，并重写内部引用。加载、预览和撤销保留原 ID。
- **计时与目录**　同一会话按数据源键共享生产者，每个窗口只订阅。分别统计生产者数和视图订阅数。两块屏幕显示同一只钟，预期一个计时源、两个有效视图。

### Avalonia 中的有序 Modifier

文档以列表顺序表达从外到内的包裹关系。`ElementHost` 从末尾向前装配单子控件，内容是最内层。先使用 `Decorator`、`Border` 和控件自身的变换、命中测试、布局及路由事件。设计时选框放到链外的覆盖层，避免内容的透明度、裁剪或禁用状态使选框消失。

| 业务意图 | 首版执行方式 | 验收例子 |
|---|---|---|
| 视觉和布局顺序 | 每个需要空间边界的 Modifier 拥有自己的包装层。相邻两个 Padding 允许重复 | `Background → Padding(12) → Clock` 的背景包含留白。交换两项后背景只覆盖内容 |
| 输入命中 | 在该层注册指针处理，并显式设置可命中的透明区域。沿用 Avalonia 事件路由 | `Click → Padding` 的留白可点，`Padding → Click` 的留白不可点，内侧控件两者都可点 |
| 能力与数量 | Element 提供内容能力，Host 提供外观能力，父容器提供布局上下文。Inspector、反序列化和挂载共用同一校验规则 | 文本特效只向支持文本的对象开放。允许重复阴影，但一个指针同一时刻只有一个拖动所有者 |
| 实例更新 | 以当前 Surface 内的 `ElementId + ModifierId + 类型` 匹配。参数变化原地更新，结构变化先解除旧父子关系再重挂。删除时释放订阅 | 重排后两个同类实例仍对应各自参数。禁用后不再响应输入，重新启用只挂一次 |

不要把列表简单过滤成独立的绘制和输入数组，那会丢失中间层的尺寸和坐标变换。第一步只验证原生包装层是否足够。若遇到焦点丢失、嵌套开销或特殊合成需求，再针对测得的瓶颈优化。


## 4. 分批交付

下面按合并顺序编排。每批都附可以独立运行的演示和失败条件，工期由原型实测后再估。PR 编号是本计划的建议顺序，未在 GitHub 创建任务。

### PR 01 · 先让现有宿主可重复验证

**改动点**　`Program.cs`、`App.axaml.cs`、`AvaloniaDesktopHost.Start`、`Desuwa.slnx`。

- [ ] 建立基线，记录 Windows 版本、屏幕布局、缩放、是否透明、热键注册状态、挂载结果和退出方式。先测无参路径，再测透明路径。
- [ ] 增加 `Start(CoupMode initialMode)`，无参版本委托给原默认值。解析 `--detached` 并从第一次启动就进入 Detached，避免先接管再退出。保留原诊断窗口并增加 `--diagnostics` 作为后续切回入口。
- [ ] 新增 `tests/Desuwa.Scene.Tests` 与 `tests/Desuwa.UI.Tests`。后者使用匹配 Avalonia 主版本的 Headless.XUnit 和 xUnit v3，测试 App 不启动 Coup、全局热键或 Explorer。给参数解析和空窗口各写一个用例。
- [ ] 添加 Windows 构建与测试工作流。自动化只运行隔离测试，真实桌面回归由交互会话单独完成。
- [ ] 先用现有 DragToken 做一次 Takeover 输入试验，记录透明与不透明时的点击、捕获和 IME 表现。热键注册失败时禁用没有独立退出入口的 Underlay 切换。若当前接管窗口不可交互，优先从 Detached 启动编辑演示。

**合并条件**　`--detached` 首帧即普通窗口。无参行为与基线一致。诊断页的三种模式、透明度、IME、热键脱离、最后一个 Detached 窗口关闭退出，均可按既有路径复现。若基线本身失败，记录最小复现并将宿主修复与场景改造分开提交。

### PR 02 · 一只时钟跨窗口重建

**改动点**　新建 `Desuwa.Scene`、`Desuwa/Runtime`，修改 `App.StartDesktop` 的窗口工厂与 `MainWindow.axaml`。

- [ ] 最小文档为根容器、Free 布局、一个 ClockElement。时钟只保存格式与标识。用 `TimeProvider` 支持可控时间，固定测试时刻 09:41:00。
- [ ] 先手工注册 Clock 的强类型视图工厂，根容器直接映射到 Avalonia 布局。`SceneSurface` 挂入现有窗口的内容区域，诊断层保持可切换。`MainViewModel` 继续负责诊断。
- [ ] 新建 `SceneSession` 和窗口绑定的可释放对象。`Closed` 时清理，真正退出时先终止窗口绑定再结束会话。清理 `models` 中已经拔除的监视器条目，不能让旧窗口回调删除新绑定。
- [ ] 记下当前活跃 Surface、时钟生产者、订阅数与文档修订号。在开发模式提供“重建预览”操作，使用同一会话销毁并重建视图。

**合并条件**　先通过 Headless 重建 20 次，再在 Windows 切换三种模式。重建不改变文档 ID、时钟 ID 或修订号。双屏的计时源为 1，活跃订阅数与实际显示时钟的 Surface 数一致，退出后归零。此阶段可通过测试直接改变时钟位置，手势在下一批接入。

### PR 03 · 拖动、撤销、保存与恢复

**改动点**　`Desuwa.Scene/Editing`、`Serialization`、`Desuwa/Editor/DragSession.cs`、`Infrastructure/SceneStore.cs`。

- [ ] 以父容器内容区 DIP 为位置单位。真实 Avalonia 事件直接用相对父控件的坐标。原始屏幕像素先减显示器原点，再除 DPI 并换算工作区偏移。Detached 的缩放与平移必须逆变换，不能重复除 DPI。
- [ ] PointerPressed 记录初始 Placement、抓取偏移并捕获指针。移动只更新本窗预览。释放时先将手势标为已完成，再释放捕获并提交一次 `MoveElement`。Esc、丢捕获、切模式、目标删除均取消。另一屏已改同一项时放弃过期提交。
- [ ] 控制器提出位置，吸附调整位置，视觉动画最后叠加。移动 109 DIP，按 16 DIP 吸附到 112，动画加 3 后显示 115，保存值应为 112。小窗口的临时夹取也不得改写文档。
- [ ] 文档采用 `schemaVersion` 和显式类型 ID。先支持手动保存与重开，再加入单写入者、按修订号合并的自动保存。写同目录临时文件，验证后替换，保留上一份可用备份。退出时等待保存或向用户展示失败与重试。
- [ ] 未知类型保留原始 JSON 并显示占位，未知 Modifier 停用但保留。遇到更高文档版本时只读打开，禁止自动覆盖。保存和重开不改变实例 ID。

**合并条件**　拖动 100 帧只增加一次历史。Esc 不增加历史。拖动中保存仍是上次提交的位置。撤销与重做后重开结果一致。模拟写入中断、磁盘拒写和坏 JSON，上一份可用场景仍可恢复。

**第一个可交付里程碑**　现在可以在 Detached 拖动时钟、保存、切换模式、重开并回到原位置。这是第一轮演示的停止点。

### PR 04 · 验证 Modifier 顺序，接入属性侧栏

**改动点**　`Desuwa.Scene/Model/Modifiers`、`Runtime/ElementHost.cs`、`Runtime/ModifierChain.cs`、`Editor/Inspector`。

- [ ] 首批只做 Padding、Background、ClickProbe、Opacity。ClickProbe 是测试用计数器。先写顺序与命中测试，确认实际边界，再扩展 HoverOpacity 和装饰效果。
- [ ] 用一个显式注册项关联稳定类型 ID、序列化器、强类型视图工厂与 Inspector 工厂。类型擦除限定在注册表边界，不能在侧栏根据已有 Modifier 猜测类型。原 `ViewLocator` 继续处理一般页面。
- [ ] 侧栏按从外到内展示修饰器，支持添加、重排、复制、禁用、删除、参数预览与一次提交。复制得到新 ID。无法挂载时展示欠缺的能力或冲突项。
- [ ] 编辑选框与操作手柄位于独立覆盖层，跟随实际变换。用固定时钟驱动悬浮淡入，配置为 20% 到 80%，中途显示 53% 时保存，重开且未悬浮应显示 20%。

**合并条件**　背景和命中两组交换顺序的用例都通过。重复 Padding 调整顺序后 ID 不变。禁用和删除不会留下事件处理器。文本框输入与 IME 组合期间，画布不得抢走 Delete、Esc 或 Ctrl+Z。

### PR 05 · 可嵌套容器与布局迁移

**改动点**　`Desuwa.Scene/Model/ContainerElement.cs`、`Editing/PlacementCommands.cs`、`Runtime/Layouts`。

- [ ] 先完成 Free 与 Grid 的往返，再加入 Stack。容器始终有一个活动布局。按容器、布局实例、子项 ID 保留放置数据。Grid 存行列，Free 存坐标，Stack 保存顺序。时钟本身不引用布局类型。
- [ ] 用 Avalonia 原生 Canvas、Grid、StackPanel 验证第一版，布局专用附加属性由适配器投影。只有原生面板无法表达需求时才实现自定义 Panel 的 MeasureOverride 与 ArrangeOverride。
- [ ] 新布局初始化时按现有顺序分配空位。恢复旧布局时优先已有位置，冲突按稳定顺序寻找下一空格，允许增加新行。选择与属性面板跟随 ElementId。
- [ ] 通过场景树实现新增、分组、换父级、删除与撤销。禁止形成环，换父阶段在一个事务中更新原父顺序和目标位置。首次跨容器以预览坐标映射到新父级，有历史布局时给出明确落点预览。

**合并条件**　把时钟放在 Grid 第 1 行第 2 列，切 Free 拖到 (111, 23)，来回切换都恢复各自位置。对容器换父后撤销一次，子项 ID、顺序、位置与修饰器全部还原。时钟可与另一容器共存。

### PR 06 · 接入只读的实时目录

**改动点**　`Desuwa.Scene/Sources` 定义快照与键，`Desuwa/Infrastructure/DirectorySource.cs` 实现目录监听，`Runtime` 合并可见子项。

- [ ] 持久化手工子项、目录绑定和位置覆盖。运行时把两种来源合并成可见子项。文件变化不进入用户的撤销栈，撤销文档编辑也不能回滚目录快照。
- [ ] 文件覆盖键由 `BindingId + ItemKey` 组成。同一文件在不同面板可处于不同位置。首版允许规范化相对路径作弱键，明确它代表路径位置，重命名视为新项，同名替换可能继承位置。若要求追踪文件身份，再加独立文件 ID 适配器。
- [ ] 启动监听后做初始枚举，扫描中发生事件则标脏并补扫。合并突发通知，后台按快照对账，丢弃旧代结果。监听报错或溢出后重建监听并全量刷新。目录不可用时保留覆盖、显示离线与重试，时钟继续工作。
- [ ] 先显示文件名和通用图标，支持手动挪动图标。自动排序时禁用手动排位并说明原因。暂不接入系统缩略图、文件执行和跨目录物理移动。

**合并条件**　在临时目录进行新增、删除、重命名和批量写入。刷新稳定后可见集合与枚举一致。同一目录显示在两个面板，位置独立。切换模式不会增加同源监听数。断开与恢复目录后，手工时钟和布局仍然可用。

### PR 07 · Windows 真机回归与试用包

- [ ] 分离普通应用与诊断入口，保留紧急脱离、退出与诊断导出。确认引导页可在没有可用桌面挂载点时继续编辑。
- [ ] 执行下方矩阵，记录基线与候选版的进程内存、UI 线程耗时、活跃计时源、监听器与窗口数。空闲时没有持续全树重建，连续 20 次重挂后活跃资源计数回到同一基线。
- [ ] 随候选版提供样例文档、临时测试目录创建说明、已验证 Windows 构建号和回退方式。样例由本机选择目录，避免打包开发机文件或绝对路径。

**交付条件**　从一份空白场景出发，用户能在 UI 中完成开篇目标。遇到未通过的桌面挂载组合，保留 Detached 编辑路径并标注受限能力。


### 依赖与可并行工作

主线为 PR 01 → 02 → 03。PR 04 与 05 共享 ElementHost 外壳，先在 PR 02 固定内容挂载点和释放接口，随后可以分别开发，合并时补一项“嵌套容器内的 Padding 命中”测试。PR 06 的快照与目录监听在 PR 03 后可独立测试，视图接入等 PR 05 的放置键确定后再合并。PR 07 汇合全部路径。

## 5. 验证与回退

### 开发入口

在 Windows、.NET 10 SDK 和仓库根目录下运行。第一组用于记录原仓库行为。基线启动后会尝试接管桌面，先在可恢复的交互会话中测试。后两组依赖前述新增入口和测试项目。

```powershell
# 当前基线
dotnet restore Desuwa.slnx
dotnet build Desuwa.slnx -c Debug --no-restore
dotnet run --project Desuwa/Desuwa.csproj --no-build

# PR 01 后
dotnet test Desuwa.slnx -c Debug
dotnet run --project Desuwa/Desuwa.csproj -- --detached --diagnostics

# PR 02 后的场景入口
dotnet run --project Desuwa/Desuwa.csproj -- --detached
dotnet run --project Desuwa/Desuwa.csproj -- --detached --transparent --composition=winui
```

### 自动化优先级

| 层次 | 关键用例 | 失败时先查 |
|---|---|---|
| 纯 .NET | ID 与未知字段往返、拒绝环、布局冲突、双屏编辑冲突、过期保存、撤销与重做 | SceneDocument、命令边界、版本号 |
| Avalonia Headless | 实际留白点击差异、层级与尺寸、捕获取消、重排、受控时钟、重复挂载和释放 | 包装顺序、事件订阅、旧视图回调 |
| 临时目录集成 | 扫描期间写入、重复通知、模拟溢出、删除与重建、断开重连 | 订阅所有权、补扫、快照代次 |
| Windows 交互 | 挂载、Z 序、透明度、HWND 生命周期、IME、多屏 DPI、Explorer 恢复 | 诊断页的拓扑、模式、AttachResult 与实际透明度 |

### Windows 验收记录模板

记录 commit、Windows 构建号、GPU、屏幕拓扑、合成参数、实际透明度、结果和日志。下列目标尚未实测。

| 编号 | 操作 | 预期 |
|---|---|---|
| W1 | Detached → Takeover → Underlay → Ctrl+Shift+Alt+D，重复五轮 | 回到可用普通窗，热键有明确状态，场景未重复，历史不丢失 |
| W2 | Takeover 与 Underlay 各重启一次 Explorer，含拖动中断 | 未完成拖动取消。Shell 恢复后重新挂载或可脱离，重试不能无限阻止用户退出 |
| W3 | 主屏 100%，左侧副屏 150%，任务栏分别靠底和侧边，随后拔插副屏 | 负坐标、工作区与点击位置一致。屏幕重连后没有幽灵窗口或重复订阅 |
| W4 | 同一场景在小 Detached 窗口与全屏之间往返 | 时钟可达，返回大屏恢复原点位，文档未因投影变化变脏 |
| W5 | 默认与透明各测一次，再分别指定 `winui`、`dcomp`、`redirection`、`dxgi` | 对每种首选项记录可见性、残影、命中与回退。单一后端失败不得导致文档丢失 |
| W6 | 模拟热键被占、挂载目标不可用、保存失败 | 可从独立入口或普通窗口退出，保留最近可用文档。重试不重复提交 |
| W7 | 0、100、1000 个文件各静置一分钟，再快速增删并切模式 | 记录刷新收敛时间和 UI 响应。先测瓶颈，再决定虚拟化或分批更新 |

**失败时怎样收缩范围**　挂载不稳定就让场景先在 Detached 交付，并用 `--diagnostics` 对照。包装层性能不够先查每次更新是否重建整棵树。监听不可用时提供手动刷新。加载失败时保留原文件和备份，使用只读诊断或新建副本。不要让回退路径隐式修改桌面文件或图标设置。

## 6. 后续版本的入口

| 需求 | 现在预留 | 进入下一步的条件 |
|---|---|---|
| 每屏不同场景 | 逻辑输出与物理屏幕分离 | 决定显示器匹配、换接口与失联屏幕策略 |
| 文件自动分类和真实移动 | 只读 Source、明确拖放目标意图 | 明确重名、覆盖、撤销、外部变化和失败补偿 |
| 插件与场景分享 | 类型注册、版本化文档、未知记录 | 内置两种以上内容和多种效果验证接口稳定后，再设计包格式与兼容性 |
| 高级图形效果 | 保留有序包装边界和渲染测试 | 原生方案的具体效果或性能瓶颈可复现时再引入自绘 |

## 7. 实施参考

- [Avalonia · Decorator](https://docs.avaloniaui.net/controls/layout/decorator) 与 [自定义 Panel](https://docs.avaloniaui.net/docs/custom-controls/custom-panel) 对应 PR 04–05 的包装边界与布局。
- [Avalonia · Pointer devices](https://docs.avaloniaui.net/docs/input-interaction/pointer) 对应 PR 03 的指针捕获与中断清理。
- [Avalonia · Headless XUnit](https://docs.avaloniaui.net/docs/testing/headless-xunit) 与 [Avalonia 12 变更](https://docs.avaloniaui.net/docs/avalonia12-breaking-changes) 用于 PR 01 测试依赖选型，具体包版本以基线还原验证为准。
- [Microsoft · FileSystemWatcher](https://learn.microsoft.com/dotnet/api/System.IO.FileSystemWatcher) 对应 PR 06 的重复事件与溢出处理。
- [OhMyLockScreen · DecoratorChain](https://github.com/HelloWRC/OhMyLockScreen/blob/4a08613a3db5cdb7f0f416b1ce8a6db13c31a468/OhMyLockScreen.Shared/Controls/UI/DecoratorChain.cs) 供比较装饰器复用与释放策略。Desuwa 以用户配置顺序为准。

