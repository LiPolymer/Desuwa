# Desuwa — Unified Content Model

**统一内容模型 · Architecture Draft 01**  
2026-12-24 · 讨论稿 · 示例 API 为设计草案

> 插件描述内容是什么，框架理解内容可以做什么，作者决定内容如何组合，用户决定内容如何呈现。

先声明，以下是我的设计手稿，不是已经决定的实现方案。有些地方我甚至想故意设计得激进一点，看看我们究竟能走多远。

---

## 01 / 我们究竟在构建什么？

回顾一下 Desuwa 这段时间的演变。

最初我们有 Element，它负责在桌面上呈现内容。

后来有 Modifier，用来改变内容的表现。

然后是 Arrangement、Placement、Driver、Variable、OwnedModel、Prefab……

每一次我们引入一种新的内容，都需要解决一些似曾相识的问题。

<svg viewBox="0 0 840 366" xmlns="http://www.w3.org/2000/svg">
<g font-size="13" fill="currentColor" text-anchor="middle">
<text x="420" y="22" font-size="15" font-weight="bold">我们现在的内容模型</text>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="10" y="43" width="126" height="40" rx="7"/>
<rect x="148" y="43" width="126" height="40" rx="7"/>
<rect x="286" y="43" width="126" height="40" rx="7"/>
<rect x="424" y="43" width="126" height="40" rx="7"/>
<rect x="562" y="43" width="126" height="40" rx="7"/>
<rect x="700" y="43" width="126" height="40" rx="7"/>
</g>
<text x="73" y="68">Element</text><text x="211" y="68">Modifier</text><text x="349" y="68">Arrangement</text><text x="487" y="68">Driver</text><text x="625" y="68">OwnedModel</text><text x="763" y="68">Variable</text>
<g stroke="var(--border, #9ca9b5)" fill="none" stroke-dasharray="4 4">
<path d="M73 83V300M211 83V300M349 83V300M487 83V300M625 83V300M763 83V300"/>
</g>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="28" y="103" width="784" height="30" rx="5"/>
<rect x="28" y="142" width="784" height="30" rx="5"/>
<rect x="28" y="181" width="784" height="30" rx="5"/>
<rect x="28" y="220" width="784" height="30" rx="5"/>
<rect x="28" y="259" width="784" height="30" rx="5"/>
</g>
<text x="420" y="123">状态 · 序列化 · 迁移</text>
<text x="420" y="162">属性 · 约束 · 默认值</text>
<text x="420" y="201">编辑器 · Inspector · 多选</text>
<text x="420" y="240">资产 · 引用 · 依赖关系</text>
<text x="420" y="279">驱动 · 参数 · 覆盖 · 历史</text>
<path d="M28 304V314H812V304M420 314V330" stroke="var(--accent, #258981)" fill="none" stroke-width="1.5"/>
<text x="420" y="350" font-size="14" fill="var(--accent, #258981)">这些能力到底属于每一种内容，还是属于内容本身？</text>
</g>
</svg>

实际上，我们已经在通过 `ModelNode`、`ModelBuilder` 和 `ModelRegistration` 逐渐统一这些东西了。

而我想更进一步。

**将内容的定义和内容的用途彻底分离。**

例如，一个颜色并不应该因为它属于某个 Driver，就需要使用另一套持久化、编辑和验证机制。

一支画刷也不应该因为它换了宿主，就需要重新实现一次公开、复制、资产收集和覆盖。

---

## 02 / 第一张手稿：内容世界的基本构成

如果让我从零开始画，我可能会画成这样。

