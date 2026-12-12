using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GobDotNet.SourceGenerators;

[Generator]
public sealed class GobStructGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor GOB001 = new(
        "GOB001", "Missing partial modifier",
        "[GobStruct] class '{0}' should be declared partial to enable source generator support; falling back to reflection",
        "GobDotNet", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor GOB002 = new(
        "GOB002", "Mixed GobField Order usage",
        "[GobStruct] class '{0}' has mixed [GobField(Order=N)] — all or none must specify Order",
        "GobDotNet", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor GOB003 = new(
        "GOB003", "Unsupported property type",
        "Property '{0}.{1}' has unsupported type '{2}' for gob encoding",
        "GobDotNet", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor GOB004 = new(
        "GOB004", "GobStruct on abstract type",
        "[GobStruct] cannot be applied to abstract class or interface '{0}'",
        "GobDotNet", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var provider = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "GobDotNet.GobStructAttribute",
                predicate: static (node, _) => node is TypeDeclarationSyntax,
                transform: static (ctx, ct) => Collect(ctx, ct))
            .Where(static info => info != null);

        context.RegisterSourceOutput(provider, static (spc, info) => Execute(spc, info!));
    }

    // ── Data model ────────────────────────────────────────────────────────────

    private sealed class ClassInfo
    {
        public INamedTypeSymbol Type = null!;
        public string GoTypeName = "";
        public string Namespace = "";
        // The type's declaration header, such as "partial record struct Pair<T>".
        public string Declaration = "";
        // The name the hint file is called by, such as "Pair_1" for Pair<T>.
        public string HintName = "";
        // The containing types' declaration headers, outer to inner.
        public List<string> ContainingDeclarations = new();
        public List<string> ContainingHintNames = new();
        public bool IsPartial;
        public bool IsAbstractOrInterface;
        public List<FieldInfo> Fields = new();
        public Location Location = Location.None;
        public List<(DiagnosticDescriptor, Location, object?[])> Diagnostics = new();
    }

    private sealed class FieldInfo
    {
        public string GoName = "";
        public string FieldTypeExpr = "";  // e.g. "global::GobDotNet.GobFieldType.Int"
    }

    // ── Collection phase ──────────────────────────────────────────────────────

    private static ClassInfo? Collect(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol typeSymbol)
            return null;

        // Collect containing type chain (outer → inner, stopping before the target)
        var containing = new List<INamedTypeSymbol>();
        for (var outer = typeSymbol.ContainingType; outer != null; outer = outer.ContainingType)
            containing.Add(outer);
        containing.Reverse(); // now outer-to-inner

        var info = new ClassInfo
        {
            Type = typeSymbol,
            Location = ctx.TargetNode.GetLocation(),
            Declaration = Declaration(typeSymbol),
            HintName = HintName(typeSymbol),
            ContainingDeclarations = containing.Select(Declaration).ToList(),
            ContainingHintNames = containing.Select(HintName).ToList(),
            Namespace = typeSymbol.ContainingNamespace.IsGlobalNamespace
                ? ""
                : typeSymbol.ContainingNamespace.ToDisplayString(),
        };

        // Go type name from [GobStruct("Name")]
        var attr = typeSymbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobStructAttribute");
        info.GoTypeName = attr?.ConstructorArguments.Length > 0
            ? (string?)attr.ConstructorArguments[0].Value ?? typeSymbol.Name
            : typeSymbol.Name;

        // GOB004: abstract class or interface
        if (typeSymbol.IsAbstract || typeSymbol.TypeKind == TypeKind.Interface)
        {
            info.IsAbstractOrInterface = true;
            info.Diagnostics.Add((GOB004, info.Location, new object[] { typeSymbol.Name }));
            return info;
        }

        // GOB001: non-partial class
        var syntax = ctx.TargetNode as TypeDeclarationSyntax;
        info.IsPartial = syntax?.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)) == true;
        if (!info.IsPartial)
        {
            info.Diagnostics.Add((GOB001, info.Location, new object[] { typeSymbol.Name }));
            return info;
        }

        // Collect non-ignored public instance properties
        var props = typeSymbol.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => p.DeclaredAccessibility == Accessibility.Public
                && !p.IsStatic
                && !IsIgnored(p))
            .ToList();

        // GOB002: mixed Order usage
        int withOrder = props.Count(p => GetOrder(p) > 0);
        if (withOrder > 0 && withOrder < props.Count)
        {
            info.Diagnostics.Add((GOB002, info.Location, new object[] { typeSymbol.Name }));
            return info;
        }

        // Sort by Order or declaration order (syntax position)
        if (withOrder > 0)
            props = props.OrderBy(p => GetOrder(p)).ToList();
        else
            props = props.OrderBy(p => p.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0).ToList();

        // Map each property to a FieldInfo
        foreach (var prop in props)
        {
            ct.ThrowIfCancellationRequested();
            var goName = GetFieldGoName(prop) ?? prop.Name;
            if (!TryGetFieldType(prop.Type, out var ftExpr))
            {
                info.Diagnostics.Add((GOB003, prop.Locations.FirstOrDefault() ?? info.Location,
                    new object[] { typeSymbol.Name, prop.Name, prop.Type.ToDisplayString() }));
                continue;
            }
            info.Fields.Add(new FieldInfo { GoName = goName, FieldTypeExpr = ftExpr });
        }

        return info;
    }

    // ── Source production phase ───────────────────────────────────────────────

    private static void Execute(SourceProductionContext spc, ClassInfo info)
    {
        foreach (var (desc, loc, args) in info.Diagnostics)
            spc.ReportDiagnostic(Diagnostic.Create(desc, loc, args));

        // Only emit code for partial, non-abstract types with no fatal diagnostics
        bool hasFatalDiagnostic = info.Diagnostics.Any(d => d.Item1.DefaultSeverity == DiagnosticSeverity.Error);
        if (!info.IsPartial || info.IsAbstractOrInterface || hasFatalDiagnostic)
            return;

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();

        bool hasNamespace = !string.IsNullOrEmpty(info.Namespace);
        int depth = 0;

        if (hasNamespace)
        {
            sb.AppendLine($"namespace {info.Namespace}");
            sb.AppendLine("{");
            depth++;
        }

        // Wrap in any containing types (each must be partial in user code), each
        // declared with its own keyword and type parameters.
        foreach (var outerDeclaration in info.ContainingDeclarations)
        {
            string ind = Indent(depth);
            sb.AppendLine($"{ind}{outerDeclaration}");
            sb.AppendLine($"{ind}{{");
            depth++;
        }

        string indent = Indent(depth);

        sb.AppendLine($"{indent}{info.Declaration} : global::GobDotNet.IGobStructGenerated");
        sb.AppendLine($"{indent}{{");
        AppendSchemaProperty(sb, indent + "    ", info);
        sb.AppendLine();
        sb.AppendLine($"{indent}    static global::GobDotNet.GobSchema global::GobDotNet.IGobStructGenerated.Schema => __GobSchema;");
        sb.AppendLine($"{indent}}}");

        // Close containing types
        for (int i = info.ContainingDeclarations.Count - 1; i >= 0; i--)
        {
            depth--;
            sb.AppendLine($"{Indent(depth)}}}");
        }

        if (hasNamespace)
            sb.AppendLine("}");

        // Build a stable hint name using all containing type names
        string containingPart = info.ContainingHintNames.Count > 0
            ? string.Join(".", info.ContainingHintNames) + "."
            : "";
        string hintName = string.IsNullOrEmpty(info.Namespace)
            ? $"{containingPart}{info.HintName}.GobDotNet.g.cs"
            : $"{info.Namespace}.{containingPart}{info.HintName}.GobDotNet.g.cs";
        spc.AddSource(hintName, sb.ToString());
    }

    /// <summary>
    /// A partial declaration header for <paramref name="type"/> with the keyword its
    /// own declaration uses (<c>class</c>, <c>struct</c>, <c>record</c>,
    /// <c>record struct</c> or <c>interface</c>) and its type parameters, so the
    /// generated part matches the user's: <c>partial record struct Pair&lt;T&gt;</c>.
    /// </summary>
    private static string Declaration(INamedTypeSymbol type)
    {
        string keyword = type.TypeKind switch
        {
            TypeKind.Struct when type.IsRecord => "record struct",
            TypeKind.Struct => "struct",
            TypeKind.Interface => "interface",
            _ when type.IsRecord => "record",
            _ => "class",
        };
        string typeParameters = type.TypeParameters.Length == 0
            ? ""
            : "<" + string.Join(", ", type.TypeParameters.Select(p => p.Name)) + ">";
        return $"partial {keyword} {type.Name}{typeParameters}";
    }

    // Pair<T> and Pair are different types: give each its own file.
    private static string HintName(INamedTypeSymbol type) =>
        type.Arity == 0 ? type.Name : $"{type.Name}_{type.Arity}";

    /// <summary>
    /// Emits <c>__GobSchema</c>: a schema built on first use, assign-then-fill, under
    /// <c>GobSchema.GeneratedSchemaLock</c>. The schema is made visible to its own type
    /// before its fields are filled in, so a property that leads back to the type
    /// (<c>Node? Next</c>, or a cycle through other types) gets the schema being built
    /// instead of recursing forever. A static initializer cannot do this: it would read
    /// the field while it is still null. Nor can <c>Lazy&lt;T&gt;</c>, which throws when
    /// its own initialization asks for its value.
    /// </summary>
    private static void AppendSchemaProperty(StringBuilder sb, string indent, ClassInfo info)
    {
        const string schemaType = "global::GobDotNet.GobSchema";
        const string fieldListType =
            "global::System.Collections.Generic.List<(string, global::GobDotNet.GobFieldType)>";

        sb.AppendLine($"{indent}private static {schemaType}? __gobSchema;");
        sb.AppendLine($"{indent}private static {schemaType}? __gobSchemaBuilding;");
        sb.AppendLine();
        sb.AppendLine($"{indent}internal static {schemaType} __GobSchema");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    get");
        sb.AppendLine($"{indent}    {{");
        sb.AppendLine($"{indent}        lock ({schemaType}.GeneratedSchemaLock)");
        sb.AppendLine($"{indent}        {{");
        sb.AppendLine($"{indent}            if (__gobSchema != null) return __gobSchema;");
        sb.AppendLine($"{indent}            // Asked for again while its fields are being built: a property");
        sb.AppendLine($"{indent}            // leads back here. Hand out the schema being filled in.");
        sb.AppendLine($"{indent}            if (__gobSchemaBuilding != null) return __gobSchemaBuilding;");
        sb.AppendLine($"{indent}            var fields = new {fieldListType}({info.Fields.Count});");
        sb.AppendLine($"{indent}            var schema = new {schemaType}(\"{info.GoTypeName}\", fields);");
        sb.AppendLine($"{indent}            __gobSchemaBuilding = schema;");
        sb.AppendLine($"{indent}            try");
        sb.AppendLine($"{indent}            {{");
        foreach (var f in info.Fields)
            sb.AppendLine($"{indent}                fields.Add((\"{f.GoName}\", {f.FieldTypeExpr}));");
        sb.AppendLine($"{indent}                __gobSchema = schema;");
        sb.AppendLine($"{indent}            }}");
        sb.AppendLine($"{indent}            finally");
        sb.AppendLine($"{indent}            {{");
        sb.AppendLine($"{indent}                __gobSchemaBuilding = null;");
        sb.AppendLine($"{indent}            }}");
        sb.AppendLine($"{indent}            return schema;");
        sb.AppendLine($"{indent}        }}");
        sb.AppendLine($"{indent}    }}");
        sb.AppendLine($"{indent}}}");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Indent(int depth) => new string(' ', depth * 4);

    /// <summary>
    /// Whether this generator emits <c>__GobSchema</c> for a <c>[GobStruct]</c> type: a
    /// concrete class declared <c>partial</c> in the compilation being generated.
    /// </summary>
    private static bool HasGeneratedSchema(ITypeSymbol type)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsAbstract) return false;
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is TypeDeclarationSyntax declaration
                && declaration.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
                return true;
        }
        return false;
    }

    private static bool IsIgnored(IPropertySymbol prop)
    {
        var attr = prop.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobFieldAttribute");
        if (attr == null) return false;
        var ignoreArg = attr.NamedArguments.FirstOrDefault(a => a.Key == "Ignore");
        return ignoreArg.Key != null && (bool)(ignoreArg.Value.Value ?? false);
    }

    private static int GetOrder(IPropertySymbol prop)
    {
        var attr = prop.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobFieldAttribute");
        if (attr == null) return 0;
        var orderArg = attr.NamedArguments.FirstOrDefault(a => a.Key == "Order");
        return orderArg.Key != null ? (int)(orderArg.Value.Value ?? 0) : 0;
    }

    private static string? GetFieldGoName(IPropertySymbol prop)
    {
        var attr = prop.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobFieldAttribute");
        if (attr == null) return null;
        var nameArg = attr.NamedArguments.FirstOrDefault(a => a.Key == "Name");
        return nameArg.Key != null ? (string?)nameArg.Value.Value : null;
    }

    /// <summary>
    /// The <c>GobFieldType</c> expression for a property type, as the reflection path's
    /// <c>GobFieldTypeHelper.FromCSharpType</c> maps it. False for a type gob cannot
    /// carry, which is GOB003.
    /// </summary>
    private static bool TryGetFieldType(ITypeSymbol type, out string fieldTypeExpr)
    {
        fieldTypeExpr = type.SpecialType switch
        {
            SpecialType.System_Boolean => "global::GobDotNet.GobFieldType.Bool",
            SpecialType.System_Int64 or SpecialType.System_Int32 or SpecialType.System_Int16
                or SpecialType.System_SByte => "global::GobDotNet.GobFieldType.Int",
            SpecialType.System_UInt64 or SpecialType.System_UInt32 or SpecialType.System_UInt16
                or SpecialType.System_Byte => "global::GobDotNet.GobFieldType.UInt",
            SpecialType.System_Double or SpecialType.System_Single => "global::GobDotNet.GobFieldType.Float",
            SpecialType.System_String => "global::GobDotNet.GobFieldType.String",
            SpecialType.System_Object => "global::GobDotNet.GobFieldType.Interface",
            _ => "",
        };
        if (fieldTypeExpr.Length > 0) return true;

        // byte[] (byte[]? too) is gob's []byte, not a slice of uint.
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte, Rank: 1 })
        {
            fieldTypeExpr = "global::GobDotNet.GobFieldType.Bytes";
            return true;
        }

        switch (type.OriginalDefinition.ToDisplayString())
        {
            case "System.Numerics.Complex":
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Complex";
                return true;
            case "System.TimeSpan":
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Duration";
                return true;
            case "System.DateTimeOffset":
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Marshaler(\"Time\", \"gob\")";
                return true;
            case "System.Guid":
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Marshaler(\"UUID\", \"binary\")";
                return true;
            case "System.Numerics.BigInteger":
                return false; // GOB003
        }

        // List<T> / IList<T>
        if (type is INamedTypeSymbol namedList
            && (namedList.Name == "List" || namedList.Name == "IList")
            && namedList.TypeArguments.Length == 1
            && namedList.ContainingNamespace.ToDisplayString() is "System.Collections.Generic")
        {
            if (!TryGetFieldType(namedList.TypeArguments[0], out var elemExpr))
                return false;
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.SliceOf({elemExpr})";
            return true;
        }

        // T[] (array)
        if (type is IArrayTypeSymbol arrayType)
        {
            if (!TryGetFieldType(arrayType.ElementType, out var elemExpr))
                return false;
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.SliceOf({elemExpr})";
            return true;
        }

        // Dictionary<K, V>
        if (type is INamedTypeSymbol namedDict
            && namedDict.Name == "Dictionary"
            && namedDict.TypeArguments.Length == 2
            && namedDict.ContainingNamespace.ToDisplayString() == "System.Collections.Generic")
        {
            if (!TryGetFieldType(namedDict.TypeArguments[0], out var keyExpr)
                || !TryGetFieldType(namedDict.TypeArguments[1], out var valExpr))
                return false;
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.MapOf({keyExpr}, {valExpr})";
            return true;
        }

        // Another [GobStruct] type → nested struct
        bool hasGobStruct = type.GetAttributes()
            .Any(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobStructAttribute");
        if (hasGobStruct)
        {
            // The fully qualified form has no nullable annotation ("Node?"), which may
            // not be used to name the type in a member access.
            string typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string schemaExpr = HasGeneratedSchema(type)
                ? $"{typeName}.__GobSchema"
                : $"global::GobDotNet.GobSchema.For(typeof({typeName}))";
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.StructOf({schemaExpr})";
            return true;
        }

        return false;
    }
}
