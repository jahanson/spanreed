using System.Globalization;

namespace Spanreed.Core.Lua;

public enum LuaKind : byte { Nil, Boolean, Number, String, Table }

/// <summary>A value from a SavedVariables file. A struct so scalars cost no allocation.</summary>
public readonly struct LuaValue
{
    private readonly object? _ref;
    private readonly double _number;

    private LuaValue(LuaKind kind, double number, object? reference)
    {
        Kind = kind;
        _number = number;
        _ref = reference;
    }

    public LuaKind Kind { get; }
    public static LuaValue Nil => default;
    public static LuaValue From(bool value) => new(LuaKind.Boolean, value ? 1 : 0, null);
    public static LuaValue From(double value) => new(LuaKind.Number, value, null);
    public static LuaValue From(string value) => new(LuaKind.String, 0, value);
    public static LuaValue From(LuaTable value) => new(LuaKind.Table, 0, value);

    public bool IsNil => Kind == LuaKind.Nil;
    public bool AsBoolean => Kind == LuaKind.Boolean && _number != 0;
    public double AsNumber => Kind == LuaKind.Number ? _number : 0;
    public long AsInt64 => Kind == LuaKind.Number ? (long)_number : 0;
    public bool IsInteger => Kind == LuaKind.Number && double.IsFinite(_number) && Math.Floor(_number) == _number;
    public string? AsString => _ref as string;
    public LuaTable? AsTable => _ref as LuaTable;

    public override string ToString() => Kind switch
    {
        LuaKind.Nil => "nil",
        LuaKind.Boolean => AsBoolean ? "true" : "false",
        LuaKind.Number => IsInteger ? AsInt64.ToString(CultureInfo.InvariantCulture) : _number.ToString("R", CultureInfo.InvariantCulture),
        LuaKind.String => AsString!,
        _ => "table",
    };
}

/// <summary>A Lua table split the way WoW writes them: an array part and string-keyed fields.</summary>
public sealed class LuaTable
{
    public List<LuaValue> Array { get; } = [];
    public Dictionary<string, LuaValue> Fields { get; } = new(StringComparer.Ordinal);

    public LuaValue this[string key] => Fields.TryGetValue(key, out var value) ? value : LuaValue.Nil;

    internal void Set(LuaValue key, LuaValue value)
    {
        if (key.IsInteger && key.AsInt64 == Array.Count + 1)
        {
            Array.Add(value);
            return;
        }
        Fields[key.ToString()] = value;
    }
}
