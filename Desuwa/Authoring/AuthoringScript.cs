using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Framework.Plugins;
using Jint;
using Jint.Runtime;

namespace Desuwa.Services;

internal sealed record PatchResult(long Revision, Dictionary<string, Guid> Ids);
internal sealed record ScriptInput(long Revision, byte[] Document, object? View = null);
internal sealed record ScriptOutput(JsonObject[] Operations, JsonNode? Result) {
    // Return only the aliases the script chose to report, not hundreds of generated IDs.
    internal object Report(long revision, PatchResult? patch = null) {
        JsonNode? Resolve(JsonNode? node) {
            if (node is JsonValue value && value.TryGetValue<string>(out var key) && patch!.Ids.TryGetValue(key, out var id))
                return JsonValue.Create(id);
            if (node is JsonObject record) {
                foreach (var keyName in record.Select(p => p.Key).ToArray())
                    if (Resolve(record[keyName]) is { } resolved) record[keyName] = resolved;
            } else if (node is JsonArray array) {
                for (int i = 0; i < array.Count; i++)
                    if (Resolve(array[i]) is { } resolved) array[i] = resolved;
            }
            return null;
        }
        var result = patch == null ? Result : Resolve(Result) ?? Result;
        return new { revision = patch?.Revision ?? revision, operations = Operations.Length, result };
    }
}

