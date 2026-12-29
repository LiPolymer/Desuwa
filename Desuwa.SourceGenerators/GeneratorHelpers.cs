using System.Collections;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Desuwa.SourceGenerators;

internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T> {
    public static readonly EquatableArray<T> Empty = new(ImmutableArray<T>.Empty);

    readonly ImmutableArray<T> _array;

    public EquatableArray(ImmutableArray<T> array) =>
        _array = array.IsDefault ? ImmutableArray<T>.Empty : array;

    public int Length => _array.IsDefault ? 0 : _array.Length;
    public bool IsEmpty => Length == 0;
    public T this[int index] => _array[index];

    public bool Equals(EquatableArray<T> other) {
        var a = _array.IsDefault ? ImmutableArray<T>.Empty : _array;
        var b = other._array.IsDefault ? ImmutableArray<T>.Empty : other._array;
        if (a.Length != b.Length)
            return false;
        var comparer = EqualityComparer<T>.Default;
        for (int i = 0; i < a.Length; i++) {
            if (!comparer.Equals(a[i], b[i]))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode() {
        var a = _array.IsDefault ? ImmutableArray<T>.Empty : _array;
        unchecked {
            int hash = 17;
            var comparer = EqualityComparer<T>.Default;
            foreach (var item in a)
                hash = (hash * 31) + (item is null ? 0 : comparer.GetHashCode(item));
            return hash;
        }
    }

    public ImmutableArray<T>.Enumerator GetEnumerator() =>
        (_array.IsDefault ? ImmutableArray<T>.Empty : _array).GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() =>
        ((IEnumerable<T>)(_array.IsDefault ? ImmutableArray<T>.Empty : _array)).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<T>)this).GetEnumerator();

    public static bool operator ==(EquatableArray<T> left, EquatableArray<T> right) => left.Equals(right);
    public static bool operator !=(EquatableArray<T> left, EquatableArray<T> right) => !left.Equals(right);
}

internal static class EquatableArray {
    public static EquatableArray<T> From<T>(ImmutableArray<T> array) where T : IEquatable<T> => new(array);
    public static EquatableArray<T> From<T>(IEnumerable<T> items) where T : IEquatable<T> => new(ImmutableArray.CreateRange(items));
    public static EquatableArray<T> Create<T>(params T[] items) where T : IEquatable<T> => new(ImmutableArray.Create(items));
}

internal readonly record struct LocationInfo(bool HasLocation, string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan) {
    public static readonly LocationInfo None = new(false, string.Empty, default, default);

    public static LocationInfo From(Location? location) {
        if (location == null || location == Location.None || !location.IsInSource)
            return None;
        var lineSpan = location.GetLineSpan();
        return new LocationInfo(
            true,
            lineSpan.Path ?? location.SourceTree?.FilePath ?? string.Empty,
            location.SourceSpan,
            lineSpan.Span);
    }

    public Location ToLocation() =>
        HasLocation ? Location.Create(FilePath, TextSpan, LineSpan) : Location.None;
}

internal sealed record DiagnosticSpec(
    string Id,
    LocationInfo Location,
    EquatableArray<string> MessageArgs);

internal sealed record TypeModelInfo(
    string? Namespace,
    string HintName,
    string ClassName,
    string ClassNameWithTypeParams,
    EquatableArray<string> TypeChain);

internal static class GeneratorHelpers {
    public static bool IsPartialType(INamedTypeSymbol type) {
        for (INamedTypeSymbol? cur = type; cur != null; cur = cur.ContainingType) {
            bool anyPartial = false;
            foreach (var r in cur.DeclaringSyntaxReferences) {
                if (r.GetSyntax() is TypeDeclarationSyntax td && td.Modifiers.Any(SyntaxKind.PartialKeyword)) {
                    anyPartial = true;
                    break;
                }
            }
            if (!anyPartial) return false;
        }
        return true;
    }

    public static bool InheritsFrom(ITypeSymbol type, string metadataName) {
        for (ITypeSymbol? cur = type; cur != null; cur = cur.BaseType) {
            if (cur.ToDisplayString() == metadataName)
                return true;
        }
        return false;
    }

    public static EquatableArray<string> BuildTypeChain(INamedTypeSymbol type) {
        var stack = new Stack<string>();
        for (INamedTypeSymbol? cur = type; cur != null; cur = cur.ContainingType) {
            var keyword = cur.TypeKind == TypeKind.Struct ? "struct" : "class";
            var typeParams = cur.TypeParameters.Length == 0
                ? string.Empty
                : "<" + string.Join(", ", cur.TypeParameters.Select(static tp => tp.Name)) + ">";
            stack.Push($"partial {keyword} {cur.Name}{typeParams}");
        }
        return EquatableArray.From(stack);
    }

    public static string AccessibilityToString(Accessibility accessibility) => accessibility switch {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        Accessibility.Protected => "protected",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        Accessibility.Private => "private",
        _ => "internal"
    };

    public static string ToCamelCase(string name) {
        if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0]))
            return name;
        if (name.Length == 1)
            return char.ToLowerInvariant(name[0]).ToString();
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    public static string SanitizeHintName(string name) =>
        name.Replace('<', '_').Replace('>', '_').Replace(',', '_').Replace(' ', '_').Replace(':', '_');

    public static void AppendIndent(StringBuilder sb, int level) {
        for (int i = 0; i < level; i++)
            sb.Append("    ");
    }

    public static Diagnostic CreateDiagnostic(DiagnosticDescriptor descriptor, DiagnosticSpec spec) {
        if (spec.MessageArgs.IsEmpty)
            return Diagnostic.Create(descriptor, spec.Location.ToLocation());
        var args = new object[spec.MessageArgs.Length];
        for (int i = 0; i < spec.MessageArgs.Length; i++)
            args[i] = spec.MessageArgs[i];
        return Diagnostic.Create(descriptor, spec.Location.ToLocation(), args);
    }
}
