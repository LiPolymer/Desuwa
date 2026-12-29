# Ponder 属性练习

单选图形 → 图形设置 → 练习 · 从矩形到胶囊。前两步比较半径，第三步在练习区拖动或输入 32，观察预览和完成按钮。可随时退出、重播，原图形不变。

在 InspectorForm 的 Custom 中返回以下控件。引入 Desuwa.Framework.Editing，context 为 InspectorContext，preview 是接收练习模型的控件工厂。

```cs
new Ponder<ShapeElement>(() => new ShapeElement())
    .Show(ShapeElement.CornerRadiusField, 0d, "先看直角")
    .Try(ShapeElement.CornerRadiusField, r => r >= 32, "把圆角调到至少 32")
    .Build("圆角练习", context, preview);
```

工厂每次必须返回全新、脱离场景的对象。传入属于该对象且当前可见的可写字段。Show 设置示范值，Try 使用框架编辑器和规范化后的模型值判定，后续步骤继承练习结果。预览控件可在 Render 中读取模型，编辑时会重绘。示例见 ShapePonder.cs。本实验仅演示基础值，不运行驱动栈。
