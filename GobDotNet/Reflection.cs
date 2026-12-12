using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace GobDotNet;

/// <summary>
/// The feature switch for the reflection path: reading and filling the properties of
/// <c>[GobStruct]</c> types the source generator has no accessors for (a type not
/// declared <c>partial</c>, or a generic one). Trimming can remove the properties
/// reflection reads, and NativeAOT cannot make generic types at run time, so such an
/// app must not take this path silently: it throws instead, naming the type.
/// </summary>
/// <remarks>
/// The switch is off when the runtime cannot generate code (NativeAOT). A trimmed app
/// turns it off with one line in its project file, and the trimmer then removes the
/// reflection path:
/// <code>
/// &lt;ItemGroup&gt;
///   &lt;RuntimeHostConfigurationOption Include="GobDotNet.Reflection.IsEnabled" Value="false" Trim="true" /&gt;
/// &lt;/ItemGroup&gt;
/// </code>
/// </remarks>
internal static class GobReflection
{
    internal const string SwitchName = "GobDotNet.Reflection.IsEnabled";

    internal const string RequiresUnreferencedCodeMessage =
        "Reads and sets the properties of [GobStruct] types by reflection, and trimming can remove them. " +
        "Declare the types partial so the source generator emits their accessors.";

    internal const string RequiresDynamicCodeMessage =
        "Makes generic collection types for [GobStruct] properties at run time. " +
        "Declare the types partial so the source generator emits their accessors.";

    private static readonly bool s_switchOn = !AppContext.TryGetSwitch(SwitchName, out bool on) || on;

    /// <summary>
    /// Whether the reflection path is on: when the runtime can generate code, and the
    /// app has not set <see cref="SwitchName"/> to false. NativeAOT compiles it to
    /// false, and so does the trimmer when the app sets the switch, removing what it
    /// guards. Call sites test <c>!IsEnabled || OffForThisThread</c>.
    /// </summary>
    [FeatureSwitchDefinition(SwitchName)]
    [FeatureGuard(typeof(RequiresUnreferencedCodeAttribute))]
    [FeatureGuard(typeof(RequiresDynamicCodeAttribute))]
    // The analyzer accepts only a bare RuntimeFeature check as a guard's body, and has
    // none for unreferenced code: this is the pattern the .NET libraries use for such a
    // switch (DataSet.XmlSerializationIsSupported, for one).
#pragma warning disable IL4000
    internal static bool IsEnabled => RuntimeFeature.IsDynamicCodeSupported && s_switchOn;
#pragma warning restore IL4000

    // Lets a test turn the path off on its own thread, as a trimmed app does for the
    // whole process, without disturbing tests running beside it.
    [ThreadStatic] private static bool t_offForTest;

    /// <summary>Whether a test has turned the path off on this thread.</summary>
    internal static bool OffForThisThread => t_offForTest;

    /// <summary>Turns the path off on this thread until the result is disposed. For tests.</summary>
    internal static IDisposable OffForTest()
    {
        t_offForTest = true;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => t_offForTest = false;
    }

    private const string DisabledKey = "GobDotNet.Reflection.Disabled";

    /// <summary>
    /// The exception for a type that cannot be encoded with the path off. It is marked
    /// so that code probing whether a type is encodable passes it on.
    /// </summary>
    internal static GobEncodeException EncodeDisabled(Type type, string doing = "encode")
    {
        var ex = new GobEncodeException(Disabled(type, doing));
        ex.Data[DisabledKey] = true;
        return ex;
    }

    /// <summary>The exception for a type that cannot be decoded into with the path off.</summary>
    internal static GobDecodeException DecodeDisabled(Type type) => new(Disabled(type, "decode into"));

    /// <summary>Whether <paramref name="ex"/> is <see cref="EncodeDisabled"/>'s.</summary>
    internal static bool IsDisabledError(Exception ex) => ex.Data.Contains(DisabledKey);

    private static string Disabled(Type type, string doing) =>
        $"Cannot {doing} the [GobStruct] type {type.Name}: it has no source-generated accessors, and this app " +
        $"has turned off reflection over user types, as trimmed and NativeAOT apps do ({SwitchName} is false). " +
        "Declare it partial so the source generator emits its accessors.";
}
