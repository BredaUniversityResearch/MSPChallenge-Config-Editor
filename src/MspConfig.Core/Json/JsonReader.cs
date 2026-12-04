using System.Text;

namespace MspConfig.Core.Json;

public sealed class JsonParseException(string message, int line, int column) : Exception($"{message} (line {line}, column {column})")
{
    public int Line { get; } = line;
    public int Column { get; } = column;
}

public sealed class ParseResult(JObject root, IReadOnlyList<string> warnings)
{
    public JObject Root { get; } = root;
    public IReadOnlyList<string> Warnings { get; } = warnings;
}

/// <summary>
/// Strict JSON reader: keeps raw number text and key order, ordinal keys. A duplicate key keeps the first position and
/// the last value, like PHP's json_decode into stdClass, and adds a warning.
/// </summary>
public sealed class JsonReader
{
    private const int MaxDepth = 512;
    private readonly string _s;
    private int _i;
    private readonly List<string> _warnings = new();

    private JsonReader(string s) { _s = s; }

    public static ParseResult Parse(string text)
    {
        if (text.StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal))
            throw new JsonParseException("This is a Git LFS pointer file, not the real file", 1, 1);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var r = new JsonReader(text);
        r.Ws();
        if (r._i >= text.Length) throw r.Fail("Empty file");
        if (text[r._i] != '{') throw r.Fail("The top level must be an object");
        var root = (JObject)r.Value(0);
        r.Ws();
        if (r._i < text.Length) throw r.Fail("Unexpected text after the JSON value");
        return new ParseResult(root, r._warnings);
    }

    public static ParseResult Parse(byte[] utf8) => Parse(new UTF8Encoding(false, true).GetString(utf8));

    private JsonParseException Fail(string msg)
    {
        int line = 1, col = 1;
        for (var k = 0; k < _i && k < _s.Length; k++)
        {
            if (_s[k] == '\n') { line++; col = 1; } else col++;
        }
        return new JsonParseException(msg, line, col);
    }

    private void Ws()
    {
        while (_i < _s.Length && _s[_i] is ' ' or '\t' or '\n' or '\r') _i++;
    }

    private JNode Value(int depth)
    {
        if (depth > MaxDepth) throw Fail("Nesting is too deep");
        if (_i >= _s.Length) throw Fail("Unexpected end of file");
        var c = _s[_i];
        switch (c)
        {
            case '{': return Obj(depth);
            case '[': return Arr(depth);
            case '"': return new JString(Str());
            case 't': Lit("true"); return new JBool(true);
            case 'f': Lit("false"); return new JBool(false);
            case 'n': Lit("null"); return JNull.Create();
            default:
                if (c == '-' || (c >= '0' && c <= '9')) return Num();
                throw Fail($"Unexpected character '{c}'");
        }
    }

    private void Lit(string w)
    {
        if (string.CompareOrdinal(_s, _i, w, 0, w.Length) != 0) throw Fail("Invalid value");
        _i += w.Length;
    }

    private JNode Num()
    {
        var st = _i;
        if (_s[_i] == '-') _i++;
        if (_i >= _s.Length) throw Fail("Invalid number");
        if (_s[_i] == '0') _i++;
        else if (_s[_i] is >= '1' and <= '9') while (_i < _s.Length && char.IsAsciiDigit(_s[_i])) _i++;
        else throw Fail("Invalid number");
        if (_i < _s.Length && _s[_i] == '.')
        {
            _i++;
            var d = _i;
            while (_i < _s.Length && char.IsAsciiDigit(_s[_i])) _i++;
            if (d == _i) throw Fail("Invalid number");
        }
        if (_i < _s.Length && _s[_i] is 'e' or 'E')
        {
            _i++;
            if (_i < _s.Length && _s[_i] is '+' or '-') _i++;
            var d = _i;
            while (_i < _s.Length && char.IsAsciiDigit(_s[_i])) _i++;
            if (d == _i) throw Fail("Invalid number");
        }
        return new JNumber(_s[st.._i]);
    }

    private string Str()
    {
        _i++; // opening quote
        var sb = new StringBuilder();
        while (true)
        {
            if (_i >= _s.Length) throw Fail("Unterminated string");
            var c = _s[_i++];
            if (c == '"') return sb.ToString();
            if (c < 0x20) { _i--; throw Fail("Control character in string"); }
            if (c != '\\') { sb.Append(c); continue; }
            if (_i >= _s.Length) throw Fail("Unterminated string");
            var e = _s[_i++];
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (_i + 4 > _s.Length || !ushort.TryParse(_s.AsSpan(_i, 4), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var cp))
                        throw Fail("Invalid \\u escape");
                    sb.Append((char)cp);
                    _i += 4;
                    break;
                default: _i--; throw Fail("Invalid escape");
            }
        }
    }

    private JObject Obj(int depth)
    {
        _i++;
        var o = new JObject();
        Ws();
        if (_i < _s.Length && _s[_i] == '}') { _i++; return o; }
        while (true)
        {
            Ws();
            if (_i >= _s.Length || _s[_i] != '"') throw Fail("Expected a key");
            var key = Str();
            Ws();
            if (_i >= _s.Length || _s[_i] != ':') throw Fail("Expected ':'");
            _i++;
            Ws();
            var v = Value(depth + 1);
            if (o.Has(key)) _warnings.Add($"Duplicate key \"{key}\": the last value is used");
            o.Set(key, v);
            Ws();
            if (_i >= _s.Length) throw Fail("Unexpected end of file");
            if (_s[_i] == ',') { _i++; continue; }
            if (_s[_i] == '}') { _i++; return o; }
            throw Fail("Expected ',' or '}'");
        }
    }

    private JArray Arr(int depth)
    {
        _i++;
        var a = new JArray();
        Ws();
        if (_i < _s.Length && _s[_i] == ']') { _i++; return a; }
        while (true)
        {
            Ws();
            a.Add(Value(depth + 1));
            Ws();
            if (_i >= _s.Length) throw Fail("Unexpected end of file");
            if (_s[_i] == ',') { _i++; continue; }
            if (_s[_i] == ']') { _i++; return a; }
            throw Fail("Expected ',' or ']'");
        }
    }
}
