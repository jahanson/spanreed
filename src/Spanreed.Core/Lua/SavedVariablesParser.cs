using System.Buffers;
using System.Globalization;
using System.Text;

namespace Spanreed.Core.Lua;

/// <summary>
/// Parses the Lua that WoW writes for SavedVariables (<c>Name = { ["key"] = value, ... }</c>).
/// Works on UTF-8 bytes; strings without escapes are decoded straight from the input span.
/// </summary>
public static class SavedVariablesParser
{
    public static Dictionary<string, LuaValue> Parse(ReadOnlySpan<byte> utf8)
    {
        var parser = new Parser(utf8);
        return parser.ParseChunk();
    }

    private static readonly SearchValues<byte> StringStops = SearchValues.Create("\"'\\\n"u8);

    private ref struct Parser
    {
        private const int MaxDepth = 200;
        private readonly ReadOnlySpan<byte> _s;
        private int _i;
        private int _depth;

        public Parser(ReadOnlySpan<byte> s)
        {
            _s = s;
            _i = s.StartsWith("\xEF\xBB\xBF"u8) ? 3 : 0;
        }

        public Dictionary<string, LuaValue> ParseChunk()
        {
            var globals = new Dictionary<string, LuaValue>(StringComparer.Ordinal);
            while (true)
            {
                SkipTrivia();
                if (_i >= _s.Length) return globals;
                var name = ReadName();
                SkipTrivia();
                Expect((byte)'=');
                globals[name] = ParseValue();
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == (byte)';') _i++;
            }
        }

        private LuaValue ParseValue()
        {
            SkipTrivia();
            if (_i >= _s.Length) throw Error("expected a value");
            byte c = _s[_i];
            return c switch
            {
                (byte)'{' => LuaValue.From(ParseTable()),
                (byte)'"' or (byte)'\'' => LuaValue.From(ReadString(c)),
                (byte)'-' or (byte)'.' or (>= (byte)'0' and <= (byte)'9') => LuaValue.From(ReadNumber()),
                _ => ReadKeywordValue(),
            };
        }

        private LuaValue ReadKeywordValue()
        {
            var word = ReadName();
            return word switch
            {
                "true" => LuaValue.From(true),
                "false" => LuaValue.From(false),
                "nil" => LuaValue.Nil,
                _ => throw Error($"unexpected '{word}'"),
            };
        }

        private LuaTable ParseTable()
        {
            if (++_depth > MaxDepth) throw Error("tables nested too deeply");
            _i++; // '{'
            var table = new LuaTable();
            while (true)
            {
                SkipTrivia();
                if (_i >= _s.Length) throw Error("unterminated table");
                byte c = _s[_i];
                if (c == (byte)'}') { _i++; break; }
                if (c == (byte)'[')
                {
                    _i++;
                    var key = ParseValue();
                    SkipTrivia();
                    Expect((byte)']');
                    SkipTrivia();
                    Expect((byte)'=');
                    table.Set(key, ParseValue());
                }
                else if (IsNameStart(c) && NameIsFollowedByAssignment())
                {
                    var name = ReadName();
                    SkipTrivia();
                    Expect((byte)'=');
                    table.Fields[name] = ParseValue();
                }
                else
                {
                    table.Array.Add(ParseValue());
                }
                SkipTrivia();
                if (_i >= _s.Length) throw Error("unterminated table");
                c = _s[_i];
                if (c == (byte)',' || c == (byte)';') { _i++; continue; }
                if (c == (byte)'}') { _i++; break; }
                throw Error("expected ',' or '}'");
            }
            _depth--;
            return table;
        }

        private bool NameIsFollowedByAssignment()
        {
            int j = _i;
            while (j < _s.Length && IsNamePart(_s[j])) j++;
            while (j < _s.Length && IsSpace(_s[j])) j++;
            return j < _s.Length && _s[j] == (byte)'=' && (j + 1 >= _s.Length || _s[j + 1] != (byte)'=');
        }

        private string ReadName()
        {
            int start = _i;
            if (_i >= _s.Length || !IsNameStart(_s[_i])) throw Error("expected a name");
            while (_i < _s.Length && IsNamePart(_s[_i])) _i++;
            return Encoding.UTF8.GetString(_s[start.._i]);
        }

