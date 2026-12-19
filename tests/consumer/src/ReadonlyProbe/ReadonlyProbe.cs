namespace ReadonlyProbe;

internal sealed class MutableField(int value)
{
    private int _value = value;

    public int Value => _value;
}

internal struct MutableStruct
{
    public int Value { get; set; }
}

internal struct MutableMember
{
    private readonly int _value;

    public MutableMember(int value) => _value = value;

    public int Value() => _value;
}

internal static class Use
{
    internal static int All() => new MutableField(1).Value + new MutableStruct { Value = 2 }.Value + new MutableMember(3).Value();
}