<svg viewBox="0 0 840 513" xmlns="http://www.w3.org/2000/svg">
<g font-size="13" fill="currentColor">
<rect x="12" y="12" width="816" height="487" rx="14" fill="none" stroke="var(--border, #9ca9b5)"/>
<text x="32" y="39" font-size="16" font-weight="bold">Content Model</text>
<text x="806" y="38" font-size="12" text-anchor="end" fill="var(--muted, #8291a2)">Desuwa.Framework</text>
<rect x="30" y="58" width="780" height="82" rx="9" fill="var(--accent, #258981)" fill-opacity=".06" stroke="var(--accent, #258981)"/>
<text x="48" y="83" font-size="14" fill="var(--accent, #258981)" font-weight="bold">Model · 内容对象</text>
<text x="48" y="107">身份、类型、状态、所有权</text>
<text x="48" y="126" fill="var(--muted, #8291a2)" font-size="12">Clock、Background、Brush、Wave、GradientStop …</text>
<path d="M420 140V159M153 172V159H687V172M420 159V172" stroke="var(--border, #9ca9b5)" stroke-width="1.5" fill="none"/>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="30" y="172" width="246" height="130" rx="8"/>
<rect x="297" y="172" width="246" height="130" rx="8"/>
<rect x="564" y="172" width="246" height="130" rx="8"/>
</g>
<text x="46" y="197" font-size="14" font-weight="bold" fill="var(--c1, #598fcd)">Field · 值</text>
<text x="313" y="197" font-size="14" font-weight="bold" fill="var(--c2, #29a188)">Owned · 拥有</text>
<text x="580" y="197" font-size="14" font-weight="bold" fill="var(--c3, #d78b40)">Reference · 引用</text>
<text x="46" y="221">一个可替换的值</text>
<text x="313" y="221">一个属于当前对象的子对象</text>
<text x="580" y="221">一个独立存在的外部目标</text>
<g fill="var(--muted, #8291a2)" font-size="12">
<text x="46" y="247">Number / Color / String</text>
<text x="46" y="266">Vector / Enum / Curve</text>
<text x="46" y="285">不可变结构化数据</text>
<text x="313" y="247">BrushModel</text>
<text x="313" y="266">GradientStop[]</text>
<text x="313" y="285">DriverStack</text>
<text x="580" y="247">AssetReference</text>
<text x="580" y="266">VariableReference</text>
<text x="580" y="285">PrefabReference</text>
</g>
<path d="M153 302V321H687V302M420 302V340" stroke="var(--border, #9ca9b5)" stroke-width="1.5" fill="none"/>
<rect x="30" y="340" width="780" height="139" rx="9" fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)"/>
<text x="48" y="366" font-weight="bold" font-size="14">Framework Capabilities · 框架能力</text>
<g fill="var(--accent, #258981)" fill-opacity=".09" stroke="var(--border, #9ca9b5)">
<rect x="46" y="384" width="172" height="32" rx="5"/>
<rect x="235" y="384" width="172" height="32" rx="5"/>
<rect x="424" y="384" width="172" height="32" rx="5"/>
<rect x="613" y="384" width="172" height="32" rx="5"/>
<rect x="46" y="429" width="172" height="32" rx="5"/>
<rect x="235" y="429" width="172" height="32" rx="5"/>
<rect x="424" y="429" width="172" height="32" rx="5"/>
<rect x="613" y="429" width="172" height="32" rx="5"/>
</g>
<g text-anchor="middle">
<text x="132" y="405">Persistence</text><text x="321" y="405">Inspector</text><text x="510" y="405">History</text><text x="699" y="405">Dependencies</text>
<text x="132" y="450">Driving</text><text x="321" y="450">Parameters</text><text x="510" y="450">Clone / Remap</text><text x="699" y="450">Validation</text>
</g>
</g>
</svg>

这张图里面，我认为最重要的是三个概念。

### Field — 值

它描述一份数据。

```csharp
double Opacity
Color Foreground
string Text
Vector Offset
```

它甚至可以是一个很复杂的结构，只要它在语义上是一个整体替换的值。

### Owned — 拥有

它描述一份属于当前对象的内容。

```csharp
BrushModel Background
GradientStopModel[] Stops
DriverStack Drivers
```

它拥有自己的字段、状态，甚至可以继续拥有其他子对象。

复制宿主时，Owned 内容也跟着复制。

### Reference — 引用

它描述一份独立于宿主存在的内容。

```csharp
AssetReference Image
VariableReference ThemeColor
PrefabReference CardTemplate
```

复制宿主时，引用的目标默认保持不变。若复制范围包含目标，则由复制上下文决定是否重映射。

不过这里还有个值得注意的地方：

**Reference 在语义上是一种关系，在存储上完全可以只是一个 Field。**

我不希望为了这三个概念，又设计三套完全独立的 API。它们应该共享统一的成员描述协议。

---

## 03 / 第二张手稿：Property Type

这是我最想引入的东西。

我们目前有 `ModelField<T>`，它既承担了属性定义，又承担了一部分类型定义。

但这两个东西实际上是不同的。

举个例子：

- 圆角半径是一个属性。
- 不透明度是一个属性。
- 字体大小是一个属性。

它们都是 `double`，但语义完全不同。

