using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// The feature switch GobDotNet.Reflection.IsEnabled guards every use of reflection over
/// user types. A trimmed or NativeAOT app has it off, so a [GobStruct] type with no
/// generated accessors throws, naming the type, instead of losing its fields silently;
/// GobObject and explicit schemas do not need it. These tests turn it off on their own
/// thread, as such an app does for the whole process.
/// </summary>
public class ReflectionSwitchTests
{
    // Not partial on purpose: these are the types the switch is about.
#pragma warning disable GOB001
    [GobStruct("Plain")]
    public class Plain
    {
        public long X { get; set; }
    }

    [GobStruct("Holder")]
    public class Holder
    {
        public Plain? Inner { get; set; }
    }
#pragma warning restore GOB001

    private static void AssertNamesTheType<T>(Exception? thrown, string typeName) where T : Exception
    {
        var ex = Assert.IsType<T>(thrown);
        Assert.Contains(typeName, ex.Message);
        Assert.Contains("GobDotNet.Reflection.IsEnabled", ex.Message);
        Assert.Contains("Declare it partial so the source generator emits its accessors", ex.Message);
    }

    [Fact]
    public void TheSwitch_IsOnInAJitApp_AndDeclaredForTheTrimmer()
    {
        Assert.True(GobReflection.IsEnabled);

        var prop = typeof(GobReflection).GetProperty(nameof(GobReflection.IsEnabled),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal("GobDotNet.Reflection.IsEnabled",
            prop.GetCustomAttribute<FeatureSwitchDefinitionAttribute>()!.SwitchName);
        Assert.Equal(
            [typeof(RequiresUnreferencedCodeAttribute), typeof(RequiresDynamicCodeAttribute)],
            prop.GetCustomAttributes<FeatureGuardAttribute>().Select(g => g.FeatureType).Order(new TypeNames()));
    }

    private sealed class TypeNames : IComparer<Type>
    {
        public int Compare(Type? x, Type? y) => string.CompareOrdinal(y?.Name, x?.Name);
    }

    [Fact]
    public void Off_EncodingAClassWithoutGeneratedAccessors_Throws()
    {
        using var _ = GobReflection.OffForTest();
        Assert.True(GobReflection.OffForThisThread);

        AssertNamesTheType<GobEncodeException>(Record.Exception(() => Gob.Encode(new Plain { X = 1 })), "Plain");
        AssertNamesTheType<GobEncodeException>(Record.Exception(() => GobSchema.For<Plain>()), "Plain");
        // In a collection, and inside another class, it is the same error, not "cannot encode".
        AssertNamesTheType<GobEncodeException>(
            Record.Exception(() => Gob.Encode(new List<Plain> { new() { X = 1 } })), "Plain");
        AssertNamesTheType<GobEncodeException>(
            Record.Exception(() => Gob.Encode(new Holder { Inner = new() })), "Holder");
    }

    [Fact]
    public void Off_AnInterfaceValueWithoutGeneratedAccessors_Throws()
    {
        var schema = new GobSchema("Box", ("Value", GobFieldType.Interface));
        using var _ = GobReflection.OffForTest();

        var ex = Record.Exception(() => Gob.Encode(new Dictionary<string, object?> { ["Value"] = new Plain() }, schema));
        AssertNamesTheType<GobEncodeException>(ex, "Plain");
    }

    [Fact]
    public void Off_DecodingIntoAClassWithoutGeneratedAccessors_Throws()
    {
        var bytes = Gob.Encode(new GobObject("Plain", new GobSchema("Plain", ("X", GobFieldType.Int)),
            [new KeyValuePair<string, object?>("X", 7L)]));
        var dec = new GobDecoder(new MemoryStream(bytes));
        dec.Register<Plain>("Plain");

        using var _ = GobReflection.OffForTest();
        AssertNamesTheType<GobDecodeException>(Record.Exception(() => dec.Decode()), "Plain");
    }

    [Fact]
    public void Off_GobObjectsAndExplicitSchemas_StillRoundTrip()
    {
        var schema = new GobSchema("Point", ("X", GobFieldType.Int), ("Tags", GobFieldType.SliceOf(GobFieldType.String)));
        using var _ = GobReflection.OffForTest();

        var bytes = Gob.Encode(new Dictionary<string, object?> { ["X"] = 3L, ["Tags"] = new List<string> { "a" } }, schema);
        var point = Gob.Decode<GobObject>(bytes);
        Assert.Equal(3L, point["X"]);
        Assert.Equal(new List<object?> { "a" }, point["Tags"]);

        Assert.Equal(new List<object?> { 1L, 2L }, Gob.Decode(Gob.Encode(new List<long> { 1, 2 })));
        Assert.Equal(new GobInterface("int", GobFieldType.Int, 4L),
            Gob.Decode(Gob.Encode(new GobInterface("int", GobFieldType.Int, 4L)), wrapInterfaces: true));
    }

    [Fact]
    public void On_TheSameClassesWork()
    {
        var holder = Gob.Decode<GobObject>(Gob.Encode(new Holder { Inner = new() { X = 5 } }));
        Assert.Equal(5L, Assert.IsType<GobObject>(holder["Inner"])["X"]);
    }
}
