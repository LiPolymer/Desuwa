using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Expressions;

public static class ExpressionLanguage {
    internal enum Kind { End, Bad, Number, String, Name, Punctuation, Cursor }
    internal readonly record struct Token(Kind Kind, int Start, int Length, string Text);
    internal readonly record struct Suggestion(string Label, string Detail, string Insert);
    internal readonly record struct Completion(int Start, int Length, IReadOnlyList<Suggestion> Items);

    static readonly JsonSerializerOptions Strings = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static bool Digit(char c) => char.IsAsciiDigit(c);

    internal static IEnumerable<Token> Lex(string source, int offset = 0) {
        for (int i = 0; i < source.Length;) {
            if (char.IsWhiteSpace(source[i])) { i++; continue; }
            int start = i;
            char c = source[i++];
            Kind kind;
            var punctuation = c switch { '（' => '(', '）' => ')', '，' => ',', _ => c };
            if (ExpressionSymbol.NameStart(c)) {
                while (i < source.Length && ExpressionSymbol.NamePart(source[i])) i++;
                kind = Kind.Name;
            } else if (Digit(c) || c == '.' && i < source.Length && Digit(source[i])) {
                while (i < source.Length && Digit(source[i])) i++;
                if (c != '.' && i < source.Length && source[i] == '.') {
                    i++;
                    while (i < source.Length && Digit(source[i])) i++;
                }
                if (i < source.Length && source[i] is 'e' or 'E') {
                    i++;
                    if (i < source.Length && source[i] is '+' or '-') i++;
                    while (i < source.Length && Digit(source[i])) i++;
                }
                kind = Kind.Number;
            } else if (c == '"') {
                kind = Kind.Bad;
                while (i < source.Length) {
                    if (source[i++] == '"') { kind = Kind.String; break; }
                    if (source[i-1] == '\\' && i < source.Length) i++;
                }
            } else {
                kind = c == '\u0000' ? Kind.Cursor : "()+-*/,[]:=~".Contains(punctuation) ? Kind.Punctuation : Kind.Bad;
            }
            yield return new Token(kind, start + offset, i - start,
                punctuation != c ? punctuation.ToString() : source[start..i]);
        }
        yield return new Token(Kind.End, source.Length + offset, 0, "");
    }

    readonly record struct Region(int Start, int Length);
    static IEnumerable<Region> Interpolations(string source) {
        for (int i = 0; i < source.Length; i++) {
            if (source[i] is '{' or '}' && i + 1 < source.Length && source[i + 1] == source[i]) { i++; continue; }
            if (source[i] != '{') continue;
            int start = ++i;
            bool quoted = false;
            for (; i < source.Length; i++) {
                if (quoted && source[i] == '\\') { i++; continue; }
                if (source[i] == '"') quoted = !quoted;
                if (!quoted && source[i] == '}') break;
            }
            yield return new Region(start, Math.Min(i, source.Length) - start);
        }
    }

    internal static IEnumerable<Token> Tokens(string source, bool template) {
        if (!template) return Lex(source);
        return Interpolations(source).SelectMany(r => Lex(source.Substring(r.Start, r.Length), r.Start));
    }

    public static bool TryParse(string source, SceneExpressions scope, ExpressionType type,
        out ExpressionNode? expression, out string? error, bool template = false) {
        try {
            expression = template ? ParseTemplate(source, scope) : new Parser(source, 0, scope).Parse(type);
            error = null;
            return true;
        } catch (ParseError e) {
            expression = null;
            error = $"第 {e.Position + 1} 字符：{e.Message}";
            return false;
        }
    }

    static ExpressionNode ParseTemplate(string source, SceneExpressions scope) {
        var parts = ImmutableArray.CreateBuilder<ExpressionNode>();
        int previous = 0;
        void Literal(int end) {
            var text = source[previous..end].Replace("{{", "{").Replace("}}", "}");
            if (text.Length != 0) parts.Add(new TextLiteral(text));
        }
        foreach (var r in Interpolations(source)) {
            int end = r.Start + r.Length;
            if (end == source.Length) throw new ParseError(end, "缺少 }");
            Literal(r.Start - 1);
            var value = new Parser(source.Substring(r.Start, r.Length), r.Start, scope).Parse();
            if (value.Type == ExpressionType.Curve) throw new ParseError(r.Start, "曲线数据不能直接插入文字");
            // A literal written inside braces stays distinguishable from template prose.
            parts.Add(value is TextLiteral ? new TextTemplate([value]) : value);
            previous = end + 1;
        }
        Literal(source.Length);
        return new TextTemplate(parts.ToImmutable());
    }

