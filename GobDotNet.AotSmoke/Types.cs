using GobDotNet;

namespace GobDotNet.AotSmoke;

[GobStruct("Point")]
public partial class Point
{
    public long X { get; set; }
    public long Y { get; set; }
}

[GobStruct("Shape")]
public partial class Shape
{
    public string Name { get; set; } = "";
    public List<Point> Points { get; set; } = [];
    public Dictionary<string, Point> ByName { get; set; } = [];
}

[GobStruct("Node")]
public partial class Node
{
    public long Val { get; set; }
    public Node? Next { get; set; }
}

[GobStruct("MixedStruct")]
public partial record MixedStruct(string Name, long Age, double Score, bool Active);

[GobStruct("Pair")]
public partial record struct Pair(long N, string Name);

[GobStruct("NestedStruct")]
public partial class NestedStruct
{
    public string Label { get; init; } = "";
    public Point Origin { get; init; } = new() { X = -1, Y = -1 };
}

[GobStruct("Event")]
public partial class Event
{
    public string Name { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public Guid ID { get; set; }
}

[GobStruct("Widths")]
public partial class Widths
{
    public short I16 { get; set; }
    public byte U8 { get; set; }
    public float F32 { get; set; }
    public TimeSpan D { get; set; }
    public byte[]? Raw { get; set; }
    public IList<long>? L { get; set; }
    public int[]? A { get; set; }
    public Dictionary<string, List<uint>>? M { get; set; }
}

// Not partial on purpose: an AOT app cannot read it, and says so.
#pragma warning disable GOB001
[GobStruct("NotPartial")]
public class NotPartial
{
    public long X { get; set; }
}
#pragma warning restore GOB001
