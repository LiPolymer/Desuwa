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
            var map = new Dictionary<string, (TypeModelInfo TypeInfo, ImmutableArray<ChildInfo>.Builder Children)>(StringComparer.Ordinal);
            var order = new List<string>();
            void AddRange(ImmutableArray<ChildInfo> list) {
                foreach (var item in list) {
                    if (!map.TryGetValue(item.TypeKey, out var entry)) {
                        entry = (item.TypeInfo, ImmutableArray.CreateBuilder<ChildInfo>());
                        map[item.TypeKey] = entry;
                        order.Add(item.TypeKey);
                    }
                    entry.Children.Add(item);
                }
            }
            AddRange(pair.Left);
            AddRange(pair.Right);
            var result = ImmutableArray.CreateBuilder<ChildGroup>(order.Count);
            foreach (var key in order) {
                var entry = map[key];
                result.Add(new ChildGroup(entry.TypeInfo, EquatableArray.From(entry.Children.ToImmutable())));
            }
            return EquatableArray.From(result.MoveToImmutable());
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

        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticSpec>();
        var location = LocationInfo.From(prop.Locations.FirstOrDefault());

        if (!GeneratorHelpers.IsPartialType(containing) || !GeneratorHelpers.InheritsFrom(containing, ModelNodeMetadataName)) {
            var typeLocation = LocationInfo.From(containing.Locations.FirstOrDefault());
            if (!typeLocation.HasLocation)
                typeLocation = location;
            diagnostics.Add(new(ContainingTypeMustBePartialModelNode.Id, typeLocation, EquatableArray.Create(containing.Name)));
        }

        bool isPartial = syntax.Modifiers.Any(SyntaxKind.PartialKeyword);
        if (prop.IsStatic || prop.GetMethod == null)
            diagnostics.Add(new(InvalidOwnedProperty.Id, location, EquatableArray.Create(prop.Name, "property must be a non-static readable property")));
        if (isPartial && prop.SetMethod != null)
            diagnostics.Add(new(InvalidOwnedProperty.Id, location, EquatableArray.Create(prop.Name, "partial [Owned]/[OwnedCollection] properties must be getter-only")));

        ChildKind kind = ChildKind.Fixed;
        string childTypeFull = string.Empty;
        string propTypeFull = prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        if (isCollection) {
            if (prop.Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
                named.OriginalDefinition.MetadataName == "OwnedList`1" &&
                named.ContainingNamespace?.ToDisplayString() == PluginsNamespace &&
                GeneratorHelpers.InheritsFrom(named.TypeArguments[0], OwnedModelMetadataName)) {
                kind = ChildKind.List;
                childTypeFull = named.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            } else {
                diagnostics.Add(new(InvalidOwnedProperty.Id, location, EquatableArray.Create(prop.Name, "[OwnedCollection] requires an OwnedList<T> property where T : OwnedModel")));
            }
        } else {
            if (prop.Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
                named.OriginalDefinition.MetadataName == "OwnedSlot`1" &&
                named.ContainingNamespace?.ToDisplayString() == PluginsNamespace &&
                GeneratorHelpers.InheritsFrom(named.TypeArguments[0], OwnedModelMetadataName)) {
                kind = ChildKind.Slot;
                childTypeFull = named.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            } else if (GeneratorHelpers.InheritsFrom(prop.Type, OwnedModelMetadataName)) {
                kind = ChildKind.Fixed;
                childTypeFull = propTypeFull;
                if (isPartial && prop.Type is INamedTypeSymbol fixedType && !HasParameterlessCtor(fixedType))
                    diagnostics.Add(new(InvalidOwnedProperty.Id, location, EquatableArray.Create(prop.Name, $"partial [Owned] type '{fixedType.Name}' must have an accessible parameterless constructor")));
            } else {
                diagnostics.Add(new(InvalidOwnedProperty.Id, location, EquatableArray.Create(prop.Name, "[Owned] requires an OwnedModel or OwnedSlot<T> property")));
            }
        }

        string key = ReadKey(ctx.Attributes[0], prop.Name);
        if (HasInheritedChildKey(containing, key))
            diagnostics.Add(new(InvalidOwnedProperty.Id, location, EquatableArray.Create(prop.Name, $"duplicate owned child key '{key}' inherited from a base class")));

        var ns = containing.ContainingNamespace is { IsGlobalNamespace: false } nsSym
            ? nsSym.ToDisplayString()
            : null;
        var typeKey = containing.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var typeParams = containing.TypeParameters.Length == 0
            ? string.Empty
            : "<" + string.Join(", ", containing.TypeParameters.Select(static tp => tp.Name)) + ">";
        var typeInfo = new TypeModelInfo(
            Namespace: ns,
            HintName: GeneratorHelpers.SanitizeHintName(containing.ToDisplayString()),
            ClassName: containing.Name,
            ClassNameWithTypeParams: containing.Name + typeParams,
            TypeChain: GeneratorHelpers.BuildTypeChain(containing));

        return new ChildInfo(
            TypeKey: typeKey,
            TypeInfo: typeInfo,
            Name: prop.Name,
            Key: key,
            Kind: kind,
            IsPartial: isPartial,
            Accessibility: GeneratorHelpers.AccessibilityToString(prop.DeclaredAccessibility),
            PropertyTypeFull: propTypeFull,
            ChildTypeFull: childTypeFull,
            BackingFieldName: "__owned_" + GeneratorHelpers.ToCamelCase(prop.Name),
            Location: location,
            Diagnostics: EquatableArray.From(diagnostics.ToImmutable()));
    }

    static void EmitGroup(SourceProductionContext spc, ChildGroup group) {
        bool hasError = false;
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in group.Children) {
            if (!seenKeys.Add(child.Key)) {
                hasError = true;
                spc.ReportDiagnostic(Diagnostic.Create(InvalidOwnedProperty, child.Location.ToLocation(), child.Name, $"duplicate owned child key '{child.Key}'"));
            }
            foreach (var diag in child.Diagnostics) {
                hasError = true;
                spc.ReportDiagnostic(GeneratorHelpers.CreateDiagnostic(ResolveDescriptor(diag.Id), diag));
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
            GeneratorHelpers.AppendIndent(sb, indent);
            sb.Append(header).AppendLine(" {");
            indent++;
        }

        // 1. Emit partial getter implementations where requested
        foreach (var child in group.Children) {
            if (!child.IsPartial)
                continue;
            GeneratorHelpers.AppendIndent(sb, indent);
            sb.Append("private ").Append(child.PropertyTypeFull).Append("? ").Append(child.BackingFieldName).AppendLine(";");
            GeneratorHelpers.AppendIndent(sb, indent);
            sb.Append(child.Accessibility).Append(" partial ").Append(child.PropertyTypeFull).Append(' ').Append(child.Name).Append(" => ")
              .Append(child.BackingFieldName).Append(" ??= ");
            if (child.Kind == ChildKind.Fixed)
                sb.Append("AttachOwned(new ").Append(child.ChildTypeFull).AppendLine("());");
            else
                sb.Append("new ").Append(child.PropertyTypeFull).AppendLine("(this);");
            sb.AppendLine();
        }

        // 2. Emit automatic owned-children registration sentinel
        GeneratorHelpers.AppendIndent(sb, indent);
        sb.AppendLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        GeneratorHelpers.AppendIndent(sb, indent);
        sb.Append("private static readonly bool __desuwaGeneratedChildren = global::Desuwa.Framework.Plugins.GeneratedModelSchemas.RegisterChildren<")
          .Append(info.ClassNameWithTypeParams)
          .AppendLine(">(");
        for (int i = 0; i < group.Children.Length; i++) {
            var child = group.Children[i];
            GeneratorHelpers.AppendIndent(sb, indent + 1);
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
            if (i < group.Children.Length - 1) sb.Append(',');
            sb.AppendLine();
        }
        GeneratorHelpers.AppendIndent(sb, indent);
        sb.AppendLine(");");

        while (indent > 0) {
            indent--;
            GeneratorHelpers.AppendIndent(sb, indent);
            sb.AppendLine("}");
        }

        spc.AddSource($"{info.HintName}.OwnedChildren.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    static DiagnosticDescriptor ResolveDescriptor(string id) => id switch {
        "DSW007" => InvalidOwnedProperty,
        "DSW008" => ContainingTypeMustBePartialModelNode,
        _ => throw new InvalidOperationException($"Unknown diagnostic id '{id}'.")
    };

    static string ReadKey(AttributeData attr, string propName) {
        string key = GeneratorHelpers.ToCamelCase(propName);
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is string ctorId && !string.IsNullOrWhiteSpace(ctorId))
            key = ctorId;
        foreach (var pair in attr.NamedArguments) {
            if (pair.Key == "Id" && pair.Value.Value is string namedId && !string.IsNullOrWhiteSpace(namedId))
                key = namedId;
        }
        return key;
    }

    static bool HasInheritedChildKey(INamedTypeSymbol containing, string key) {
        for (INamedTypeSymbol? cur = containing.BaseType; cur != null; cur = cur.BaseType) {
            foreach (var member in cur.GetMembers()) {
                if (member is not IPropertySymbol baseProp)
                    continue;
                foreach (var attr in baseProp.GetAttributes()) {
                    var attrName = attr.AttributeClass?.ToDisplayString();
                    if (attrName != OwnedAttributeName && attrName != OwnedCollectionAttributeName)
                        continue;
                    if (string.Equals(ReadKey(attr, baseProp.Name), key, StringComparison.Ordinal))
                        return true;
                }
            }
        }
        return false;
    }

    static bool HasParameterlessCtor(INamedTypeSymbol type) =>
        type.InstanceConstructors.Any(static c =>
            c.Parameters.Length == 0 &&
            c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal);

    sealed record ChildGroup(TypeModelInfo TypeInfo, EquatableArray<ChildInfo> Children);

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
        LocationInfo Location,
        EquatableArray<DiagnosticSpec> Diagnostics);
}