<svg viewBox="0 0 820 348" xmlns="http://www.w3.org/2000/svg">
<g font-size="13" fill="currentColor" text-anchor="middle">
<rect x="302" y="12" width="216" height="48" rx="8" fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)"/>
<text x="410" y="32" font-size="12" fill="var(--muted, #8291a2)">CLR Type</text>
<text x="410" y="50" font-family="monospace">double</text>
<path d="M410 60V80H140V101M410 80V101M410 80H680V101" stroke="var(--border, #9ca9b5)" fill="none" stroke-width="1.5"/>
<g fill="var(--accent, #258981)" fill-opacity=".06" stroke="var(--accent, #258981)">
<rect x="15" y="101" width="250" height="91" rx="8"/>
<rect x="285" y="101" width="250" height="91" rx="8"/>
<rect x="555" y="101" width="250" height="91" rx="8"/>
</g>
<text x="140" y="124" font-weight="bold" fill="var(--accent, #258981)">Length</text>
<text x="410" y="124" font-weight="bold" fill="var(--accent, #258981)">Ratio</text>
<text x="680" y="124" font-weight="bold" fill="var(--accent, #258981)">Angle</text>
<text x="140" y="147">DIP · 步长 1</text>
<text x="410" y="147">% · 显示倍率 100</text>
<text x="680" y="147">° · 角度语义</text>
<text x="140" y="171" font-size="12" fill="var(--muted, #8291a2)">数值编辑器</text>
<text x="410" y="171" font-size="12" fill="var(--muted, #8291a2)">百分比编辑器</text>
<text x="680" y="171" font-size="12" fill="var(--muted, #8291a2)">角度编辑器</text>
<path d="M140 192V224M410 192V224M680 192V224" stroke="var(--border, #9ca9b5)" stroke-width="1.5"/>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="15" y="224" width="250" height="108" rx="8"/>
<rect x="285" y="224" width="250" height="108" rx="8"/>
<rect x="555" y="224" width="250" height="108" rx="8"/>
</g>
<text x="140" y="250" font-weight="bold">圆角半径</text>
<text x="410" y="250" font-weight="bold">不透明度</text>
<text x="680" y="250" font-weight="bold">旋转角度</text>
<g fill="var(--muted, #8291a2)">
<text x="140" y="274">默认值 12</text>
<text x="410" y="274">默认值 1</text>
<text x="680" y="274">默认值 0</text>
<text x="140" y="296">范围 0 … 4096</text>
<text x="410" y="296">范围 0 … 1</text>
<text x="680" y="296">允许多圈旋转</text>
</g>
<text x="140" y="317" fill="var(--success, #279268)" font-size="12">可驱动</text>
<text x="410" y="317" fill="var(--success, #279268)" font-size="12">可驱动</text>
<text x="680" y="317" fill="var(--success, #279268)" font-size="12">可驱动</text>
</g>
</svg>

所以我想引入三个不同层次的类型概念。

| 层级 | 示例 | 负责 |
|---|---|---|
| CLR Type | `double` | 数据在内存中的表示 |
| Property Type | `Ratio` | 此类数据如何理解、编辑、存储 |
| Model Field | `Opacity` | 此属性在当前模型中的意义与约束 |

### 一个 PropertyType 应该描述什么？

概念上的 API：

```csharp
public sealed class PropertyType<T> {
    public PropertyCodec<T> Codec { get; }
    public PropertyEditor<T>? Editor { get; }
    public PropertyValidator<T>? Validator { get; }
    public SignalAdapter<T>? Signal { get; }
    public ReferenceAdapter<T>? References { get; }
}
```

注意这里的 Editor、Signal、References 都是可选的。

并不是每一种数据都需要具备所有能力。

### 内置属性类型

```csharp
Properties.Number
Properties.Integer
Properties.Ratio
Properties.Length
Properties.Angle
Properties.Duration

Properties.Boolean
Properties.Text
Properties.Color
Properties.Vector2

Properties.Enum<T>()
Properties.Optional<T>()
```

CorePlugin 则可以提供自己的属性类型：

```csharp
CoreProperties.FontFamily
CoreProperties.TimeZone
CoreProperties.ImageSource
CoreProperties.VideoSource
CoreProperties.Brush
CoreProperties.Easing
```

这里的 `Brush` 如果是可独立编辑的 `BrushModel`，它仍然是 Owned 对象；属性类型只负责它作为整体值时的编辑与快照语义。

### 是否必须全局注册？

我目前反而倾向于**不要求所有 PropertyType 都注册到全局 Registry**。

例如：

```csharp
static readonly PropertyType<double> Volume =
    Properties.Ratio.WithRange(0, 2);
```

这种类型完全没有必要拥有一个全局 ID。

只有在需要跨插件交换、独立持久化类型身份、动态构造时，才需要引入注册机制。

否则我们很容易又创造出一个复杂的类型注册中心。

---

## 04 / 第三张手稿：理想中的插件开发体验

这是评判整个架构是否值得实施的关键。

我希望未来一个简单插件可以写成这样。

### 一个旋转修饰器

```csharp
public sealed partial class RotateModifier : Modifier {
    [ModelProperty("angle", "角度", PropertyKind.Angle,
        Default = 0,
        Drivable = true)]
    public partial double Angle { get; set; }

    [ModelProperty("center", "旋转中心",
        PropertyKind.RelativePoint,
        Drivable = true)]
    public partial Vector Center { get; set; }
}
```

