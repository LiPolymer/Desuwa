# JavaScript 数值驱动（实验）

代码随文档保存。默认旁路并提示，只有在可信场景中才应启用。用独立进程启动，例如 PowerShell：

```powershell
$env:DESUWA_JS_DRIVER = '1'
dotnet run --project Desuwa
```

开关对该进程加载的所有文档生效。测试结束后关闭程序并执行 `Remove-Item Env:DESUWA_JS_DRIVER`。脚本在采样线程同步执行，Jint 限制不能替代进程隔离。

给圆角等数值属性添加「处理 → JavaScript 数值」，将强度设为 8。用以下函数体让半径在原值与原值加 8 之间缓动，周期两秒：

```js
const phase = (1 - Math.cos(t * Math.PI)) / 2;
return input + amount * phase;
```

- input 为上游数值，amount 为可再挂驱动的强度。
- t 为操作累计时间，dt 为本次时间增量，单位秒。previous 为上次有效输出，缺省取 input。
- 只接受同步返回的有限数字。尝试 `return NaN;` 查看旁路提示，再改成 `return input * 2;` 恢复。
- 每个运行实例复用解释器。改代码会重建解释器，发生错误后暂停到代码改变或实例重建。建议用 previous 表达反馈，避免依赖全局状态。
- 不暴露 CLR、场景对象和 MCP API。禁用字符串编译，限制源码长度 4096、语句数 2048、递归深度 32、单次执行时间 20 ms 和内存分配 2 MiB。持续采样有开销，大量实例或复杂脚本可能影响帧率。