        private double ReadNumber()
        {
            int start = _i;
            bool negative = _s[_i] == (byte)'-';
            if (negative) _i++;
            var rest = _s[_i..];
            if (rest.StartsWith("inf"u8)) { _i += 3; return negative ? double.NegativeInfinity : double.PositiveInfinity; }
            if (rest.StartsWith("nan"u8)) { _i += 3; return double.NaN; }
            if (rest.StartsWith("0x"u8) || rest.StartsWith("0X"u8))
            {
                _i += 2;
                int hexStart = _i;
                while (_i < _s.Length && char.IsAsciiHexDigit((char)_s[_i])) _i++;
                if (!long.TryParse(_s[hexStart.._i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long hex))
                    throw Error("bad hex number");
                return negative ? -hex : hex;
            }
            while (_i < _s.Length)
            {
                byte c = _s[_i];
                bool exponentSign = (c == (byte)'+' || c == (byte)'-') && (_s[_i - 1] | 0x20) == (byte)'e';
                if (char.IsAsciiDigit((char)c) || c == (byte)'.' || (c | 0x20) == (byte)'e' || exponentSign) _i++;
                else break;
            }
            if (!double.TryParse(_s[start.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                throw Error("bad number");
            return value;
        }

        private string ReadString(byte quote)
        {
            _i++;
            var rest = _s[_i..];
            int stop = rest.IndexOfAny(StringStops);
            while (stop >= 0 && rest[stop] != quote && rest[stop] != (byte)'\\' && rest[stop] != (byte)'\n')
            {
                // The other quote character: keep scanning.
                int next = rest[(stop + 1)..].IndexOfAny(StringStops);
                stop = next < 0 ? -1 : stop + 1 + next;
            }
            if (stop < 0) throw Error("unterminated string");
            if (rest[stop] == quote)
            {
                _i += stop + 1;
                return Encoding.UTF8.GetString(rest[..stop]);
            }
            return ReadEscapedString(quote);
        }

        private string ReadEscapedString(byte quote)
        {
            var buffer = new ArrayBufferWriter<byte>(64);
            while (true)
            {
                if (_i >= _s.Length) throw Error("unterminated string");
                byte c = _s[_i++];
                if (c == quote) return Encoding.UTF8.GetString(buffer.WrittenSpan);
                if (c == (byte)'\n') throw Error("newline in string");
                if (c != (byte)'\\') { Append(buffer, c); continue; }
                if (_i >= _s.Length) throw Error("unterminated escape");
                byte e = _s[_i++];
                switch (e)
                {
                    case (byte)'n': Append(buffer, (byte)'\n'); break;
                    case (byte)'t': Append(buffer, (byte)'\t'); break;
                    case (byte)'r': Append(buffer, (byte)'\r'); break;
                    case (byte)'a': Append(buffer, 7); break;
                    case (byte)'b': Append(buffer, 8); break;
                    case (byte)'f': Append(buffer, 12); break;
                    case (byte)'v': Append(buffer, 11); break;
                    case (byte)'\n': Append(buffer, (byte)'\n'); break;
                    case (byte)'\r':
                        Append(buffer, (byte)'\n');
                        if (_i < _s.Length && _s[_i] == (byte)'\n') _i++;
                        break;
                    case (byte)'x':
                        if (_i + 2 > _s.Length || !byte.TryParse(_s.Slice(_i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte hex))
                            throw Error("bad \\x escape");
                        Append(buffer, hex);
                        _i += 2;
                        break;
                    case (byte)'z':
                        while (_i < _s.Length && IsSpace(_s[_i])) _i++;
                        break;
                    case >= (byte)'0' and <= (byte)'9':
                        int code = e - '0';
                        for (int n = 0; n < 2 && _i < _s.Length && char.IsAsciiDigit((char)_s[_i]); n++)
                            code = code * 10 + (_s[_i++] - '0');
                        if (code > 255) throw Error("decimal escape too large");
                        Append(buffer, (byte)code);
                        break;
                    default: Append(buffer, e); break; // \\ \" \' and anything else literal
                }
            }
        }

        private static void Append(ArrayBufferWriter<byte> buffer, byte value)
        {
            buffer.GetSpan(1)[0] = value;
            buffer.Advance(1);
        }

        private void SkipTrivia()
        {
            while (_i < _s.Length)
            {
                byte c = _s[_i];
                if (IsSpace(c)) { _i++; continue; }
                if (c == (byte)'-' && _i + 1 < _s.Length && _s[_i + 1] == (byte)'-')
                {
                    _i += 2;
                    if (_s[_i..].StartsWith("[["u8))
                    {
                        int end = _s[_i..].IndexOf("]]"u8);
                        _i = end < 0 ? _s.Length : _i + end + 2;
                    }
                    else
                    {
                        int end = _s[_i..].IndexOf((byte)'\n');
                        _i = end < 0 ? _s.Length : _i + end + 1;
                    }
                    continue;
                }
                break;
            }
        }

        private void Expect(byte c)
        {
            if (_i >= _s.Length || _s[_i] != c) throw Error($"expected '{(char)c}'");
            _i++;
        }

        private readonly FormatException Error(string message)
        {
            int line = 1;
            foreach (byte b in _s[..Math.Min(_i, _s.Length)]) if (b == (byte)'\n') line++;
            return new FormatException($"SavedVariables line {line}: {message}");
        }

        private static bool IsSpace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
        private static bool IsNameStart(byte c) => char.IsAsciiLetter((char)c) || c == (byte)'_';
        private static bool IsNamePart(byte c) => char.IsAsciiLetterOrDigit((char)c) || c == (byte)'_';
    }
}