注册：

```csharp
builder.Modifier<RotateModifier>("rotate")
    .Catalog("旋转", "变换")
    .Runtime<RotateRuntime>();
```

就结束了。

不需要：

- 手写 JSON。
- 手写 Inspector。
- 手写反向属性同步。
- 手动创建 DriverSlot。
- 注册参数公开支持。
- 注册撤销支持。
- 注册复制支持。

至于 Runtime：

```csharp
public sealed class RotateRuntime : ModifierRuntime<RotateModifier> {
    public override void Update() {
        Transform.Angle = Values.Get(RotateModifier.AngleField);
        Transform.Center = Values.Get(RotateModifier.CenterField);
    }
}
```

框架负责提供最终有效值。

这只是理想形态，不意味着我们第一阶段就必须引入 Source Generator。

### 我还想保留纯 Builder 风格

有些插件开发者可能不喜欢 Attribute，或者需要更加动态的注册能力。

```csharp
builder.Modifier<RotateModifier>("rotate")
    .Catalog("旋转", "变换")
    .Field("angle", "角度", Properties.Angle,
        m => m.Angle,
        (m, v) => m.Angle = v)
    .Field("center", "旋转中心", Properties.RelativePoint,
        m => m.Center,
        (m, v) => m.Center = v)
    .Runtime<RotateRuntime>();
```

两者最终生成完全相同的内容描述。

**Source Generator 只是语法糖，而不是框架的必要组成部分。**

---

## 05 / 第四张手稿：Inspector 不再是一种特殊能力

这个方向我们刚刚已经开始实践了。

但未来我希望进一步做到：

> Inspector 只是内容模型的一种投影。

```mermaid
flowchart TD
    A[ClockElement] --> B[Model Schema]
    B --> C[标准 Inspector]
    B --> D[多选 Inspector]
    B --> E[参数管理器]
    B --> F[Prefab Instance]
    B --> G[图库个性化]
    B --> H[属性搜索]
    B --> I[未来的关键帧编辑器]
```

这些界面之间不应该分别实现属性读取和写入。

它们的区别只是：

- 显示哪些属性。
- 采用什么样的布局。
- 用户正在编辑哪一层的值。
- 允许进行哪些操作。

### 我想引入一个新的核心概念：Property Binding

这里不是指 Avalonia 的 Binding，而是框架自己的属性访问协议。

```csharp
public interface IPropertyBinding<T> {
    ModelField<T> Field { get; }

    T Value { get; }
    T DefaultValue { get; }

    bool IsReadOnly { get; }
    bool IsMixed { get; }
    bool IsOverridden { get; }

    void Set(T value);
    void Reset();

    event Action Changed;
}
```

这意味着 `FieldHost` 不再需要直接知道自己在编辑哪个模型。

<svg viewBox="0 0 820 366" xmlns="http://www.w3.org/2000/svg">
<g fill="currentColor" font-size="13" text-anchor="middle">
<rect x="260" y="12" width="300" height="75" rx="9" fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)"/>
<text x="410" y="35" font-weight="bold">FieldHost</text>
<rect x="278" y="46" width="264" height="30" rx="5" stroke="var(--border, #9ca9b5)" fill="none"/>
<text x="291" y="66" fill="var(--muted, #8291a2)">‹</text>
<text x="410" y="66">78 %</text>
<text x="529" y="66" fill="var(--muted, #8291a2)">›</text>
<path d="M410 87V114" stroke="var(--accent, #258981)" stroke-width="1.5"/>
<rect x="235" y="114" width="350" height="53" rx="8" stroke="var(--accent, #258981)" fill="var(--accent, #258981)" fill-opacity=".08"/>
<text x="410" y="137" font-family="monospace" fill="var(--accent, #258981)">IPropertyBinding&lt;double&gt;</text>
<text x="410" y="155" font-size="11" fill="var(--muted, #8291a2)">Read · Write · Reset · Observe</text>
<path d="M410 167V195H105V220M305 195V220M510 195V220M410 195H715V220" fill="none" stroke="var(--border, #9ca9b5)" stroke-width="1.5"/>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="10" y="220" width="190" height="123" rx="8"/>
<rect x="213" y="220" width="190" height="123" rx="8"/>
<rect x="416" y="220" width="190" height="123" rx="8"/>
<rect x="619" y="220" width="190" height="123" rx="8"/>
</g>
<text x="105" y="246" font-weight="bold">ModelBinding</text>
<text x="308" y="246" font-weight="bold">MultiBinding</text>
<text x="511" y="246" font-weight="bold">OverrideBinding</text>
<text x="714" y="246" font-weight="bold">PreviewBinding</text>
<g fill="var(--muted, #8291a2)" font-size="12">
<text x="105" y="271">修改模型基值</text>
<text x="308" y="271">批量修改多个模型</text>
<text x="511" y="271">修改实例覆盖</text>
<text x="714" y="271">修改临时值</text>
<text x="105" y="292">进入场景历史</text>
<text x="308" y="292">合并为一次撤销</text>
<text x="511" y="292">不污染母版</text>
<text x="714" y="292">退出即丢弃</text>
</g>
<text x="105" y="323" fill="var(--c1, #598fcd)">作者</text>
<text x="308" y="323" fill="var(--c2, #29a188)">作者</text>
<text x="511" y="323" fill="var(--c3, #d78b40)">实例 / 用户</text>
<text x="714" y="323" fill="var(--c4, #a282d8)">预览</text>
</g>
</svg>