    internal static Completion Complete(string source, int caret, SceneExpressions scope, ExpressionType type, bool template) {
        Region? region = template
            ? Interpolations(source).Where(r => caret >= r.Start && caret <= r.Start + r.Length).Select(r => (Region?)r).FirstOrDefault()
            : new Region(0, source.Length);
        if (region is not { } r) return new(caret, 0, []);
        string text = source.Substring(r.Start, r.Length);
        int start = caret - r.Start, end = start;
        foreach (var token in Lex(text)) {
            if (start < token.Start || start > token.Start + token.Length) continue;
            if (token.Kind == Kind.Name) {
                start = token.Start;
                end = token.Start + token.Length;
                break;
            }
            if (token.Kind is Kind.String or Kind.Bad or Kind.Number
                && start > token.Start && start <= token.Start + token.Length)
                return new(caret, 0, []);
        }

        ExpressionType? wanted;
        try {
            new Parser(text[..start] + '\u0000' + text[end..], r.Start, scope, completion: true)
                .Parse(template ? null : type);
            return new(caret, 0, []);
        } catch (CompletionPoint point) {
            wanted = point.Expected;
        } catch (ParseError) {
            return new(caret, 0, []);
        }

        const int limit = 10;
        string prefix = text[start..(caret - r.Start)];
        bool Match(string name, ExpressionType result) =>
            name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (wanted == null || wanted == result);
        bool hasParen = text.AsSpan(end).TrimStart() is ['(' or '（', ..];
        var vars = scope.Variables.Where(x => Match(x.Name, x.Body.Type))
            .Select(x => new Suggestion(x.Name, TypeName(x.Body.Type) + " · 场景变量", x.Name));
        var symbols = scope.Symbols.Where(x => Match(x.Name, x.Type)).Select(x => x.Parameters.IsDefault
            ? new Suggestion(x.Name, TypeName(x.Type) + " · 输入", x.Name)
            : new Suggestion(x.Name, $"{(x.Parameters.IsEmpty ? "函数" : "魔法变量")} · ({string.Join(", ", x.Parameters.Select(TypeName))}) → {TypeName(x.Type)}",
                hasParen ? x.Name : x.Name + "("));
        var items = vars.Concat(symbols).OrderBy(x => x.Label, StringComparer.Ordinal).Take(limit).ToList();
        if (wanted == ExpressionType.Curve && prefix.Length == 0)
            items.Insert(0, new("关键点", "HH:mm=数值，~ 表示柔和过渡", "[00:00=0, 12:00=1~]"));
        return new(start + r.Start, end - start, items);
    }

    internal static string TypeName(ExpressionType type) => type switch {
        ExpressionType.Number => "数字", ExpressionType.Text => "文字", ExpressionType.Curve => "曲线", _ => type.ToString()
    };

    public static string Print(ExpressionNode expression, SceneExpressions scope, bool template = false) {
        string Code(ExpressionNode node) => node switch {
            NumberLiteral n => n.Value.ToString("R", CultureInfo.InvariantCulture),
            TextLiteral s => JsonSerializer.Serialize(s.Value, Strings),
            VariableUse v => scope.Variables.FirstOrDefault(x => x.Id == v.Id)?.Name ?? "缺失变量_" + v.Id.ToString("N"),
            InputUse i => Symbol(i.Id),
            CurveLiteral c => "[" + string.Join(", ", c.Keys.Select(k => $"{k.Time}={k.Value.ToString("R", CultureInfo.InvariantCulture)}{(k.Smooth ? "~" : "")}")) + "]",
            CallExpression c when c.Id == "core.negate" => $"-({Code(c.Arguments[0])})",
            CallExpression c when Operator(c.Id) is { } op => $"({Code(c.Arguments[0])} {op} {Code(c.Arguments[1])})",
            CallExpression c => $"{Symbol(c.Id)}({string.Join(", ", c.Arguments.Select(Code))})",
            TextTemplate { Parts.Length: 1 } s => Code(s.Parts[0]),
            TextTemplate s => string.Join(" + ", s.Parts.Select(Code)),
            _ => throw new ArgumentException("Unknown expression node.", nameof(expression))
        };
        string Symbol(string id) => scope.Symbols.FirstOrDefault(x => x.Id == id)?.Name
            ?? "缺失符号_" + new string(id.Select(c => ExpressionSymbol.NamePart(c) ? c : '_').ToArray());
        static string Escape(string literal) => literal.Replace("{", "{{").Replace("}", "}}");
        if (!template) return Code(expression);
        if (expression is TextLiteral t) return Escape(t.Value);
        if (expression is TextTemplate text)
            return string.Concat(text.Parts.Select(p => p is TextLiteral literal ? Escape(literal.Value) : "{" + Code(p) + "}"));
        return "{" + Code(expression) + "}";
    }

    static string? Operator(string id) => id switch {
        "core.add" or "core.concat" => "+", "core.subtract" => "-", "core.multiply" => "*", "core.divide" => "/", _ => null
    };

    sealed class ParseError(int position, string message) : Exception(message) {
        public int Position { get; } = position;
    }
    sealed class CompletionPoint(ExpressionType? expected) : Exception {
        public ExpressionType? Expected { get; } = expected;
    }

    sealed class Parser(string source, int offset, SceneExpressions scope, bool completion = false) {
        readonly Token[] _tokens = Lex(source, offset).ToArray();
        int _next;
        int _size;
        Token Current => _tokens[_next];
        ParseError Error(string message) => new(Current.Start, message);
        Token Take() => _tokens[_next++];
        bool Eat(string value) {
            if (Current.Text != value) return false;
            Take();
            return true;
        }
        void Expect(string value) {
            if (!Eat(value)) throw Error($"缺少 {value}");
        }

