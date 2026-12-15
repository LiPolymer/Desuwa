using System.Collections.Immutable;
using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Expressions;

public enum ExpressionType { Number, Text, Curve }

public abstract record ExpressionNode(ExpressionType Type);
public abstract record ExpressionLiteral(ExpressionType Type) : ExpressionNode(Type);
public sealed record NumberLiteral(double Value) : ExpressionLiteral(ExpressionType.Number);
public sealed record TextLiteral(string Value) : ExpressionLiteral(ExpressionType.Text);
public sealed record CurveLiteral(ImmutableArray<DayKey> Keys) : ExpressionLiteral(ExpressionType.Curve);
public sealed record InputUse(string Id, ExpressionType ValueType) : ExpressionNode(ValueType);
public sealed record VariableUse(Guid Id, ExpressionType ValueType) : ExpressionNode(ValueType);
public sealed record CallExpression(string Id, ExpressionType Result, ImmutableArray<ExpressionNode> Arguments) : ExpressionNode(Result);
public sealed record TextTemplate(ImmutableArray<ExpressionNode> Parts) : ExpressionNode(ExpressionType.Text);

public sealed record SceneVariable(Guid Id, string Name, ExpressionNode Body);
public sealed record ExpressionSymbol(string Id, string Name, ExpressionType Type, ImmutableArray<ExpressionType> Parameters) {
    internal static bool NameStart(char c) => c == '_' || char.IsLetter(c);
    internal static bool NamePart(char c) => NameStart(c) || char.IsDigit(c);
    internal static bool ValidName(string name) => name.Length != 0 && NameStart(name[0]) && name.Skip(1).All(NamePart);
}

internal sealed record ExpressionInput(ExpressionSymbol Symbol, ExpressionLiteral Initial);
internal sealed record ExpressionFunction(ExpressionSymbol Symbol,
    Func<IReadOnlyList<ExpressionLiteral>, DateTimeOffset, ExpressionLiteral?> Invoke, bool UsesClock = false);
