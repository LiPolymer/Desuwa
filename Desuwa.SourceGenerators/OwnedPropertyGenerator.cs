using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Desuwa.SourceGenerators;

[Generator(LanguageNames.CSharp)]
public sealed class OwnedPropertyGenerator : IIncrementalGenerator {
    const string OwnedAttributeName = "Desuwa.Framework.Plugins.OwnedAttribute";
    const string OwnedCollectionAttributeName = "Desuwa.Framework.Plugins.OwnedCollectionAttribute";
    const string ModelNodeMetadataName = "Desuwa.Framework.Plugins.ModelNode";
    const string OwnedModelMetadataName = "Desuwa.Framework.Plugins.OwnedModel";
    const string PluginsNamespace = "Desuwa.Framework.Plugins";

    static readonly DiagnosticDescriptor ContainingTypeMustBePartialModelNode = new(
        "DSW008",
        "Containing type must be a partial class inheriting from ModelNode",
        "Type '{0}' containing [Owned]/[OwnedCollection] members must be a partial class inheriting from Desuwa.Framework.Plugins.ModelNode",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor InvalidOwnedProperty = new(
        "DSW007",
        "Invalid [Owned] or [OwnedCollection] property declaration",
        "Property '{0}' has an invalid [Owned]/[OwnedCollection] declaration: {1}",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    enum ChildKind { Fixed, Slot, List }

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var owned = context.SyntaxProvider.ForAttributeWithMetadataName(
            OwnedAttributeName,
            predicate: static (node, _) => node is PropertyDeclarationSyntax,
            transform: static (ctx, _) => ExtractChild(ctx, isCollection: false))
            .Where(static item => item != null)
            .Select(static (item, _) => item!);

        var collections = context.SyntaxProvider.ForAttributeWithMetadataName(
            OwnedCollectionAttributeName,
            predicate: static (node, _) => node is PropertyDeclarationSyntax,
            transform: static (ctx, _) => ExtractChild(ctx, isCollection: true))
            .Where(static item => item != null)
            .Select(static (item, _) => item!);

        var all = owned.Collect().Combine(collections.Collect()).Select(static (pair, _) => {
            var map = new Dictionary<string, ChildGroup>(StringComparer.Ordinal);
            var order = new List<string>();
            void AddRange(ImmutableArray<ChildInfo> list) {
                foreach (var item in list) {
                    if (!map.TryGetValue(item.TypeKey, out var group)) {
                        group = new ChildGroup(item.TypeInfo);
                        map[item.TypeKey] = group;
                        order.Add(item.TypeKey);
                    }
                    group.Children.Add(item);
                }
            }
            AddRange(pair.Left);
            AddRange(pair.Right);
            var result = ImmutableArray.CreateBuilder<ChildGroup>(order.Count);
            foreach (var key in order)
                result.Add(map[key]);
            return result.MoveToImmutable();
        });

        context.RegisterSourceOutput(all, static (spc, groups) => {
            foreach (var group in groups)
                EmitGroup(spc, group);
        });
    }

    static ChildInfo? ExtractChild(GeneratorAttributeSyntaxContext ctx, bool isCollection) {
        if (ctx.TargetSymbol is not IPropertySymbol prop ||
            ctx.TargetNode is not PropertyDeclarationSyntax syntax ||
            ctx.Attributes.Length == 0)
            return null;

        var containing = prop.ContainingType;
        if (containing == null)
            return null;

        var diagnostics = new List<DiagnosticSpec>();
        var location = prop.Locations.FirstOrDefault() ?? Location.None;

        if (!IsPartialType(containing) || !InheritsFrom(containing, ModelNodeMetadataName))
            diagnostics.Add(new(ContainingTypeMustBePartialModelNode, containing.Locations.FirstOrDefault() ?? location, [containing.Name]));

        bool isPartial = syntax.Modifiers.Any(SyntaxKind.PartialKeyword);
        if (prop.IsStatic || prop.GetMethod == null)
            diagnostics.Add(new(InvalidOwnedProperty, location, [prop.Name, "property must be a non-static readable property"]));
        if (isPartial && prop.SetMethod != null)
            diagnostics.Add(new(InvalidOwnedProperty, location, [prop.Name, "partial [Owned]/[OwnedCollection] properties must be getter-only"]));

        ChildKind kind = ChildKind.Fixed;
        string childTypeFull = string.Empty;
        string propTypeFull = prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        if (isCollection) {
            if (prop.Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
                named.OriginalDefinition.MetadataName == "OwnedList`1" &&
                named.ContainingNamespace?.ToDisplayString() == PluginsNamespace &&
                InheritsFrom(named.TypeArguments[0], OwnedModelMetadataName)) {
                kind = ChildKind.List;
                childTypeFull = named.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            } else {
                diagnostics.Add(new(InvalidOwnedProperty, location, [prop.Name, "[OwnedCollection] requires an OwnedList<T> property where T : OwnedModel"]));
            }
        } else {
            if (prop.Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
                named.OriginalDefinition.MetadataName == "OwnedSlot`1" &&
                named.ContainingNamespace?.ToDisplayString() == PluginsNamespace &&
                InheritsFrom(named.TypeArguments[0], OwnedModelMetadataName)) {
                kind = ChildKind.Slot;
                childTypeFull = named.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            } else if (InheritsFrom(prop.Type, OwnedModelMetadataName)) {
                kind = ChildKind.Fixed;
                childTypeFull = propTypeFull;
                if (isPartial && prop.Type is INamedTypeSymbol fixedType && !HasParameterlessCtor(fixedType))
                    diagnostics.Add(new(InvalidOwnedProperty, location, [prop.Name, $"partial [Owned] type '{fixedType.Name}' must have an accessible parameterless constructor"]));
            } else {
                diagnostics.Add(new(InvalidOwnedProperty, location, [prop.Name, "[Owned] requires an OwnedModel or OwnedSlot<T> property"]));
            }
        }

        string key = ReadKey(ctx.Attributes[0], prop.Name);
        var ns = containing.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : null;
        var typeKey = containing.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var typeParams = containing.TypeParameters.Length == 0
            ? string.Empty
            : "<" + string.Join(", ", containing.TypeParameters.Select(static tp => tp.Name)) + ">";
        var typeInfo = new TypeModelInfo(
            Namespace: ns,
            HintName: SanitizeHintName(containing.ToDisplayString()),
            ClassName: containing.Name,
            ClassNameWithTypeParams: containing.Name + typeParams,
            TypeChain: BuildTypeChain(containing));

        return new ChildInfo(
            TypeKey: typeKey,
            TypeInfo: typeInfo,
            Name: prop.Name,
            Key: key,
            Kind: kind,
            IsPartial: isPartial,
            Accessibility: AccessibilityToString(prop.DeclaredAccessibility),
            PropertyTypeFull: propTypeFull,
            ChildTypeFull: childTypeFull,
            BackingFieldName: "__owned_" + ToCamelCase(prop.Name),
            Location: location,
            Diagnostics: diagnostics);
    }

    static void EmitGroup(SourceProductionContext spc, ChildGroup group) {
        bool hasError = false;
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in group.Children) {
            if (!seenKeys.Add(child.Key)) {
                hasError = true;
                spc.ReportDiagnostic(Diagnostic.Create(InvalidOwnedProperty, child.Location, child.Name, $"duplicate owned child key '{child.Key}'"));
            }
            foreach (var diag in child.Diagnostics) {
                hasError = true;
                spc.ReportDiagnostic(Diagnostic.Create(diag.Descriptor, diag.Location, diag.MessageArgs));
            }
        }
        if (hasError)
            return;

        var info = group.TypeInfo;
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();

        if (info.Namespace != null) {
            sb.Append("namespace ").Append(info.Namespace).AppendLine(";");
            sb.AppendLine();
        }

        int indent = 0;
        foreach (var header in info.TypeChain) {
            AppendIndent(sb, indent);
            sb.Append(header).AppendLine(" {");
            indent++;
        }

        // 1. Emit partial getter implementations where requested
        foreach (var child in group.Children) {
            if (!child.IsPartial)
                continue;
            AppendIndent(sb, indent);
            sb.Append("private ").Append(child.PropertyTypeFull).Append("? ").Append(child.BackingFieldName).AppendLine(";");
            AppendIndent(sb, indent);
            sb.Append(child.Accessibility).Append(" partial ").Append(child.PropertyTypeFull).Append(' ').Append(child.Name).Append(" => ")
              .Append(child.BackingFieldName).Append(" ??= ");
            if (child.Kind == ChildKind.Fixed)
                sb.Append("AttachOwned(new ").Append(child.ChildTypeFull).AppendLine("());");
            else
                sb.Append("new ").Append(child.PropertyTypeFull).AppendLine("(this);");
            sb.AppendLine();
        }

        // 2. Emit automatic owned-children registration sentinel
        AppendIndent(sb, indent);
        sb.AppendLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        AppendIndent(sb, indent);
        sb.Append("private static readonly bool __desuwaGeneratedChildren = global::Desuwa.Framework.Plugins.GeneratedModelSchemas.RegisterChildren<")
          .Append(info.ClassNameWithTypeParams)
          .AppendLine(">(");
        for (int i = 0; i < group.Children.Count; i++) {
            var child = group.Children[i];
            AppendIndent(sb, indent + 1);
            var method = child.Kind switch {
                ChildKind.Fixed => "Owned",
                ChildKind.Slot => "OwnedSlot",
                _ => "OwnedCollection"
            };
            sb.Append("global::Desuwa.Framework.Plugins.GeneratedModelSchemas.")
              .Append(method)
              .Append('<').Append(info.ClassNameWithTypeParams).Append(", ").Append(child.ChildTypeFull).Append(">(")
              .Append(SymbolDisplay.FormatLiteral(child.Key, quote: true))
              .Append(", static m => m.").Append(child.Name).Append(')');
            if (i < group.Children.Count - 1) sb.Append(',');
            sb.AppendLine();
        }
        AppendIndent(sb, indent);
        sb.AppendLine(");");

        while (indent > 0) {
            indent--;
            AppendIndent(sb, indent);
            sb.AppendLine("}");
        }

        spc.AddSource($"{info.HintName}.OwnedChildren.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    static string ReadKey(AttributeData attr, string propName) {
        string key = ToCamelCase(propName);
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is string ctorId && !string.IsNullOrWhiteSpace(ctorId))
            key = ctorId;
        foreach (var pair in attr.NamedArguments) {
            if (pair.Key == "Id" && pair.Value.Value is string namedId && !string.IsNullOrWhiteSpace(namedId))
                key = namedId;
        }
        return key;
    }

