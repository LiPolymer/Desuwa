using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Desuwa.SourceGenerators;

[Generator(LanguageNames.CSharp)]
public sealed class ModelPropertyGenerator : IIncrementalGenerator {
    const string AttributeMetadataName = "Desuwa.Framework.Plugins.ModelPropertyAttribute";
    const string ModelNodeMetadataName = "Desuwa.Framework.Plugins.ModelNode";
    const string ObservablePropertyMetadataName = "CommunityToolkit.Mvvm.ComponentModel.ObservablePropertyAttribute";
    const string NotifyPropertyChangedForMetadataName = "CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedForAttribute";
    static readonly SymbolDisplayFormat FullTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    static readonly DiagnosticDescriptor MustBePartialProperty = new(
        "DSW001",
        "ModelProperty must be a non-static partial property with get and set accessors",
        "Property '{0}' marked with [ModelProperty] must be a non-static partial property declaring both get and set accessors",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor ContainingTypeMustBePartialModelNode = new(
        "DSW002",
        "Containing type must be a partial class inheriting from ModelNode",
        "Type '{0}' containing [ModelProperty] members must be a partial class inheriting from Desuwa.Framework.Plugins.ModelNode",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor ConflictsWithObservableProperty = new(
        "DSW003",
        "ModelProperty cannot be combined with ObservableProperty",
        "Property '{0}' cannot carry both [ModelProperty] and [ObservableProperty]; [ModelProperty] generates the partial property implementation",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor DuplicatePersistedId = new(
        "DSW004",
        "Duplicate persisted ModelProperty ID",
        "Persisted [ModelProperty] ID '{0}' on '{1}' conflicts with another property in the same type or a base class",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor UnresolvedPredicateMember = new(
        "DSW005",
        "Unresolved ModelProperty predicate member",
        "Predicate '{0}' on [ModelProperty] '{1}' does not match an accessible bool property, field, or method on '{2}'",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor UnsupportedPropertyType = new(
        "DSW006",
        "Unsupported ModelProperty type without explicit Type",
        "Property '{0}' of type '{1}' cannot infer a built-in Properties.* descriptor; specify Type = nameof(...) explicitly",
        "Desuwa.SourceGenerators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var candidates = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeMetadataName,
            predicate: static (node, _) => node is PropertyDeclarationSyntax,
            transform: static (ctx, _) => ExtractProperty(ctx))
            .Where(static info => info != null)
            .Select(static (info, _) => info!);

        var grouped = candidates.Collect().Select(static (items, _) => {
            var map = new Dictionary<string, ModelGroup>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var item in items) {
                if (!map.TryGetValue(item.TypeKey, out var group)) {
                    group = new ModelGroup(item.TypeInfo);
                    map[item.TypeKey] = group;
                    order.Add(item.TypeKey);
                }
                group.Add(item);
            }
            var result = ImmutableArray.CreateBuilder<ModelGroup>(order.Count);
            foreach (var key in order)
                result.Add(map[key]);
            return result.MoveToImmutable();
        });

        context.RegisterSourceOutput(grouped, static (spc, groups) => {
            foreach (var group in groups)
                EmitGroup(spc, group);
        });
    }

    static PropertyInfo? ExtractProperty(GeneratorAttributeSyntaxContext ctx) {
        if (ctx.TargetSymbol is not IPropertySymbol prop ||
            ctx.TargetNode is not PropertyDeclarationSyntax syntax ||
            ctx.Attributes.Length == 0)
            return null;

        var containing = prop.ContainingType;
        if (containing == null)
            return null;

        var diagnostics = new List<DiagnosticSpec>();
        var location = prop.Locations.FirstOrDefault() ?? Location.None;

        bool isPartial = syntax.Modifiers.Any(SyntaxKind.PartialKeyword);
        bool hasGet = prop.GetMethod != null;
        bool hasSet = prop.SetMethod != null;
        if (prop.IsStatic || !isPartial || !hasGet || !hasSet)
            diagnostics.Add(new(MustBePartialProperty, location, [prop.Name]));

        if (!IsPartialType(containing) || !InheritsFromModelNode(containing))
            diagnostics.Add(new(ContainingTypeMustBePartialModelNode, containing.Locations.FirstOrDefault() ?? location, [containing.Name]));

        bool hasObservable = prop.GetAttributes().Any(static a =>
            a.AttributeClass?.ToDisplayString() == ObservablePropertyMetadataName);
        if (hasObservable)
            diagnostics.Add(new(ConflictsWithObservableProperty, location, [prop.Name]));

        var attr = ctx.Attributes[0];
        var (id, label, kind) = ReadConstructorArgs(attr, prop.Name);
        var named = ReadNamedArgs(attr);

        if (named.Id != null) id = named.Id;
        if (named.Label != null) label = named.Label;
        if (named.Kind.HasValue) kind = named.Kind.Value;

        var fullType = prop.Type.ToDisplayString(FullTypeFormat);
        var (isNullable, underlying) = UnwrapNullable(prop.Type);
        string propertyTypeExpr;
        if (named.TypeExpr != null) {
            propertyTypeExpr = ApplyTypeDerivations(named.TypeExpr, named, underlying);
        } else {
            var innerExpr = InferInnerPropertyTypeExpr(kind, underlying);
            if (innerExpr == null) {
                diagnostics.Add(new(UnsupportedPropertyType, location, [prop.Name, prop.Type.ToDisplayString()]));
                innerExpr = "global::Desuwa.Framework.Plugins.Properties.Text";
            }
            innerExpr = ApplyTypeDerivations(innerExpr, named, underlying);
            propertyTypeExpr = WrapOptional(innerExpr, underlying, isNullable, named);
        }

        string? initializerExpr = null;
        bool hasInitializer = syntax.Initializer != null;
        if (syntax.Initializer != null)
            initializerExpr = NormalizeInitializer(syntax.Initializer.Value, fullType);

        var defaultExpr = initializerExpr
            ?? (named.HasDefault ? FormatConstant(named.DefaultValue, prop.Type) : DefaultLiteralFor(prop.Type, isNullable));

        var visibleExpr = ResolvePredicate(containing, named.Visible, prop.Name, location, diagnostics);
        var activeExpr = ResolvePredicate(containing, named.Active, prop.Name, location, diagnostics);
        var persistExpr = ResolvePredicate(containing, named.Persist, prop.Name, location, diagnostics);
        var whenExpr = ResolvePredicate(containing, named.When, prop.Name, location, diagnostics);
        var useSlotUnitsExpr = named.UseSlotUnitsWhen != null
            ? ResolvePredicate(containing, named.UseSlotUnitsWhen, prop.Name, location, diagnostics)
            : (named.UseSlotUnits ? "static _ => true" : null);

        var notifyAlso = CollectNotifyAlso(prop, named);

        // Check if this persisted ID shadows an inherited [ModelProperty] persisted ID in a base class.
        if (!named.Transient && HasInheritedPersistedId(containing, id))
            diagnostics.Add(new(DuplicatePersistedId, location, [id, containing.Name]));

        var usings = CollectUsings(syntax);
        var typeChain = BuildTypeChain(containing);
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
            ClassFullName: typeKey,
            TypeChain: typeChain);

        var propAccessibility = AccessibilityToString(prop.DeclaredAccessibility);
        var setterAccessibility = prop.SetMethod != null && prop.SetMethod.DeclaredAccessibility != prop.DeclaredAccessibility
            ? AccessibilityToString(prop.SetMethod.DeclaredAccessibility) + " "
            : string.Empty;

        return new PropertyInfo(
            TypeKey: typeKey,
            TypeInfo: typeInfo,
            Usings: usings,
            Name: prop.Name,
            FieldMemberName: prop.Name + "Field",
            BackingFieldName: "__" + ToCamelCase(prop.Name),
            PropertyTypeFull: fullType,
            Accessibility: propAccessibility,
            SetterAccessibilityPrefix: setterAccessibility,
            HasInitializer: hasInitializer,
            DefaultExpr: defaultExpr,
            Id: id,
            Label: label,
            PropertyTypeExpr: propertyTypeExpr,
            SlotExpr: named.SlotExpr,
            Drivable: named.Drivable,
            Transient: named.Transient,
            ShowInInspector: named.ShowInInspector,
            Advanced: named.Advanced,
            Exposable: named.Exposable,
            VisibleExpr: visibleExpr,
            ActiveExpr: activeExpr,
            PersistExpr: persistExpr,
            WhenExpr: whenExpr,
            UseSlotUnitsExpr: useSlotUnitsExpr,
            NotifyAlso: notifyAlso,
            Location: location,
            Diagnostics: diagnostics);
    }

    static void EmitGroup(SourceProductionContext spc, ModelGroup group) {
        bool hasError = false;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in group.Properties) {
            if (!prop.Transient && !seenIds.Add(prop.Id)) {
                hasError = true;
                spc.ReportDiagnostic(Diagnostic.Create(DuplicatePersistedId, prop.Location, prop.Id, group.TypeInfo.ClassName));
            }
            foreach (var diag in prop.Diagnostics) {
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

        var seenUsings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in group.Properties) {
            foreach (var u in prop.Usings) {
                if (seenUsings.Add(u))
                    sb.AppendLine(u);
            }
        }
        if (seenUsings.Count > 0)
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

        // 1. Emit static ModelField<T> descriptors
        foreach (var prop in group.Properties) {
            AppendIndent(sb, indent);
            sb.Append(prop.Accessibility)
              .Append(" static readonly global::Desuwa.Framework.Plugins.ModelField<")
              .Append(prop.PropertyTypeFull)
              .Append("> ")
              .Append(prop.FieldMemberName)
              .Append(" = global::Desuwa.Framework.Plugins.ModelField.Bind<")
              .Append(info.ClassNameWithTypeParams)
              .Append(", ")
              .Append(prop.PropertyTypeFull)
              .AppendLine(">(");

            AppendIndent(sb, indent + 1);
            sb.Append(FormatString(prop.Id)).AppendLine(",");
            AppendIndent(sb, indent + 1);
            sb.Append(FormatString(prop.Label)).AppendLine(",");
            AppendIndent(sb, indent + 1);
            sb.Append(prop.PropertyTypeExpr).AppendLine(",");
            AppendIndent(sb, indent + 1);
            sb.Append(prop.DefaultExpr).AppendLine(",");
            AppendIndent(sb, indent + 1);
            sb.Append("static m => m.").Append(prop.Name).AppendLine(",");
            AppendIndent(sb, indent + 1);
            sb.Append("static (m, v) => m.").Append(prop.Name).Append(" = v");

            if (prop.Drivable) sb.Append(", drivable: true");
            if (prop.Transient) sb.Append(", transient: true");
            if (!prop.ShowInInspector) sb.Append(", showInInspector: false");
            if (!prop.Exposable) sb.Append(", exposable: false");
            if (prop.VisibleExpr != null) sb.Append(", visible: ").Append(prop.VisibleExpr);
            if (prop.ActiveExpr != null) sb.Append(", active: ").Append(prop.ActiveExpr);
            if (prop.PersistExpr != null) sb.Append(", persist: ").Append(prop.PersistExpr);
            if (prop.WhenExpr != null) sb.Append(", when: ").Append(prop.WhenExpr);
            if (prop.UseSlotUnitsExpr != null) sb.Append(", useSlotUnits: ").Append(prop.UseSlotUnitsExpr);
            if (prop.SlotExpr != null) sb.Append(", slot: ").Append(prop.SlotExpr);

            sb.AppendLine(prop.Advanced ? ").Advanced();" : ");");
        }

        sb.AppendLine();

        // 2. Emit automatic schema registration sentinel (never collides with user static ctors)
        AppendIndent(sb, indent);
        sb.AppendLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        AppendIndent(sb, indent);
        sb.Append("private static readonly bool __desuwaGeneratedSchema = global::Desuwa.Framework.Plugins.GeneratedModelSchemas.Register<")
          .Append(info.ClassNameWithTypeParams)
          .Append(">(");
        for (int i = 0; i < group.Properties.Count; i++) {
            if (i > 0) sb.Append(", ");
            sb.Append(group.Properties[i].FieldMemberName);
        }
        sb.AppendLine(");");
        sb.AppendLine();

        // 3. Emit C# 14 partial property implementations and partial hooks
        for (int i = 0; i < group.Properties.Count; i++) {
            var prop = group.Properties[i];
            if (i > 0) sb.AppendLine();

            if (!prop.HasInitializer) {
                AppendIndent(sb, indent);
                sb.Append("private ")
                  .Append(prop.PropertyTypeFull)
                  .Append(' ')
                  .Append(prop.BackingFieldName)
                  .Append(" = ")
                  .Append(prop.DefaultExpr)
                  .AppendLine(";");
            }

            var storage = prop.HasInitializer ? "field" : prop.BackingFieldName;

            AppendIndent(sb, indent);
            sb.Append(prop.Accessibility)
              .Append(" partial ")
              .Append(prop.PropertyTypeFull)
              .Append(' ')
              .Append(prop.Name)
              .AppendLine(" {");

            AppendIndent(sb, indent + 1);
            sb.Append("get => ").Append(storage).AppendLine(";");
            AppendIndent(sb, indent + 1);
            sb.Append(prop.SetterAccessibilityPrefix).AppendLine("set {");
            AppendIndent(sb, indent + 2);
            sb.Append("var __old = ").Append(storage).AppendLine(";");
            AppendIndent(sb, indent + 2);
            sb.Append("On").Append(prop.Name).AppendLine("Changing(value);");
            AppendIndent(sb, indent + 2);
            sb.Append("On").Append(prop.Name).AppendLine("Changing(__old, value);");
            AppendIndent(sb, indent + 2);
            sb.Append("if (SetProperty(ref ").Append(storage).Append(", value, nameof(").Append(prop.Name).AppendLine("))) {");
            foreach (var also in prop.NotifyAlso) {
                AppendIndent(sb, indent + 3);
                sb.Append("OnPropertyChanged(").Append(FormatString(also)).AppendLine(");");
            }
            AppendIndent(sb, indent + 3);
            sb.Append("On").Append(prop.Name).AppendLine("Changed(value);");
            AppendIndent(sb, indent + 3);
            sb.Append("On").Append(prop.Name).AppendLine("Changed(__old, value);");
            AppendIndent(sb, indent + 2);
            sb.AppendLine("}");
            AppendIndent(sb, indent + 1);
            sb.AppendLine("}");
            AppendIndent(sb, indent);
            sb.AppendLine("}");

            AppendIndent(sb, indent);
            sb.Append("partial void On").Append(prop.Name).Append("Changing(").Append(prop.PropertyTypeFull).AppendLine(" value);");
            AppendIndent(sb, indent);
            sb.Append("partial void On").Append(prop.Name).Append("Changing(").Append(prop.PropertyTypeFull).Append(" oldValue, ").Append(prop.PropertyTypeFull).AppendLine(" newValue);");
            AppendIndent(sb, indent);
            sb.Append("partial void On").Append(prop.Name).Append("Changed(").Append(prop.PropertyTypeFull).AppendLine(" value);");
            AppendIndent(sb, indent);
            sb.Append("partial void On").Append(prop.Name).Append("Changed(").Append(prop.PropertyTypeFull).Append(" oldValue, ").Append(prop.PropertyTypeFull).AppendLine(" newValue);");
        }

        while (indent > 0) {
            indent--;
            AppendIndent(sb, indent);
            sb.AppendLine("}");
        }

        spc.AddSource($"{info.HintName}.ModelProperties.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    static (string Id, string Label, int Kind) ReadConstructorArgs(AttributeData attr, string propName) {
        string id = ToCamelCase(propName);
        string label = propName;
        int kind = 0; // PropertyKind.Auto

        var args = attr.ConstructorArguments;
        if (args.Length == 3 && args[0].Type?.SpecialType == SpecialType.System_String) {
            if (args[0].Value is string sId) id = sId;
            if (args[1].Value is string sLabel) label = sLabel;
            if (args[2].Value is int k) kind = k;
        } else if (args.Length == 2 && args[0].Type?.SpecialType == SpecialType.System_String) {
            if (args[0].Value is string sLabel) label = sLabel;
            if (args[1].Value is int k) kind = k;
        } else if (args.Length == 1 && args[0].Value is int k) {
            kind = k;
        }

        return (id, label, kind);
    }

    static NamedArgs ReadNamedArgs(AttributeData attr) {
        var result = new NamedArgs();
        foreach (var pair in attr.NamedArguments) {
            var val = pair.Value;
            switch (pair.Key) {
                case "Id": result.Id = val.Value as string; break;
                case "Label": result.Label = val.Value as string; break;
                case "Kind": if (val.Value is int k) result.Kind = k; break;
                case "Default": result.HasDefault = true; result.DefaultValue = val; break;
                case "EnabledDefault": result.HasEnabledDefault = true; result.EnabledDefaultValue = val; break;
                case "Type": result.TypeExpr = val.Value as string; break;
                case "Slot": result.SlotExpr = val.Value as string; break;
                case "Drivable": if (val.Value is bool drivable) result.Drivable = drivable; break;
                case "Transient": if (val.Value is bool transient) result.Transient = transient; break;
                case "ShowInInspector": if (val.Value is bool show) result.ShowInInspector = show; break;
                case "Advanced": if (val.Value is bool advanced) result.Advanced = advanced; break;
                case "Exposable": if (val.Value is bool exposable) result.Exposable = exposable; break;
                case "UseSlotUnits": if (val.Value is bool useSlotUnits) result.UseSlotUnits = useSlotUnits; break;
                case "UseSlotUnitsWhen": result.UseSlotUnitsWhen = val.Value as string; break;
                case "Min": if (val.Value is double min && !double.IsNaN(min)) result.Min = min; break;
                case "Max": if (val.Value is double max && !double.IsNaN(max)) result.Max = max; break;
                case "Clamp": if (val.Value is bool clamp) result.Clamp = clamp; break;
                case "Step": if (val.Value is double step && !double.IsNaN(step)) result.Step = step; break;
                case "LargeStep": if (val.Value is double largeStep && !double.IsNaN(largeStep)) result.LargeStep = largeStep; break;
                case "DragStep": if (val.Value is double dragStep && !double.IsNaN(dragStep)) result.DragStep = dragStep; break;
                case "DisplayScale": if (val.Value is double scale && !double.IsNaN(scale)) result.DisplayScale = scale; break;
                case "MinAmount": if (val.Value is double minAmt && !double.IsNaN(minAmt)) result.MinAmount = minAmt; break;
                case "MaxAmount": if (val.Value is double maxAmt && !double.IsNaN(maxAmt)) result.MaxAmount = maxAmt; break;
                case "DefaultAmount": if (val.Value is double defAmt && !double.IsNaN(defAmt)) result.DefaultAmount = defAmt; break;
                case "Unit": result.Unit = val.Value as string; break;
                case "Format": result.Format = val.Value as string; break;
                case "RatioLock": if (val.Value is bool ratioLock) result.RatioLock = ratioLock; break;
                case "Multiline": if (val.Value is bool multiline) result.Multiline = multiline; break;
                case "Monospace": if (val.Value is bool monospace) result.Monospace = monospace; break;
                case "NonEmpty": if (val.Value is bool nonEmpty) result.NonEmpty = nonEmpty; break;
                case "Placeholder": result.Placeholder = val.Value as string; break;
                case "Visible": result.Visible = val.Value as string; break;
                case "Active": result.Active = val.Value as string; break;
                case "Persist": result.Persist = val.Value as string; break;
                case "When": result.When = val.Value as string; break;
                case "NotifyAlso":
                    if (val.Kind == TypedConstantKind.Array) {
                        foreach (var item in val.Values) {
                            if (item.Value is string s && !string.IsNullOrWhiteSpace(s))
                                result.NotifyAlso.Add(s);
                        }
                    }
                    break;
            }
        }
        return result;
    }

    static (bool IsNullable, ITypeSymbol Underlying) UnwrapNullable(ITypeSymbol type) {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } named)
            return (true, named.TypeArguments[0]);
        if (!type.IsValueType && type.NullableAnnotation == NullableAnnotation.Annotated)
            return (true, type.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
        return (false, type);
    }

    static string? InferInnerPropertyTypeExpr(int kind, ITypeSymbol underlying) {
        const string P = "global::Desuwa.Framework.Plugins.Properties";
        return kind switch {
            1 => $"{P}.Number",
            2 => $"{P}.Integer",
            3 => $"{P}.Ratio",
            4 => $"{P}.Length",
            5 => $"{P}.Angle",
            6 => $"{P}.Duration",
            7 => $"{P}.Boolean",
            8 => $"{P}.Text",
            9 => $"{P}.Color",
            10 => $"{P}.Vector2",
            11 => $"{P}.RelativePoint",
            12 => $"{P}.Point",
            13 => $"{P}.Enum<{underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}>()",
            _ => InferAutoTypeExpr(underlying)
        };
    }

    static string WrapOptional(string inner, ITypeSymbol underlying, bool isNullable, NamedArgs named) {
        const string P = "global::Desuwa.Framework.Plugins.Properties";
        if (!isNullable)
            return inner;
        var enabledArg = named.HasEnabledDefault
            ? ", " + FormatConstant(named.EnabledDefaultValue, underlying)
            : string.Empty;
        return underlying.IsValueType
            ? $"{P}.OptionalStruct({inner}{enabledArg})"
            : $"{P}.Optional({inner}{enabledArg})";
    }

    static string? InferAutoTypeExpr(ITypeSymbol type) {
        const string P = "global::Desuwa.Framework.Plugins.Properties";
        return type.SpecialType switch {
            SpecialType.System_Double => $"{P}.Number",
            SpecialType.System_Int32 => $"{P}.Integer",
            SpecialType.System_Boolean => $"{P}.Boolean",
            SpecialType.System_String => $"{P}.Text",
            _ when type.TypeKind == TypeKind.Enum => $"{P}.Enum<{type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}>()",
            _ => type.ToDisplayString() switch {
                "Avalonia.Media.Color" => $"{P}.Color",
                "Avalonia.Vector" => $"{P}.Vector2",
                "Avalonia.Point" => $"{P}.Point",
                _ => null
            }
        };
    }

    static string ApplyTypeDerivations(string baseExpr, NamedArgs named, ITypeSymbol underlying) {
        var sb = new StringBuilder(baseExpr);
        bool isInt = underlying.SpecialType == SpecialType.System_Int32;

        if (named.Min.HasValue || named.Max.HasValue) {
            sb.Append(".WithRange(");
            if (isInt) {
                int min = named.Min.HasValue ? (int)Math.Round(named.Min.Value) : -100_000;
                int max = named.Max.HasValue ? (int)Math.Round(named.Max.Value) : 100_000;
                sb.Append(min.ToString(CultureInfo.InvariantCulture))
                  .Append(", ")
                  .Append(max.ToString(CultureInfo.InvariantCulture));
            } else {
                sb.Append(named.Min.HasValue ? FormatDouble(named.Min.Value) : "-global::Desuwa.Framework.Driving.DriverMath.MaxAmount")
                  .Append(", ")
                  .Append(named.Max.HasValue ? FormatDouble(named.Max.Value) : "global::Desuwa.Framework.Driving.DriverMath.MaxAmount");
            }
            if (named.Clamp.HasValue)
                sb.Append(", clamp: ").Append(named.Clamp.Value ? "true" : "false");
            sb.Append(')');
        } else if (named.Clamp.HasValue && !isInt) {
            sb.Append(".WithClamp(").Append(named.Clamp.Value ? "true" : "false").Append(')');
        }

        if (named.Step.HasValue || named.LargeStep.HasValue || named.DragStep.HasValue) {
            sb.Append(".WithStep(");
            if (isInt) {
                int step = named.Step.HasValue ? (int)Math.Round(named.Step.Value) : 1;
                sb.Append(step.ToString(CultureInfo.InvariantCulture));
                if (named.LargeStep.HasValue)
                    sb.Append(", largeStep: ").Append(((int)Math.Round(named.LargeStep.Value)).ToString(CultureInfo.InvariantCulture));
                if (named.DragStep.HasValue)
                    sb.Append(", dragStep: ").Append(FormatDouble(named.DragStep.Value));
            } else {
                sb.Append(FormatDouble(named.Step ?? 0.1));
                if (named.LargeStep.HasValue)
                    sb.Append(", largeStep: ").Append(FormatDouble(named.LargeStep.Value));
                if (named.DragStep.HasValue)
                    sb.Append(", dragStep: ").Append(FormatDouble(named.DragStep.Value));
            }
            sb.Append(')');
        }

        if (named.MinAmount.HasValue || named.MaxAmount.HasValue || named.DefaultAmount.HasValue) {
            sb.Append(".WithDriverAmount(");
            bool first = true;
            if (named.MinAmount.HasValue) {
                sb.Append("minAmount: ").Append(FormatDouble(named.MinAmount.Value));
                first = false;
            }
            if (named.MaxAmount.HasValue) {
                if (!first) sb.Append(", ");
                sb.Append("maxAmount: ").Append(FormatDouble(named.MaxAmount.Value));
                first = false;
            }
            if (named.DefaultAmount.HasValue) {
                if (!first) sb.Append(", ");
                sb.Append("defaultAmount: ").Append(FormatDouble(named.DefaultAmount.Value));
            }
            sb.Append(')');
        }

        if (named.DisplayScale.HasValue)
            sb.Append(".WithDisplayScale(").Append(FormatDouble(named.DisplayScale.Value)).Append(')');
        if (named.Unit != null)
            sb.Append(".WithUnit(").Append(FormatString(named.Unit)).Append(')');
        if (named.Format != null)
            sb.Append(".WithFormat(").Append(FormatString(named.Format)).Append(')');
        if (named.RatioLock)
            sb.Append(".WithRatioLock(true)");
        if (named.Multiline)
            sb.Append(".WithMultiline()");
        if (named.Monospace)
            sb.Append(".WithMonospace()");
        if (named.NonEmpty)
            sb.Append(".NonEmpty()");
        if (named.Placeholder != null)
            sb.Append(".WithPlaceholder(").Append(FormatString(named.Placeholder)).Append(')');

        return sb.ToString();
    }

    static string? ResolvePredicate(
        INamedTypeSymbol containing,
        string? memberName,
        string propName,
        Location location,
        List<DiagnosticSpec> diagnostics) {
        if (string.IsNullOrWhiteSpace(memberName))
            return null;

        if (memberName!.Contains("=>"))
            return memberName;

        for (INamedTypeSymbol? cur = containing; cur != null; cur = cur.BaseType) {
            foreach (var member in cur.GetMembers(memberName)) {
                switch (member) {
                    case IPropertySymbol p when !p.IsStatic && p.Type.SpecialType == SpecialType.System_Boolean:
                        return $"static m => m.{memberName}";
                    case IFieldSymbol f when !f.IsStatic && f.Type.SpecialType == SpecialType.System_Boolean:
                        return $"static m => m.{memberName}";
                    case IMethodSymbol method when !method.IsStatic && method.Parameters.Length == 0 && method.ReturnType.SpecialType == SpecialType.System_Boolean:
                        return $"static m => m.{memberName}()";
                    case IMethodSymbol method when method.IsStatic && method.Parameters.Length == 1 && method.ReturnType.SpecialType == SpecialType.System_Boolean:
                        return memberName;
                }
            }
        }
        diagnostics.Add(new(UnresolvedPredicateMember, location, [memberName, propName, containing.Name]));
        return null;
    }

    static ImmutableArray<string> CollectNotifyAlso(IPropertySymbol prop, NamedArgs named) {
        var result = ImmutableArray.CreateBuilder<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in named.NotifyAlso) {
            if (seen.Add(s))
                result.Add(s);
        }
        foreach (var attr in prop.GetAttributes()) {
            if (attr.AttributeClass?.ToDisplayString() != NotifyPropertyChangedForMetadataName)
                continue;
            foreach (var arg in attr.ConstructorArguments) {
                if (arg.Value is string s && !string.IsNullOrWhiteSpace(s) && seen.Add(s)) {
                    result.Add(s);
                } else if (arg.Kind == TypedConstantKind.Array) {
                    foreach (var item in arg.Values) {
                        if (item.Value is string s2 && !string.IsNullOrWhiteSpace(s2) && seen.Add(s2))
                            result.Add(s2);
                    }
                }
            }
        }
        return result.ToImmutable();
    }

    static bool HasInheritedPersistedId(INamedTypeSymbol containing, string id) {
        for (INamedTypeSymbol? cur = containing.BaseType; cur != null; cur = cur.BaseType) {
            foreach (var member in cur.GetMembers()) {
                if (member is not IPropertySymbol baseProp)
                    continue;
                foreach (var attr in baseProp.GetAttributes()) {
                    if (attr.AttributeClass?.ToDisplayString() != AttributeMetadataName)
                        continue;
                    var (baseId, _, _) = ReadConstructorArgs(attr, baseProp.Name);
                    var baseNamed = ReadNamedArgs(attr);
                    if (baseNamed.Id != null) baseId = baseNamed.Id;
                    if (!baseNamed.Transient && string.Equals(baseId, id, StringComparison.Ordinal))
                        return true;
                }
            }
        }
        return false;
    }

    static string NormalizeInitializer(ExpressionSyntax expr, string fullType) {
        if (expr is ImplicitObjectCreationExpressionSyntax implicitNew)
            return $"new {fullType}{implicitNew.ArgumentList}{implicitNew.Initializer}";
        return expr.ToString();
    }

    static string DefaultLiteralFor(ITypeSymbol type, bool isNullable) {
        if (isNullable) return "null";
        if (type.SpecialType == SpecialType.System_String) return "string.Empty";
        return "default!";
    }

    static string FormatConstant(TypedConstant constant, ITypeSymbol targetType) {
        if (constant.IsNull) return "null";
        if (constant.Kind == TypedConstantKind.Enum) {
            var enumType = constant.Type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return $"({enumType}){constant.Value}";
        }
        if (constant.Value is string s) return FormatString(s);
        if (constant.Value is bool b) return b ? "true" : "false";
        if (constant.Value is double d) return FormatDouble(d);
        if (constant.Value is float f) return f.ToString("R", CultureInfo.InvariantCulture) + "f";
        if (constant.Value is int i) {
            if (targetType.SpecialType == SpecialType.System_Double)
                return FormatDouble(i);
            return i.ToString(CultureInfo.InvariantCulture);
        }
        return constant.ToCSharpString();
    }

    static string FormatDouble(double value) {
        if (double.IsPositiveInfinity(value)) return "double.PositiveInfinity";
        if (double.IsNegativeInfinity(value)) return "double.NegativeInfinity";
        if (double.IsNaN(value)) return "double.NaN";
        var s = value.ToString("R", CultureInfo.InvariantCulture);
        return s.Contains('.') || s.Contains('E') || s.Contains('e') ? s : s + ".0";
    }

    static string FormatString(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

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

    static bool InheritsFromModelNode(INamedTypeSymbol type) {
        for (INamedTypeSymbol? cur = type.BaseType; cur != null; cur = cur.BaseType) {
            if (cur.ToDisplayString() == ModelNodeMetadataName)
                return true;
        }
        return false;
    }

    static ImmutableArray<string> CollectUsings(SyntaxNode node) {
        var root = node.SyntaxTree.GetRoot();
        var result = ImmutableArray.CreateBuilder<string>();
        if (root is CompilationUnitSyntax cu) {
            foreach (var u in cu.Usings)
                result.Add(u.ToString().Trim());
        }
        foreach (var ancestor in node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse()) {
            foreach (var u in ancestor.Usings)
                result.Add(u.ToString().Trim());
        }
        return result.ToImmutable();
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

    sealed class ModelGroup(TypeModelInfo typeInfo) {
        public TypeModelInfo TypeInfo { get; } = typeInfo;
        public List<PropertyInfo> Properties { get; } = [];
        public void Add(PropertyInfo prop) => Properties.Add(prop);
    }

    sealed record TypeModelInfo(
        string? Namespace,
        string HintName,
        string ClassName,
        string ClassNameWithTypeParams,
        string ClassFullName,
        ImmutableArray<string> TypeChain);

    sealed record DiagnosticSpec(DiagnosticDescriptor Descriptor, Location Location, object[] MessageArgs);

    sealed class NamedArgs {
        public string? Id;
        public string? Label;
        public int? Kind;
        public bool HasDefault;
        public TypedConstant DefaultValue;
        public bool HasEnabledDefault;
        public TypedConstant EnabledDefaultValue;
        public string? TypeExpr;
        public string? SlotExpr;
        public bool Drivable;
        public bool Transient;
        public bool ShowInInspector = true;
        public bool Advanced;
        public bool Exposable = true;
        public bool UseSlotUnits;
        public string? UseSlotUnitsWhen;
        public double? Min;
        public double? Max;
        public bool? Clamp;
        public double? Step;
        public double? LargeStep;
        public double? DragStep;
        public double? DisplayScale;
        public double? MinAmount;
        public double? MaxAmount;
        public double? DefaultAmount;
        public string? Unit;
        public string? Format;
        public bool RatioLock;
        public bool Multiline;
        public bool Monospace;
        public bool NonEmpty;
        public string? Placeholder;
        public string? Visible;
        public string? Active;
        public string? Persist;
        public string? When;
        public List<string> NotifyAlso = [];
    }

    sealed record PropertyInfo(
        string TypeKey,
        TypeModelInfo TypeInfo,
        ImmutableArray<string> Usings,
        string Name,
        string FieldMemberName,
        string BackingFieldName,
        string PropertyTypeFull,
        string Accessibility,
        string SetterAccessibilityPrefix,
        bool HasInitializer,
        string DefaultExpr,
        string Id,
        string Label,
        string PropertyTypeExpr,
        string? SlotExpr,
        bool Drivable,
        bool Transient,
        bool ShowInInspector,
        bool Advanced,
        bool Exposable,
        string? VisibleExpr,
        string? ActiveExpr,
        string? PersistExpr,
        string? WhenExpr,
        string? UseSlotUnitsExpr,
        ImmutableArray<string> NotifyAlso,
        Location Location,
        List<DiagnosticSpec> Diagnostics);
}