        public ExpressionNode Parse(ExpressionType? expected = null) {
            var result = Value(expected);
            Check(result, expected);
            if (Current.Kind != Kind.End) throw Error("此处应结束");
            return result;
        }

        static int Priority(string op) => op switch { "+" or "-" => 1, "*" or "/" => 2, _ => 0 };
        ExpressionNode Value(ExpressionType? expected, int precedence = 1, int depth = 0) {
            // A long flat chain is still a deep syntax tree when serialized.
            if (++_size > 64) throw Error("单条表达式太长，可拆成几个场景变量");
            var left = Atom(expected, depth);
            while (Priority(Current.Text) >= precedence) {
                var op = Take();
                var right = Value(op.Text == "+" ? left.Type : ExpressionType.Number, Priority(op.Text) + 1, depth + 1);
                bool text = op.Text == "+" && left.Type == ExpressionType.Text && right.Type == ExpressionType.Text;
                if (!text && (left.Type != ExpressionType.Number || right.Type != ExpressionType.Number))
                    throw new ParseError(op.Start, "运算符需要两个数字，+ 也可以拼接两段文字");
                var id = op.Text switch {
                    "+" when text => "core.concat", "+" => "core.add", "-" => "core.subtract", "*" => "core.multiply", _ => "core.divide"
                };
                left = new CallExpression(id, text ? ExpressionType.Text : ExpressionType.Number, [left, right]);
            }
            return left;
        }

        void Check(ExpressionNode value, ExpressionType? expected) {
            if (expected is { } type && value.Type != type)
                throw Error($"需要{TypeName(type)}，得到{TypeName(value.Type)}");
        }

        ExpressionNode Atom(ExpressionType? expected, int depth) {
            var token = Current;
            if (completion && token.Kind == Kind.Cursor) throw new CompletionPoint(expected);
            if (Eat("(")) {
                var node = Value(expected, depth: depth + 1);
                Expect(")");
                return node;
            }
            if (Eat("-")) {
                var node = Value(ExpressionType.Number, 3, depth + 1);
                Check(node, ExpressionType.Number);
                return node is NumberLiteral literal ? new NumberLiteral(-literal.Value) : new CallExpression("core.negate", ExpressionType.Number, [node]);
            }
            if (Eat("[")) return ReadCurve();
            if (token.Kind == Kind.Number) return new NumberLiteral(ReadNumber());
            if (token.Kind == Kind.String) {
                Take();
                try { return new TextLiteral(JsonSerializer.Deserialize<string>(token.Text)!); }
                catch (JsonException) { throw new ParseError(token.Start, "无效的字符串转义"); }
            }
            if (token.Kind != Kind.Name) throw Error("此处需要数字、文字、变量或函数");
            Take();
            var symbol = scope.Symbols.FirstOrDefault(s => s.Name == token.Text);
            if (Eat("(")) {
                if (symbol == null || symbol.Parameters.IsDefault)
                    throw new ParseError(token.Start, $"未知函数「{token.Text}」");
                var args = ImmutableArray.CreateBuilder<ExpressionNode>(symbol.Parameters.Length);
                foreach (var parameter in symbol.Parameters) {
                    if (args.Count != 0) Expect(",");
                    var value = Value(parameter, depth: depth + 1);
                    Check(value, parameter);
                    args.Add(value);
                }
                Expect(")");
                return new CallExpression(symbol.Id, symbol.Type, args.MoveToImmutable());
            }
            var variable = scope.Variables.FirstOrDefault(v => v.Name == token.Text);
            if (variable != null) return new VariableUse(variable.Id, variable.Body.Type);
            if (symbol != null && symbol.Parameters.IsDefault) return new InputUse(symbol.Id, symbol.Type);
            throw new ParseError(token.Start, $"未知变量「{token.Text}」");
        }

        double ReadNumber() {
            if (Current.Kind != Kind.Number ||
                !double.TryParse(Current.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                throw Error("需要有限数字");
            Take();
            return value;
        }

        int ReadInteger(int limit) {
            if (Current.Kind != Kind.Number ||
                !int.TryParse(Current.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value >= limit)
                throw Error($"需要 0–{limit - 1} 内的整数");
            Take();
            return value;
        }

        CurveLiteral ReadCurve() {
            var keys = ImmutableArray.CreateBuilder<DayKey>();
            int last = -1;
            do {
                int hour = ReadInteger(24);
                Expect(":");
                int time = hour * 60 + ReadInteger(60);
                if (time <= last) throw Error("关键点必须按时间递增");
                Expect("=");
                bool negative = Eat("-");
                double value = ReadNumber();
                keys.Add(new DayKey(new PropertyFrame(time), negative ? -value : value, Eat("~")));
                last = time;
            } while (Eat(","));
            Expect("]");
            return new CurveLiteral(keys.ToImmutable());
        }
    }
}