internal static class AuthoringScript {
    internal const int MaxOperations = 1024;
    internal const string ExecuteHelp = "Run a synchronous JavaScript function body on the specified revision; one atomic undo. Use script.describe for API. Return only useful JSON (handles return IDs). No host access.";
    internal const string EvaluateHelp = "Read-only JavaScript function body on a snapshot. Example: return scene.elements('clock').map(e=>[e.id,e.name,e.bounds]);";
    internal const string DescribeHelp = "Get JavaScript API help, a registered type's schema (type), or TypeScript declarations (typescript=true). Core IDs accept short names.";
    static readonly SemaphoreSlim Slot = new(1, 1);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        MaxDepth = 256, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    static readonly Lazy<string> Library = new(() => {
        using var stream = typeof(AuthoringScript).Assembly.GetManifestResourceStream("Desuwa.Authoring.SceneScript.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    // Only JSON strings cross the interpreter boundary. All model factories, codecs and
    // validation stay on the owning dispatcher, behind the existing patch transaction.
    internal static async Task<ScriptOutput> RunAsync(ScriptInput input, string code, bool writable, CancellationToken token) {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 65536) throw new ArgumentException("Expected 1–65536 characters of JavaScript.");
        if (!Slot.Wait(0)) throw new InvalidOperationException("Another script is running.");
        try {
            return await Task.Run(() => Run(input, code, writable, token), token).ConfigureAwait(false);
        } finally { Slot.Release(); }
    }

    static ScriptOutput Run(ScriptInput input, string code, bool writable, CancellationToken token) {
        using var engine = new Engine(options => {
            options.Strict().DisableStringCompilation().LimitRecursion(128).MaxStatements(200000)
                .LimitMemory(32 * 1024 * 1024).TimeoutInterval(TimeSpan.FromSeconds(2)).CancellationToken(token);
            options.Constraints.MaxArraySize = 65536;
            options.Constraints.StackOverflowGuard = true;
            options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(100);
            options.Json.MaxParseDepth = 256;
        });
        try {
            var library = engine.Evaluate(Library.Value, "SceneScript.js");
            var body = engine.Evaluate("(function(scene, canvas, driver) {\n" + code + "\n})", "author.js");
            var output = engine.Invoke(library, Encoding.UTF8.GetString(input.Document), JsonSerializer.Serialize(input.View, Json),
                writable, MaxOperations, body).AsString();
            if (Encoding.UTF8.GetByteCount(output) > 1024 * 1024) throw new InvalidOperationException("Script output exceeds 1 MiB. Return less data.");
            var parsed = JsonSerializer.Deserialize<ScriptOutput>(output, Json) ?? throw new InvalidDataException("Invalid script output.");
            if (!writable && parsed.Operations.Length != 0) throw new InvalidOperationException("Read-only script.");
            if (parsed.Operations.Length > MaxOperations) throw new InvalidOperationException("Too many operations.");
            return parsed;
        } catch (ExecutionCanceledException e) when (token.IsCancellationRequested) {
            throw new OperationCanceledException("Script cancelled.", e, token);
        } catch (JavaScriptException e) {
            throw new ArgumentException($"{e.Message}\n{e.JavaScriptStackTrace}", e);
        }
    }

    internal static object Describe(PluginRegistry registry, string? type, bool typescript) {
        if (typescript) return Declarations(registry);
        if (!string.IsNullOrEmpty(type)) return Catalog.Describe(registry[type.Contains(':') ? type : "desuwa.core:" + type]);
        return Usage;
    }

    const string Usage = """
            Synchronous strict JS body. Return JSON. scene.root, scene.get(id), scene.elements(type?), scene.selection, scene.variables.
            scene.create(type,{name?,...fields}) or parent.create; e.children, e.modifiers, e.name, e.type, e.id, e.enabled, e.fields, e.get(key), e.placement.
            e.set(key,value) or e.set(fields), e.rename(name), e.enable(bool), e.place(fields), e.modifier(type,fields?), e.layout(type,fields?), e.owned(key), e.move(index), e.remove().
            e.drive(field,[driver(type,fields?,stacks?),driver.variable(v)]); scene.variable(name,kind,value), v.setValue(value), e.expose(field,name,group?).
            Core type shorthand 'clock' = 'desuwa.core:clock'. Use catalog.search and script.describe(type) for native encoded values. scene.patch(op) appends a raw operation without updating the JS view.
            Live canvas.width/height, canvas.contains(e.bounds) are DIP measurements BEFORE edits; canvas and bounds are null offline. Missing fields use plugin defaults at commit.
            1024 operations, 200000 statements, 2 seconds. No CLR, file, network or dynamic code. Example: for(let i=0;i<6;i++) scene.create('clock',{name:`Clock ${i}`,format:'HH:mm'}).place({left:i*180,top:40,width:170,height:80}); return scene.elements('clock').length;
            """;

    static string Declarations(PluginRegistry registry) {
        var text = new StringBuilder();
        static string Quote(string value) => JsonSerializer.Serialize(value);
        static string FieldType(ModelField field) {
            if (!field.Choices.IsDefaultOrEmpty) return string.Join(" | ", field.Choices.Select(c => Quote(c.Id)));
            return field.Type.EncodeBoxed(field.DefaultObject)?.GetValueKind() switch {
                JsonValueKind.String => "string", JsonValueKind.Number => "number",
                JsonValueKind.True or JsonValueKind.False => "boolean", JsonValueKind.Array => "unknown[]", _ => "unknown"
            };
        }
        void Map<T>(string name) where T : ModelRegistration {
            text.Append("interface ").Append(name).AppendLine(" {");
            foreach (var entry in registry.Registrations.OfType<T>().OrderBy(r => r.Id, StringComparer.Ordinal)) {
                text.Append("  ").Append(Quote(entry.Id)).Append(": { ");
                foreach (var field in entry.GetFields().Where(f => f.IsWritable && !f.Transient))
                    text.Append(Quote(field.Id)).Append("?: ").Append(FieldType(field)).Append("; ");
                text.AppendLine("};");
                if (entry.Id.StartsWith("desuwa.core:", StringComparison.Ordinal))
                    text.Append("  ").Append(Quote(entry.Id[12..])).Append(": ").Append(name).Append('[').Append(Quote(entry.Id)).AppendLine("];");
            }
            text.AppendLine("}");
        }
        Map<ElementRegistration>("SceneElements");
        Map<ModifierRegistration>("SceneModifiers");
        Map<ArrangementRegistration>("SceneLayouts");
        Map<DriverRegistration>("SceneDrivers");
        return text.AppendLine("""
            interface SceneBounds { x:number; y:number; width:number; height:number }
            type SceneStep = {type:string; fields?:object; stacks?:Record<string,SceneStep[]>} | {variable:string};
            declare function driver<K extends keyof SceneDrivers>(type:K, fields?:SceneDrivers[K], stacks?:Record<string,SceneStep[]>):SceneStep;
            declare namespace driver { function variable(v:SceneVariable|string):SceneStep; }
            interface SceneModel<F = Record<string,unknown>> {
              readonly id:string; readonly type:string; readonly fields:F; readonly enabled:boolean;
              get<K extends keyof F>(key:K):F[K]; set<K extends keyof F>(key:K,value:F[K]):this; set(fields:Partial<F>):this;
              drive(field:string, steps:SceneStep[]):this; owned(key:string):SceneModel; expose(field:string,name:string,group?:string):this;
              enable(value:boolean):this; remove():void; move(index:number):this;
            }
            interface SceneVariable extends SceneModel { readonly name:string; readonly value:unknown; readonly kind:string; setValue(value:unknown):this; rename(name:string):this; }
            interface SceneCreator { create<K extends keyof SceneElements>(type:K, options?:SceneElements[K] & {name?:string}):SceneItem<SceneElements[K]>; }
            interface SceneItem<F = Record<string,unknown>> extends SceneModel<F>, SceneCreator {
              readonly name?:string; readonly bounds:SceneBounds|null; readonly placement:Record<string,unknown>;
              readonly children:SceneItem[]; readonly modifiers:SceneModel[];
              rename(name:string):this; place(fields:Record<string,unknown>):this;
              modifier<K extends keyof SceneModifiers>(type:K, fields?:SceneModifiers[K]):SceneModel<SceneModifiers[K]>;
              layout<K extends keyof SceneLayouts>(type:K, fields?:SceneLayouts[K]):SceneModel<SceneLayouts[K]>;
            }
            declare const canvas: (Pick<SceneBounds,'width'|'height'> & {contains(bounds:SceneBounds|null):boolean}) | null;
            declare const scene: SceneCreator & {
              readonly root:SceneItem; readonly selection:SceneItem[]; readonly variables:SceneVariable[];
              get(id:string):SceneItem|SceneVariable|SceneModel|undefined; elements():SceneItem[];
              elements<K extends keyof SceneElements>(type:K):SceneItem<SceneElements[K]>[];
              variable(name:string,kind:string,value:unknown):SceneVariable; patch(op:Record<string,unknown>):void;
            };
            """).ToString();
    }
}