同一个数值控件，甚至同一份控件代码，在不同场景下编辑不同的数据来源。

我们目前的 `ExposedParameter.CreateEditor()` 和 `FieldHost.Bind()`，其实已经分别实现了其中一部分，只是还没有收敛到统一的协议。

这个设计还有一个很大的附赠收益。

### 自动多选编辑

之前很多组件需要专门写 `MultiInspector<T>`。

但如果框架本身能够理解属性，那么多选时完全可以：

1. 计算选中内容的公共可编辑字段。
2. 验证字段身份、语义及类型兼容性。
3. 创建 `MultiBinding<T>`。
4. 值不一致时显示混合状态。
5. 修改时合并为一个撤销事务。

<svg viewBox="0 0 770 224" xmlns="http://www.w3.org/2000/svg">
<g font-size="13" fill="currentColor">
<rect x="10" y="12" width="330" height="198" rx="9" fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)"/>
<text x="26" y="40" font-size="15" font-weight="bold">不透明度</text>
<text x="323" y="40" text-anchor="end" fill="var(--muted, #8291a2)" font-size="12">已选择 3 项</text>
<text x="26" y="73" font-size="12">不透明度 (%)</text>
<rect x="26" y="85" width="288" height="36" rx="5" fill="none" stroke="var(--border, #9ca9b5)"/>
<text x="170" y="108" text-anchor="middle" fill="var(--muted, #8291a2)">— 混合值 —</text>
<text x="26" y="154" fill="var(--muted, #8291a2)" font-size="12">卡片 A　　80%</text>
<text x="26" y="173" fill="var(--muted, #8291a2)" font-size="12">卡片 B　　60%</text>
<text x="26" y="192" fill="var(--muted, #8291a2)" font-size="12">卡片 C　　90%</text>
<path d="M353 110H407M399 103L407 110L399 117" stroke="var(--accent, #258981)" stroke-width="1.5" fill="none"/>
<text x="380" y="95" text-anchor="middle" font-size="11" fill="var(--accent, #258981)">输入 75</text>
<rect x="422" y="12" width="338" height="198" rx="9" fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)"/>
<text x="438" y="40" font-size="15" font-weight="bold">不透明度</text>
<text x="743" y="40" text-anchor="end" fill="var(--muted, #8291a2)" font-size="12">已选择 3 项</text>
<text x="438" y="73" font-size="12">不透明度 (%)</text>
<rect x="438" y="85" width="296" height="36" rx="5" fill="none" stroke="var(--accent, #258981)"/>
<rect x="439" y="86" width="221" height="34" rx="4" fill="var(--accent, #258981)" opacity=".13"/>
<text x="586" y="108" text-anchor="middle">75</text>
<text x="438" y="154" font-size="12" fill="var(--success, #279268)">卡片 A　　75%</text>
<text x="438" y="173" font-size="12" fill="var(--success, #279268)">卡片 B　　75%</text>
<text x="438" y="192" font-size="12" fill="var(--success, #279268)">卡片 C　　75%</text>
</g>
</svg>

特殊的多选交互依然可以由插件提供，但大部分标准场景不需要再额外实现。

---

## 06 / 第五张手稿：Property 与 Signal 的分离

这个地方可能是我们整个架构中最需要仔细考虑的地方。

我们现在的 DriverValue 支持：

```csharp
Number
Bool
Color
String
Vector2
```

最近为了支持完整画刷等复杂属性，我们又引入了 Snapshot。

它解决了问题，但我认为不应该让这个方向无限扩张。

因为：

**一个可以被编辑的东西，不一定是一个适合被实时求值的东西。**

例如：