    static bool HasParameterlessCtor(INamedTypeSymbol type) =>
        type.InstanceConstructors.Any(static c =>
            c.Parameters.Length == 0 &&
            c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal);

    static bool IsPartialType(INamedTypeSymbol type) {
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

    static bool InheritsFrom(ITypeSymbol type, string metadataName) {
        for (ITypeSymbol? cur = type; cur != null; cur = cur.BaseType) {
            if (cur.ToDisplayString() == metadataName)
                return true;
        }
        return false;
    }

    static ImmutableArray<string> BuildTypeChain(INamedTypeSymbol type) {
        var stack = new Stack<string>();
        for (INamedTypeSymbol? cur = type; cur != null; cur = cur.ContainingType) {
            var keyword = cur.TypeKind == TypeKind.Struct ? "struct" : "class";
            var typeParams = cur.TypeParameters.Length == 0
                ? string.Empty
                : "<" + string.Join(", ", cur.TypeParameters.Select(static tp => tp.Name)) + ">";
            stack.Push($"partial {keyword} {cur.Name}{typeParams}");
        }
        return [.. stack];
    }

    static string AccessibilityToString(Accessibility accessibility) => accessibility switch {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        Accessibility.Protected => "protected",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        Accessibility.Private => "private",
        _ => "internal"
    };

    static string ToCamelCase(string name) {
        if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0]))
            return name;
        if (name.Length == 1)
            return char.ToLowerInvariant(name[0]).ToString();
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    static string SanitizeHintName(string name) =>
        name.Replace('<', '_').Replace('>', '_').Replace(',', '_').Replace(' ', '_').Replace(':', '_');

    static void AppendIndent(StringBuilder sb, int level) {
        for (int i = 0; i < level; i++)
            sb.Append("    ");
    }

    sealed class ChildGroup(TypeModelInfo typeInfo) {
        public TypeModelInfo TypeInfo { get; } = typeInfo;
        public List<ChildInfo> Children { get; } = [];
    }

    sealed record TypeModelInfo(string? Namespace, string HintName, string ClassName, string ClassNameWithTypeParams, ImmutableArray<string> TypeChain);
    sealed record DiagnosticSpec(DiagnosticDescriptor Descriptor, Location Location, object[] MessageArgs);

    sealed record ChildInfo(
        string TypeKey,
        TypeModelInfo TypeInfo,
        string Name,
        string Key,
        ChildKind Kind,
        bool IsPartial,
        string Accessibility,
        string PropertyTypeFull,
        string ChildTypeFull,
        string BackingFieldName,
        Location Location,
        List<DiagnosticSpec> Diagnostics);
}
