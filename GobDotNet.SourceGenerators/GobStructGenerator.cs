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
        "[GobStruct] class '{0}' should be declared partial to enable source generator support; falling back to reflection, which trimmed and NativeAOT apps disable",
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

    private static readonly DiagnosticDescriptor GOB006 = new(
        "GOB006", "Two properties with one wire name",
        "[GobStruct] type '{0}' has two properties with the wire name '{1}', since '{2}' hides an inherited property of that name, " +
        "and a Go struct has one field of each name; rename one with [GobField(Name = ...)] or leave one out with [GobField(Ignore = true)]",
        "GobDotNet", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor GOB005 = new(
        "GOB005", "GobStruct type cannot be decoded into",
        "[GobStruct] type '{0}' can be encoded, not decoded into: it has no public parameterless constructor, " +
        "and no single public constructor whose parameters all match its properties by name and type",
        "GobDotNet", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    // Types written in generated code with their nullable annotations, so assigning a
    // converted value to a property of type List<string?> draws no warning.
    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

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
        // Whether the type registers its accessors from a module initializer: not when
        // it, or a type containing it, is generic. A generic type stays on reflection.
        public bool Registers;
        // The type's name as written inside it, and its containing types' names.
        public string Name = "";
        public List<string> ContainingNames = new();
        // How a factory builds it: Parameterless, Constructor, or null (GOB005).
        public string? Construction;
        public List<ArgumentInfo> Arguments = new();
        // Required members, which every object creation must set.
        public List<string> RequiredMembers = new();
    }

    private sealed class FieldInfo
    {
        public string GoName = "";
        public string FieldTypeExpr = "";  // e.g. "global::GobDotNet.GobFieldType.Int"
        public string PropertyName = "";   // as written in C#: "X", or "@class"
        public string PropertyLabel = "";  // as named in messages: "X", or "class"
        public string TypeName = "";       // e.g. "global::System.Collections.Generic.List<string?>"
        public string Converter = "";      // e.g. "global::GobDotNet.GobGenerated.Value<long>"
        public Setter Setter;
        public bool Required;
        public bool ViaConstructor;
    }

    private enum Setter { None, Set, Init }

    private sealed class ArgumentInfo
    {
        public int Field;               // the schema field index the parameter takes
        public string Default = "";     // the value when the field is missing or nil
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
            Name = Escape(typeSymbol.Name),
            ContainingNames = containing.Select(c => Escape(c.Name)).ToList(),
            Registers = typeSymbol.Arity == 0 && containing.All(c => c.Arity == 0),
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

        // The wire properties, as the reflection path finds them: public instance
        // properties, inherited ones included, base-most class first and each level in
        // declaration order, less indexers (Go has nothing like one), properties the
        // type cannot read, and ignored ones. An override takes its base's place.
        var compilation = ctx.SemanticModel.Compilation;
        var props = WireProperties(typeSymbol)
            .Where(p => compilation.IsSymbolAccessibleWithin(p.GetMethod!, typeSymbol) && !IsIgnored(p))
            .ToList();

        // GOB002: mixed Order usage, across the whole hierarchy
        int withOrder = props.Count(p => GetOrder(p) > 0);
        if (withOrder > 0 && withOrder < props.Count)
        {
            info.Diagnostics.Add((GOB002, info.Location, new object[] { typeSymbol.Name }));
            return info;
        }

        // Sort by Order (stable), or keep the hierarchy's declaration order
        if (withOrder > 0)
            props = props.OrderBy(p => GetOrder(p)).ToList();

        // GOB006: two properties with one wire name, a new one hiding an inherited one
        var wireNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in props)
        {
            string wireName = GetFieldGoName(prop) ?? prop.Name;
            if (!wireNames.Add(wireName))
            {
                info.Diagnostics.Add((GOB006, prop.Locations.FirstOrDefault() ?? info.Location,
                    new object[] { typeSymbol.Name, wireName, prop.ContainingType.Name + "." + prop.Name }));
                return info;
            }
        }

        // Map each property to a FieldInfo
        var wireProps = new List<IPropertySymbol>();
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
            wireProps.Add(prop);
            info.Fields.Add(new FieldInfo
            {
                GoName = goName,
                FieldTypeExpr = ftExpr,
                PropertyName = Escape(prop.Name),
                PropertyLabel = prop.Name,
                TypeName = prop.Type.ToDisplayString(TypeFormat),
                Converter = Converter(prop.Type),
                // A setter the type cannot call (a base's private one) leaves the property get-only.
                Setter = prop.SetMethod is null || !compilation.IsSymbolAccessibleWithin(prop.SetMethod, typeSymbol)
                    ? Setter.None
                    : prop.SetMethod.IsInitOnly ? Setter.Init : Setter.Set,
                Required = prop.IsRequired,
            });
        }

        // Required members not on the wire, the base classes' included, still have to
        // be set to create the type.
        var requiredNames = new HashSet<string>(StringComparer.Ordinal);
        for (var level = (INamedTypeSymbol?)typeSymbol; level is not null; level = level.BaseType)
        {
            foreach (var member in level.GetMembers())
            {
                bool required = member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true };
                if (required && !wireProps.Any(p => p.Name == member.Name) && requiredNames.Add(member.Name))
                    info.RequiredMembers.Add(Escape(member.Name));
            }
        }

        PlanConstruction(info, typeSymbol, wireProps);
        if (info.Construction is null)
            info.Diagnostics.Add((GOB005, info.Location, new object[] { typeSymbol.Name }));

        return info;
    }

    /// <summary>
    /// How the factory creates the type, as the reflection path does: with a public
    /// parameterless constructor (a struct always has one, unless it declares
    /// constructors with parameters and none without), or else with the one public
    /// constructor whose parameters each match a wire property by name, case ignored,
    /// and type, as a positional record's do. Otherwise the type cannot be decoded
    /// into: GOB005.
    /// </summary>
    private static void PlanConstruction(ClassInfo info, INamedTypeSymbol type, List<IPropertySymbol> wireProps)
    {
        // Roslyn lists a struct's implicit parameterless constructor; reflection does not.
        var constructors = type.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public)
            .Where(c => !(type.IsValueType && c.IsImplicitlyDeclared && c.Parameters.Length == 0))
            .ToList();
        bool parameterless = constructors.Any(c => c.Parameters.Length == 0);
        var withParameters = constructors.Where(c => c.Parameters.Length > 0).ToList();
        if (parameterless || (type.IsValueType && withParameters.Count == 0))
        {
            info.Construction = "Parameterless";
            return;
        }
        if (constructors.Count != 1 || withParameters.Count != 1) return;

        var arguments = new List<ArgumentInfo>();
        foreach (var parameter in withParameters[0].Parameters)
        {
            var matches = wireProps
                .Select((p, i) => (Property: p, Index: i))
                .Where(m => string.Equals(m.Property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count != 1 || parameter.RefKind != RefKind.None
                || !SymbolEqualityComparer.Default.Equals(matches[0].Property.Type, parameter.Type))
                return;
            info.Fields[matches[0].Index].ViaConstructor = true;
            arguments.Add(new ArgumentInfo { Field = matches[0].Index, Default = DefaultValue(parameter) });
        }
        info.Construction = "Constructor";
        info.Arguments = arguments;
    }

    /// <summary>A parameter's default value as C#: its declared default, or <c>default!</c>.</summary>
    private static string DefaultValue(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue is null) return "default!";
        string type = parameter.Type.ToDisplayString(TypeFormat);
        return parameter.ExplicitDefaultValue switch
        {
            string text => SymbolDisplay.FormatLiteral(text, quote: true),
            bool flag => flag ? "true" : "false",
            double d when double.IsNaN(d) || double.IsInfinity(d) => "default!",
            float f when float.IsNaN(f) || float.IsInfinity(f) => "default!",
            sbyte or byte or short or ushort or int or uint or long or ulong or float or double =>
                $"({type})({SymbolDisplay.FormatPrimitive(parameter.ExplicitDefaultValue, quoteStrings: false, useHexadecimalNumbers: false)})",
            _ => "default!",
        };
    }

    /// <summary>
    /// The conversion a factory applies to a decoded value for a property of
    /// <paramref name="type"/>: a <c>GobGenerated</c> method, or a lambda over them
    /// for a collection.
    /// </summary>
    private static string Converter(ITypeSymbol type)
    {
        const string helpers = "global::GobDotNet.GobGenerated";
        string name = type.ToDisplayString(TypeFormat);
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte, Rank: 1 } || IsByteList(type))
            return $"{helpers}.Value<{name}>";
        if (type is IArrayTypeSymbol array)
            return $"static (v, c) => {helpers}.Array<{array.ElementType.ToDisplayString(TypeFormat)}>(v, c, {Converter(array.ElementType)})";
        if (type is INamedTypeSymbol named && named.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic")
        {
            if ((named.Name == "List" || named.Name == "IList") && named.TypeArguments.Length == 1)
                return $"static (v, c) => {helpers}.List<{named.TypeArguments[0].ToDisplayString(TypeFormat)}>(v, c, {Converter(named.TypeArguments[0])})";
            if (named.Name == "Dictionary" && named.TypeArguments.Length == 2)
                return $"static (v, c) => {helpers}.Dictionary<{named.TypeArguments[0].ToDisplayString(TypeFormat)}, " +
                       $"{named.TypeArguments[1].ToDisplayString(TypeFormat)}>(v, c, {Converter(named.TypeArguments[0])}, " +
                       $"{Converter(named.TypeArguments[1])})";
        }
        if (type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobStructAttribute"))
            return $"{helpers}.Struct<{name}>";
        return $"{helpers}.Value<{name}>";
    }

    /// <summary>Whether the type is <c>List&lt;byte&gt;</c> or <c>IList&lt;byte&gt;</c>, Go's <c>[]byte</c>.</summary>
    private static bool IsByteList(ITypeSymbol type) =>
        type is INamedTypeSymbol { TypeArguments.Length: 1 } named
        && named.Name is "List" or "IList"
        && named.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic"
        && named.TypeArguments[0].SpecialType == SpecialType.System_Byte;

    private static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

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
        sb.AppendLine("// A library's types register their accessors with a module initializer too.");
        sb.AppendLine("#pragma warning disable CA2255");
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
        // declared with its own keyword and type parameters. A nested type registers
        // through them: the outermost type's module initializer calls down the chain,
        // since a module initializer must be reachable from the whole module and a
        // type nested privately is not.
        for (int level = 0; level < info.ContainingDeclarations.Count; level++)
        {
            string ind = Indent(depth);
            sb.AppendLine($"{ind}{info.ContainingDeclarations[level]}");
            sb.AppendLine($"{ind}{{");
            if (info.Registers)
            {
                string child = level + 1 < info.ContainingNames.Count ? info.ContainingNames[level + 1] : info.Name;
                if (level == 0)
                    sb.AppendLine($"{ind}    [global::System.Runtime.CompilerServices.ModuleInitializer]");
                sb.AppendLine($"{ind}    internal static void {ChainName(info, level)}() => {child}.{ChainName(info, level + 1)}();");
                sb.AppendLine();
            }
            depth++;
        }

        string indent = Indent(depth);

        sb.AppendLine($"{indent}{info.Declaration} : global::GobDotNet.IGobStructGenerated");
        sb.AppendLine($"{indent}{{");
        AppendSchemaProperty(sb, indent + "    ", info);
        sb.AppendLine();
        sb.AppendLine($"{indent}    static global::GobDotNet.GobSchema global::GobDotNet.IGobStructGenerated.Schema => __GobSchema;");
        if (info.Registers)
        {
            sb.AppendLine();
            AppendAccessors(sb, indent + "    ", info);
        }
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
    /// The registration method at <paramref name="level"/> of the containing chain:
    /// <c>__GobRegister</c> in the type itself, and in each containing type a name
    /// unique to the path down to it, <c>__GobRegister_Mid_Inner</c>.
    /// </summary>
    private static string ChainName(ClassInfo info, int level)
    {
        int depth = info.ContainingHintNames.Count;
        if (level >= depth) return "__GobRegister";
        var below = info.ContainingHintNames.Skip(level + 1).Append(info.HintName);
        return "__GobRegister_" + string.Join("_", below);
    }

    /// <summary>
    /// Emits the type's reader, factory and registration: <c>__GobRead</c> returns the
    /// property at a schema field index; <c>__GobCreate</c> builds an instance from
    /// decoded fields, converting each value as the reflection path does and leaving a
    /// property whose field is missing or nil as the constructor set it;
    /// <c>__GobRegister</c> hands both to the library's registry.
    /// </summary>
    private static void AppendAccessors(StringBuilder sb, string indent, ClassInfo info)
    {
        string self = info.Name;
        const string values = "global::GobDotNet.GobFieldValues";

        sb.AppendLine($"{indent}private static object? __GobRead({self} __o, int __i) => __i switch");
        sb.AppendLine($"{indent}{{");
        for (int i = 0; i < info.Fields.Count; i++)
            sb.AppendLine($"{indent}    {i} => __o.{info.Fields[i].PropertyName},");
        sb.AppendLine($"{indent}    _ => null,");
        sb.AppendLine($"{indent}}};");
        sb.AppendLine();

        if (info.Construction is not null)
        {
            string Get(int i) => $"__f.Get<{info.Fields[i].TypeName}>({i}, {info.Fields[i].Converter})";

            sb.AppendLine($"{indent}private static {self} __GobCreate({values} __f)");
            sb.AppendLine($"{indent}{{");
            var arguments = new List<string>();
            for (int a = 0; a < info.Arguments.Count; a++)
            {
                var argument = info.Arguments[a];
                sb.AppendLine($"{indent}    var __a{a} = __f.Has({argument.Field}) ? {Get(argument.Field)} : {argument.Default};");
                arguments.Add($"__a{a}");
            }
            string creation = $"new {self}({string.Join(", ", arguments)})";

            // Required members and init-only properties are set in the object
            // initializer. One whose field is missing or nil keeps the value a fresh
            // instance has (its initializer's), or default for a required member.
            var initialized = info.Fields.Select((f, i) => (Field: f, Index: i))
                .Where(x => !x.Field.ViaConstructor && (x.Field.Required || x.Field.Setter == Setter.Init))
                .ToList();
            bool needsDefaults = initialized.Any(x => !x.Field.Required);
            var requiredDefaults = info.Fields.Where(f => f.Required && !f.ViaConstructor).Select(f => f.PropertyName)
                .Concat(info.RequiredMembers)
                .Select(name => $"{name} = default!")
                .ToList();
            if (needsDefaults)
            {
                string defaults = requiredDefaults.Count == 0 ? creation : $"{creation} {{ {string.Join(", ", requiredDefaults)} }}";
                sb.AppendLine($"{indent}    {self}? __d = null;");
                sb.AppendLine($"{indent}    {self} __Defaults() => {defaults};");
            }

            var inits = initialized
                .Select(x => x.Field.Required
                    ? $"{x.Field.PropertyName} = __f.Has({x.Index}) ? {Get(x.Index)} : default!"
                    : $"{x.Field.PropertyName} = __f.Has({x.Index}) ? {Get(x.Index)} : (__d ??= __Defaults()).{x.Field.PropertyName}")
                .Concat(info.RequiredMembers.Select(name => $"{name} = default!"))
                .ToList();
            // From here the type's own code runs: its constructor, then its setters.
            sb.AppendLine($"{indent}    __f.Constructing();");
            if (inits.Count == 0)
            {
                sb.AppendLine($"{indent}    var __o = {creation};");
            }
            else
            {
                sb.AppendLine($"{indent}    var __o = {creation}");
                sb.AppendLine($"{indent}    {{");
                foreach (var init in inits)
                    sb.AppendLine($"{indent}        {init},");
                sb.AppendLine($"{indent}    }};");
            }
            for (int i = 0; i < info.Fields.Count; i++)
            {
                var f = info.Fields[i];
                if (f.Setter == Setter.Set && !f.Required && !f.ViaConstructor)
                    sb.AppendLine($"{indent}    if (__f.Has({i})) __o.{f.PropertyName} = {Get(i)};");
            }
            sb.AppendLine($"{indent}    return __o;");
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
        }

        string create = info.Construction is null ? "null" : "__GobCreate";
        string names = string.Join(", ", info.Fields.Select(f => SymbolDisplay.FormatLiteral(f.PropertyLabel, quote: true)));
        if (info.ContainingDeclarations.Count == 0)
            sb.AppendLine($"{indent}[global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine($"{indent}internal static void __GobRegister() =>");
        sb.AppendLine($"{indent}    global::GobDotNet.GobGenerated.Register<{self}>(static () => __GobSchema, __GobRead, {create}, new string[] {{ {names} }});");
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

    /// <summary>
    /// The public instance properties of <paramref name="type"/> and its base classes,
    /// base-most class first, each level in declaration order (<c>GetMembers()</c>, which
    /// for a type in another assembly is metadata order, as reflection's), less static
    /// ones and indexers. An override takes the place of the property it overrides, as
    /// itself: the most derived accessor, as a call through the base would reach.
    /// </summary>
    private static List<IPropertySymbol> WireProperties(INamedTypeSymbol type)
    {
        var levels = new List<INamedTypeSymbol>();
        for (var level = type; level is not null
             && level.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType);
             level = level.BaseType)
            levels.Add(level);
        levels.Reverse();

        var slots = new List<IPropertySymbol>();
        var slotOf = new Dictionary<IPropertySymbol, int>(SymbolEqualityComparer.Default);
        foreach (var level in levels)
        {
            foreach (var prop in level.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.DeclaredAccessibility != Accessibility.Public || prop.IsStatic || prop.IsIndexer
                    || prop.GetMethod is null)
                    continue;
                var root = prop;
                while (root.OverriddenProperty is { } overridden) root = overridden;
                if (slotOf.TryGetValue(root, out int slot))
                    slots[slot] = prop;
                else
                {
                    slotOf[root] = slots.Count;
                    slots.Add(prop);
                }
            }
        }
        return slots;
    }

    /// <summary>
    /// A property's <c>[GobField]</c>: its own, or else the one on the property it
    /// overrides, as reflection's inherited attributes give.
    /// </summary>
    private static AttributeData? GobFieldOf(IPropertySymbol prop)
    {
        for (IPropertySymbol? p = prop; p is not null; p = p.OverriddenProperty)
        {
            var attr = p.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "GobDotNet.GobFieldAttribute");
            if (attr is not null) return attr;
        }
        return null;
    }

    private static bool IsIgnored(IPropertySymbol prop)
    {
        var attr = GobFieldOf(prop);
        if (attr == null) return false;
        var ignoreArg = attr.NamedArguments.FirstOrDefault(a => a.Key == "Ignore");
        return ignoreArg.Key != null && (bool)(ignoreArg.Value.Value ?? false);
    }

    private static int GetOrder(IPropertySymbol prop)
    {
        var attr = GobFieldOf(prop);
        if (attr == null) return 0;
        var orderArg = attr.NamedArguments.FirstOrDefault(a => a.Key == "Order");
        return orderArg.Key != null ? (int)(orderArg.Value.Value ?? 0) : 0;
    }

    private static string? GetFieldGoName(IPropertySymbol prop)
    {
        var attr = GobFieldOf(prop);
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

        // byte[] (byte[]? too) is gob's []byte, not a slice of uint, and so is a byte list:
        // in Go, []uint8 is []byte.
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte, Rank: 1 } || IsByteList(type))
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