| 数据 | Property | Signal |
|---|---|---|
| 不透明度 | ✓ | ✓ |
| 颜色 | ✓ | ✓ |
| 向量 | ✓ | ✓ |
| 文字 | ✓ | ✓ |
| 字体 | ✓ | 默认不开放 |
| 图片引用 | ✓ | 默认不开放 |
| 渐变色标集合 | ✓ | — |
| 完整画刷 | ✓ | — |
| 着色器源码 | ✓ | — |
| Prefab 引用 | ✓ | — |

我希望未来 Driver 系统只关心自己能够处理的信号。

```mermaid
flowchart LR
    A[PropertyType] --> B[Property Codec]
    A --> C[Property Editor]
    A --> D{Signal Adapter?}
    D -->|有| E[Driver Slot]
    D -->|无| F[仅静态编辑]
    E --> G[Driver Engine]
    H[Property Binding] --> I[基值]
    I --> G
    G --> J[最终有效值]
```

### 我倾向于保留现有的 DriverValue

它是高频运行时的数据结构，应该尽量保持紧凑，不装载复杂对象，不引入额外的动态分派。

而参数覆盖、结构化字段持久化则使用独立的值协议。

可能是：

```csharp
PropertyValue
```

也可能根本不需要统一的 `PropertyValue`，而是通过泛型和非泛型描述符边界，分别处理类型擦除。

这个我还没有完全想好。

但有一件事我比较确定：

**不要为了让画刷可以公开，就让 DriverEngine 学会计算画刷。**

---

## 07 / 第六张手稿：数据的所有权与引用

我觉得这一部分甚至可能比 PropertyType 更加重要。

过去几轮我们在画刷、变量、函数、Prefab 上不断遇到的问题，很多本质上都是：

> 这个东西属于谁？它引用了谁？复制时应该复制谁？删除时谁会失效？

我想明确区分两张图。

### 所有权树

```mermaid
flowchart TD
    S[Scene] --> E[Clock Element]
    E --> M[Background Modifier]
    M --> B[Brush]
    B --> G1[Gradient Stop A]
    B --> G2[Gradient Stop B]
    G1 --> D[Color Driver Stack]
    D --> O[Variable Operation]
    S --> V[Theme Color Variable]
```

它决定：

- 生命周期。
- 状态序列化。
- 对象复制。
- 历史记录。
- 内容遍历。
- 身份生成。

### 引用图

```mermaid
flowchart LR
    A[Clock A] --> B[Theme Color]
    C[Clock B] --> B
    D[Card Background] --> B
    E[Image Element] --> F[Image Asset]
    G[Brush] --> F
    H[Prefab Instance A] --> I[Card Template]
    J[Prefab Instance B] --> I
```

它决定：

- 依赖关系。
- 引用完整性。
- 资源收集。
- 删除保护。
- 打包导出。
- ID 重映射。
- 特定领域的循环检测。

两张图使用同一套对象身份，但拥有完全不同的语义。

所有权必须无环、单一父级；引用则可以共享目标，是否允许环由具体领域决定。

### 将复制变成框架的通用能力

例如：

```csharp
var clone = context.Clone(element);
```

框架自动完成：

1. 遍历拥有的全部子对象。
2. 为需要独立身份的对象生成新 ID。
3. 建立旧 ID 到新 ID 的映射。
4. 重写复制范围内的引用。
5. 保留复制范围外的合法引用。

以后无论是复制组件、提取预置、解包预置、跨壁纸复制，还是导入一个组合，都可以复用这份基础设施。

当然，不同操作的跨作用域策略仍然不同，不能用一个无条件的深复制解决全部问题。

---

## 08 / 第七张手稿：Runtime 不应该被编辑器架构拖累

这里我要给自己踩一下刹车

上面画的东西看起来很美好，但如果最后导致每帧都在查字典、反射、遍历字段、构建 PropertyValue，那我们就彻底走歪了。

所以我认为应该存在明确的冷路径和热路径。

