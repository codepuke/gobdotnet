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
        public string ClassName = "";
        // Ordered outer-to-inner (e.g. ["OuterClass", "InnerClass"] for a doubly-nested type)
        public List<string> ContainingTypeNames = new();
        public bool IsPartial;
        public bool IsAbstractOrInterface;
        public List<FieldInfo> Fields = new();
        public Location Location = Location.None;
        public List<(DiagnosticDescriptor, Location, object?[])> Diagnostics = new();
    }

    private sealed class FieldInfo
    {
        public string PropName = "";
        public string GoName = "";
        public string FieldTypeExpr = "";  // e.g. "global::GobDotNet.GobFieldType.Int"
        public string WireCast = "";       // cast from wire type, e.g. "(long)"
        public string OuterCast = "";      // additional cast if prop type != wire type, e.g. "(int)"
        public string ZeroValue = "";      // e.g. "0L"
    }

    // ── Collection phase ──────────────────────────────────────────────────────

    private static ClassInfo? Collect(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol typeSymbol)
            return null;

        // Collect containing type chain (outer → inner, stopping before the target)
        var containingNames = new List<string>();
        var outer = typeSymbol.ContainingType;
        while (outer != null)
        {
            containingNames.Add(outer.Name);
            outer = outer.ContainingType;
        }
        containingNames.Reverse(); // now outer-to-inner

        var info = new ClassInfo
        {
            Type = typeSymbol,
            Location = ctx.TargetNode.GetLocation(),
            ClassName = typeSymbol.Name,
            ContainingTypeNames = containingNames,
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
            if (!TryGetFieldTypeInfo(prop.Type, out var ftExpr, out var wireCast, out var outerCast, out var zero))
            {
                info.Diagnostics.Add((GOB003, prop.Locations.FirstOrDefault() ?? info.Location,
                    new object[] { typeSymbol.Name, prop.Name, prop.Type.ToDisplayString() }));
                continue;
            }
            info.Fields.Add(new FieldInfo
            {
                PropName = prop.Name,
                GoName = goName,
                FieldTypeExpr = ftExpr,
                WireCast = wireCast,
                OuterCast = outerCast,
                ZeroValue = zero,
            });
        }

        return info;
    }

    // ── Source production phase ───────────────────────────────────────────────

    private static void Execute(SourceProductionContext spc, ClassInfo info)
    {
        foreach (var (desc, loc, args) in info.Diagnostics)
            spc.ReportDiagnostic(Diagnostic.Create(desc, loc, args));

        // Only emit code for partial, non-abstract classes with no fatal diagnostics
        bool hasFatalDiagnostic = info.Diagnostics.Any(d => d.Item1.DefaultSeverity == DiagnosticSeverity.Error);
        if (!info.IsPartial || info.IsAbstractOrInterface || hasFatalDiagnostic)
            return;

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine();

        bool hasNamespace = !string.IsNullOrEmpty(info.Namespace);
        int depth = 0;

        if (hasNamespace)
        {
            sb.AppendLine($"namespace {info.Namespace}");
            sb.AppendLine("{");
            depth++;
        }

        // Wrap in any containing types (each must be partial in user code)
        foreach (var outerName in info.ContainingTypeNames)
        {
            string ind = Indent(depth);
            sb.AppendLine($"{ind}partial class {outerName}");
            sb.AppendLine($"{ind}{{");
            depth++;
        }

        string indent = Indent(depth);

        sb.AppendLine($"{indent}partial class {info.ClassName} : global::GobDotNet.IGobStructGenerated");
        sb.AppendLine($"{indent}{{");
        AppendSchemaProperty(sb, indent + "    ", info);
        sb.AppendLine();
        sb.AppendLine($"{indent}    static global::GobDotNet.GobSchema global::GobDotNet.IGobStructGenerated.Schema => __GobSchema;");
        sb.AppendLine();

        // CreateFromFields
        sb.AppendLine($"{indent}    static object global::GobDotNet.IGobStructGenerated.CreateFromFields(");
        sb.AppendLine($"{indent}        global::System.Collections.Generic.IReadOnlyDictionary<string, object?> fields)");
        sb.AppendLine($"{indent}    {{");
        sb.AppendLine($"{indent}        return new {info.ClassName}");
        sb.AppendLine($"{indent}        {{");
        foreach (var f in info.Fields)
        {
            string varName = $"__{f.PropName}";
            string valuePart = $"fields.TryGetValue(\"{f.GoName}\", out var {varName}) ? {varName}! : {f.ZeroValue}";
            string cast = string.IsNullOrEmpty(f.OuterCast)
                ? $"{f.WireCast}({valuePart})"
                : $"{f.OuterCast}{f.WireCast}({valuePart})";
            sb.AppendLine($"{indent}            {f.PropName} = {cast},");
        }
        sb.AppendLine($"{indent}        }};");
        sb.AppendLine($"{indent}    }}");
        sb.AppendLine();

        // WriteFields
        sb.AppendLine($"{indent}    static void global::GobDotNet.IGobStructGenerated.WriteFields(");
        sb.AppendLine($"{indent}        object value, global::GobDotNet.IGobFieldWriter writer)");
        sb.AppendLine($"{indent}    {{");
        sb.AppendLine($"{indent}        var self = ({info.ClassName})value;");
        foreach (var f in info.Fields)
            sb.AppendLine($"{indent}        writer.WriteField(\"{f.GoName}\", {f.FieldTypeExpr}, self.{f.PropName});");
        sb.AppendLine($"{indent}    }}");
        sb.AppendLine($"{indent}}}");

        // Close containing types
        for (int i = info.ContainingTypeNames.Count - 1; i >= 0; i--)
        {
            depth--;
            sb.AppendLine($"{Indent(depth)}}}");
        }

        if (hasNamespace)
            sb.AppendLine("}");

        // Build a stable hint name using all containing type names
        string containingPart = info.ContainingTypeNames.Count > 0
            ? string.Join(".", info.ContainingTypeNames) + "."
            : "";
        string hintName = string.IsNullOrEmpty(info.Namespace)
            ? $"{containingPart}{info.ClassName}.GobDotNet.g.cs"
            : $"{info.Namespace}.{containingPart}{info.ClassName}.GobDotNet.g.cs";
        spc.AddSource(hintName, sb.ToString());
    }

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
        if (type.TypeKind != TypeKind.Class || type.IsAbstract) return false;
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

    // Returns: fieldTypeExpr, wireCast, outerCast (empty if same as wire), zeroValue
    private static bool TryGetFieldTypeInfo(
        ITypeSymbol type,
        out string fieldTypeExpr,
        out string wireCast,
        out string outerCast,
        out string zeroValue)
    {
        fieldTypeExpr = wireCast = outerCast = zeroValue = "";

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Bool";
                wireCast = "(bool)"; outerCast = ""; zeroValue = "false";
                return true;
            case SpecialType.System_Int64:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Int";
                wireCast = "(long)"; outerCast = ""; zeroValue = "0L";
                return true;
            case SpecialType.System_Int32:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Int";
                wireCast = "(long)"; outerCast = "(int)"; zeroValue = "0";
                return true;
            case SpecialType.System_Int16:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Int";
                wireCast = "(long)"; outerCast = "(short)"; zeroValue = "0";
                return true;
            case SpecialType.System_SByte:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Int";
                wireCast = "(long)"; outerCast = "(sbyte)"; zeroValue = "0";
                return true;
            case SpecialType.System_UInt64:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.UInt";
                wireCast = "(ulong)"; outerCast = ""; zeroValue = "0UL";
                return true;
            case SpecialType.System_UInt32:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.UInt";
                wireCast = "(ulong)"; outerCast = "(uint)"; zeroValue = "0U";
                return true;
            case SpecialType.System_UInt16:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.UInt";
                wireCast = "(ulong)"; outerCast = "(ushort)"; zeroValue = "0";
                return true;
            case SpecialType.System_Byte:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.UInt";
                wireCast = "(ulong)"; outerCast = "(byte)"; zeroValue = "0";
                return true;
            case SpecialType.System_Double:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Float";
                wireCast = "(double)"; outerCast = ""; zeroValue = "0.0";
                return true;
            case SpecialType.System_Single:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Float";
                wireCast = "(double)"; outerCast = "(float)"; zeroValue = "0f";
                return true;
            case SpecialType.System_String:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.String";
                wireCast = "(string)"; outerCast = ""; zeroValue = "\"\"";
                return true;
            case SpecialType.System_Object:
                fieldTypeExpr = "global::GobDotNet.GobFieldType.Interface";
                wireCast = "(object?)"; outerCast = ""; zeroValue = "null";
                return true;
        }

        string fqn = type.ToDisplayString();

        // byte[]
        if (fqn == "byte[]")
        {
            fieldTypeExpr = "global::GobDotNet.GobFieldType.Bytes";
            wireCast = "(byte[])"; outerCast = ""; zeroValue = "global::System.Array.Empty<byte>()";
            return true;
        }

        // System.Numerics.Complex
        if (fqn == "System.Numerics.Complex")
        {
            fieldTypeExpr = "global::GobDotNet.GobFieldType.Complex";
            wireCast = "(global::System.Numerics.Complex)"; outerCast = ""; zeroValue = "default";
            return true;
        }

        // System.TimeSpan
        if (fqn == "System.TimeSpan")
        {
            fieldTypeExpr = "global::GobDotNet.GobFieldType.Duration";
            wireCast = "(global::System.TimeSpan)"; outerCast = ""; zeroValue = "global::System.TimeSpan.Zero";
            return true;
        }

        // BigInteger → GOB003
        if (fqn == "System.Numerics.BigInteger")
            return false;

        // List<T> / IList<T>
        if (type is INamedTypeSymbol namedList
            && (namedList.OriginalDefinition.SpecialType == SpecialType.None)
            && (namedList.Name == "List" || namedList.Name == "IList")
            && namedList.TypeArguments.Length == 1
            && namedList.ContainingNamespace.ToDisplayString() is "System.Collections.Generic")
        {
            if (!TryGetFieldTypeInfo(namedList.TypeArguments[0], out var elemExpr, out _, out _, out _))
                return false;
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.SliceOf({elemExpr})";
            wireCast = $"({fqn})"; outerCast = ""; zeroValue = $"new {fqn}()";
            return true;
        }

        // T[] (array)
        if (type is IArrayTypeSymbol arrayType)
        {
            if (!TryGetFieldTypeInfo(arrayType.ElementType, out var elemExpr, out _, out _, out _))
                return false;
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.SliceOf({elemExpr})";
            wireCast = $"({fqn})"; outerCast = ""; zeroValue = $"global::System.Array.Empty<{arrayType.ElementType.ToDisplayString()}>()";
            return true;
        }

        // Dictionary<K, V>
        if (type is INamedTypeSymbol namedDict
            && namedDict.Name == "Dictionary"
            && namedDict.TypeArguments.Length == 2
            && namedDict.ContainingNamespace.ToDisplayString() == "System.Collections.Generic")
        {
            if (!TryGetFieldTypeInfo(namedDict.TypeArguments[0], out var keyExpr, out _, out _, out _))
                return false;
            if (!TryGetFieldTypeInfo(namedDict.TypeArguments[1], out var valExpr, out _, out _, out _))
                return false;
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.MapOf({keyExpr}, {valExpr})";
            wireCast = $"({fqn})"; outerCast = ""; zeroValue = $"new {fqn}()";
            return true;
        }

        // Another [GobStruct] type → nested struct
        bool hasGobStruct = type.GetAttributes()
            .Any(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobStructAttribute");
        if (hasGobStruct)
        {
            // fqn carries a nullable annotation ("Node?"), which may not be used to name
            // the type in a member access or an object creation.
            string typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string schemaExpr = HasGeneratedSchema(type)
                ? $"{typeName}.__GobSchema"
                : $"global::GobDotNet.GobSchema.For(typeof({typeName}))";
            fieldTypeExpr = $"global::GobDotNet.GobFieldType.StructOf({schemaExpr})";
            wireCast = $"({fqn})"; outerCast = "";
            zeroValue = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated
                ? "null"
                : $"new {typeName}()";
            return true;
        }

        return false;
    }
}