<svg viewBox="0 0 820 387" xmlns="http://www.w3.org/2000/svg">
<g font-size="13" fill="currentColor">
<rect x="10" y="10" width="800" height="153" rx="10" stroke="var(--c1, #598fcd)" fill="var(--c1, #598fcd)" fill-opacity=".035"/>
<text x="28" y="35" font-size="14" font-weight="bold" fill="var(--c1, #598fcd)">Cold Path · 注册 / 加载 / 编辑 / 结构变化</text>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="28" y="54" width="167" height="52" rx="6"/>
<rect x="228" y="54" width="167" height="52" rx="6"/>
<rect x="428" y="54" width="167" height="52" rx="6"/>
<rect x="628" y="54" width="164" height="52" rx="6"/>
</g>
<g text-anchor="middle">
<text x="111" y="77">Model Schema</text><text x="111" y="94" font-size="11" fill="var(--muted, #8291a2)">类型与属性描述</text>
<text x="311" y="77">Resolver</text><text x="311" y="94" font-size="11" fill="var(--muted, #8291a2)">身份与引用解析</text>
<text x="511" y="77">Compiler</text><text x="511" y="94" font-size="11" fill="var(--muted, #8291a2)">访问器与依赖计划</text>
<text x="710" y="77">Runtime Plan</text><text x="710" y="94" font-size="11" fill="var(--muted, #8291a2)">紧凑执行计划</text>
</g>
<path d="M195 80H228M395 80H428M595 80H628" stroke="var(--c1, #598fcd)" fill="none" stroke-width="1.5"/>
<text x="28" y="137" font-size="12" fill="var(--muted, #8291a2)">允许描述符、字典、验证、序列化、一次性分配</text>
<path d="M710 106V188H110V241" stroke="var(--accent, #258981)" fill="none" stroke-width="1.5"/>
<path d="M104 233L110 241L116 233" stroke="var(--accent, #258981)" fill="none" stroke-width="1.5"/>
<rect x="10" y="204" width="800" height="170" rx="10" stroke="var(--success, #279268)" fill="var(--success, #279268)" fill-opacity=".035"/>
<text x="28" y="229" font-size="14" font-weight="bold" fill="var(--success, #279268)">Hot Path · 实时运行</text>
<g fill="var(--surface, transparent)" stroke="var(--border, #9ca9b5)">
<rect x="28" y="246" width="167" height="52" rx="6"/>
<rect x="228" y="246" width="167" height="52" rx="6"/>
<rect x="428" y="246" width="167" height="52" rx="6"/>
<rect x="628" y="246" width="164" height="52" rx="6"/>
</g>
<g text-anchor="middle">
<text x="111" y="276">Signal Sources</text>
<text x="311" y="276">Driver Engine</text>
<text x="511" y="276">Effective Values</text>
<text x="710" y="276">Render</text>
</g>
<path d="M195 272H228M395 272H428M595 272H628" stroke="var(--success, #279268)" stroke-width="1.5" fill="none"/>
<text x="28" y="328" fill="var(--muted, #8291a2)" font-size="12">类型化访问 · 按需计算 · 增量更新 · 无额外装箱</text>
<text x="28" y="351" fill="var(--success, #279268)" font-size="12">普通静态属性不应该承担驱动或 Inspector 的逐帧开销。</text>
</g>
</svg>

这也是为什么我不希望直接把 `IPropertyBinding<T>` 塞给每一个运行时控件。

编辑器的 Binding 和运行时的 Values 应该是两套面向不同访问模式的接口，共享底层字段描述，而不是共享全部实现。

我们现有的 DriverEngine 已经在往这个方向发展了，我不想推倒它。

---

## 09 / 那么最终的架构长什么样？

这是我目前心中的全景图。

```mermaid
flowchart TB
    subgraph Plugin[插件声明层]
        PT[Property Types]
        MS[Model Schema]
        UI[Inspector Layout]
        RT[Runtime / View]
        G[Gizmo]
    end

    subgraph Content[内容模型层]
        N[ModelNode]
        F[Fields]
        O[Ownership]
        R[References]
        N --> F
        N --> O
        N --> R
    end

    subgraph Services[通用能力层]
        S[Serialization]
        H[History]
        C[Clone & Remap]
        A[Asset Discovery]
        B[Property Binding]
        P[Public Parameters]
    end

    subgraph Presentation[呈现与交互层]
        I[Inspector]
        W[Wallpaper Settings]
        PF[Prefab Instance]
        D[Driver Engine]
        V[Scene Runtime]
    end

    PT --> MS
    MS --> N
    Content --> Services
    UI --> I
    B --> I
    B --> W
    B --> PF
    P --> W
    P --> PF
    F --> D
    D --> V
    RT --> V
    G --> I
```

我希望最后达到的状态是：

- 插件开发者不需要知道 Prefab 的实现。
- Inspector 不需要认识每一种插件模型。
- 素材库不需要认识每一种引用素材的组件。
- 打包器不需要知道画刷的内部 JSON 结构。
- 历史系统不需要认识渐变色标。
- 参数系统不需要为不同的字段类型编写分支。
- DriverEngine 不需要认识任何复杂编辑控件。

各个系统都只需要理解自己所消费的那部分协议。

---

## 10 / 这套架构会带来哪些以前难以实现的能力？

这是最让我兴奋的部分。

一旦框架真正理解了内容，我们以后可以自然地做很多东西。

| 功能 | 依赖的底层能力 |
|---|---|
| 通用多选编辑 | Property Binding |
| 属性级复制粘贴 | Property Codec |
| 属性收藏、搜索 | Model Schema |
| 样式预设 | 字段快照 |
| 批量替换字体、颜色、素材 | 类型化内容遍历 |
| 动画关键帧 | Signal Adapter |
| 自动生成插件设置页 | Inspector Layout |
| 参数控件样式定制 | Property Editor |
| Prefab 差异比较 | 稳定身份与字段比较 |
| 全局引用查找 | Reference Graph |
| 资源垃圾回收 | Reference Graph |
| 跨场景组件复制 | Clone & Remap |
| 插件缺失后的内容保留 | 未知状态协议 |
| 文本化属性编辑、自动化 | Model Schema |

而且这些能力不应该要求所有旧插件重新适配一遍。

这才是统一内容模型真正的价值。

---

## 11 / 我不想做什么？

我也非常担心我们一不小心把 Desuwa 做成一个架构宇宙

所以有几条红线我想提前画出来。

### 不做万能对象系统

- 不建立第二套 CLR 类型系统。
- 不把所有值都包装成 ModelNode。
- 不要求每个普通字段都拥有 GUID。
- 不把 Runtime 全部改成动态属性访问。
- 不引入逐帧反射或 JSON 转换。
- 不禁止手写 Inspector。
- 不强制插件开发者学习一套复杂 DSL。
- 不为尚不存在的需求设计庞大的扩展接口。


最重要的验收标准应该是：

**一个最简单的插件，在新架构下应该比现在更容易写，而不是更难写。**

---

## 12 / 如果由我来安排演进顺序

我会分成以下几轮，而不是一次大爆炸式重写。

| Phase | 主题 | 核心目标 |
|---|---|---|
| 01 | Property Type | 分离类型语义与字段声明 |
| 02 | Property Binding | 统一编辑与覆盖访问 |
| 03 | Property / Signal | 移除复杂属性对 DriverValue 的依赖 |
| 04 | Content Schema | 统一字段、子对象、集合描述 |
| 05 | Reference Protocol | 统一资产与内容引用 |
| 06 | Persistence | 收敛手写状态存储 |
| 07 | Inspector | 进一步迁移表单及自动多选 |
| 08 | Runtime | 优化有效值访问与覆盖策略 |
| 09 | Developer Experience | Source Generator 与 API 精简 |

每个阶段都应该保持现有作品可读、运行时语义稳定，并提供明确的迁移路径。

---

## 13 / 留给我们手稿讨论的几个问题

我现在有几个还没有完全想明白、非常想听听你意见的问题。

### ① Property Type 究竟应该有多大？

它是一个纯粹的类型描述符，还是应该拥有一整套编辑、验证、序列化、引用收集和驱动适配能力？

我偏向后者，但通过可组合的能力实现，避免巨型基类。

### ② OwnedModel 和普通 Property 的边界在哪里？

例如画刷。

它可以被视为一个属性，也可以被视为由很多属性组成的小型内容模型。

我认为应该允许它同时具有这两种视角，但不能因此存在两份独立的真实数据。

### ③ Variable 是否应该也成为一种普通的内容模型？

甚至进一步：

未来是否应该允许作者创建：

- 画刷变量；
- 字体变量；
- 素材变量；
- 自定义结构变量。

它们不一定参与实时 Driver 求值，但可以作为共享配置被多个组件引用。

这个方向很有诱惑力。

### ④ 我们真的需要把所有共享数据都叫作变量吗？

我隐约觉得未来可能需要类似这样的划分：

```text
Variable    实时变化的值
Resource    可复用的内容
Parameter   对外公开的接口
Property    对象拥有的属性
Signal      运行时求值的数据
```

它们可以互相连接，但不是同一个概念。

### ⑤ 最激进的一个问题：我们是否应该让内容模型脱离 Avalonia？

不是说把整个 Framework 立刻拆成无 UI 依赖的程序集。

而是让内容描述、状态、依赖关系、复制、引用解析等能力，从设计上不再必须依赖 Avalonia 控件。

这样未来我们甚至可以在没有启动桌面 UI 的情况下，完成作品检查、转换、打包、迁移和批处理。

---

说实话，我现在脑子里最核心的一张手稿，其实只有这么几行：

> **Type 定义一种数据是什么。**  
> **Field 定义它在这里意味着什么。**  
> **Model 定义这些数据如何组成内容。**  
> **Binding 定义我们正在编辑谁。**  
> **Runtime 定义内容如何表现。**  
> **Parameter 定义作者希望别人能够改变什么。**

如果这六个概念能够真正做到边界清晰，又足够容易组合，那么我觉得 Desuwa 的插件内容架构就基本成型了。

接下来无论是函数、组合、预置、资源、时间轴，还是更复杂的交互系统，都可以在上面继续生长，而不必每次重新发明一次属性系统。
