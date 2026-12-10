using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AV.Snap.Revit.Core.Serialization
{
    /// <summary>
    /// Minimal zero-dependency RFC 8259 JSON parser and serializer.
    /// Avoids third-party NuGet assembly conflicts inside Revit 2024 (.NET 4.8) through Revit 2027+ (.NET 10).
    /// </summary>
    public static class SimpleJson
    {
        public static object? Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            var parser = new Parser(json);
            object? value = parser.ParseValue();
            parser.SkipWhitespace();
            if (!parser.IsAtEnd)
                throw new FormatException("Unexpected trailing characters in JSON.");
            return value;
        }

        public static string Serialize(object? value, bool indented = true)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value, indented, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object? value, bool indented, int depth)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            if (value is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }

            if (value is string s)
            {
                WriteString(sb, s);
                return;
            }

            if (value is int i)
            {
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (value is long l)
            {
                sb.Append(l.ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (value is double d)
            {
                if (double.IsNaN(d) || double.IsInfinity(d))
                    throw new ArgumentException("JSON does not support NaN or Infinity values.");
                sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            if (value is float f)
            {
                if (float.IsNaN(f) || float.IsInfinity(f))
                    throw new ArgumentException("JSON does not support NaN or Infinity values.");
                sb.Append(((double)f).ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            if (value is IDictionary<string, object?> dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    if (indented)
                    {
                        sb.Append('\n');
                        sb.Append(' ', (depth + 1) * 2);
                    }
                    WriteString(sb, kv.Key);
                    sb.Append(indented ? ": " : ":");
                    WriteValue(sb, kv.Value, indented, depth + 1);
                }
                if (!first && indented)
                {
                    sb.Append('\n');
                    sb.Append(' ', depth * 2);
                }
                sb.Append('}');
                return;
            }

            if (value is System.Collections.IEnumerable seq)
            {
                sb.Append('[');
                bool first = true;
                foreach (object? item in seq)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    if (indented && (item is IDictionary<string, object?> || item is System.Collections.IList))
                    {
                        sb.Append('\n');
                        sb.Append(' ', (depth + 1) * 2);
                    }
                    else if (!first && indented)
                    {
                        sb.Append(' ');
                    }
                    WriteValue(sb, item, indented, depth + 1);
                }
                sb.Append(']');
                return;
            }

            WriteString(sb, value.ToString() ?? string.Empty);
        }

        private static void WriteString(StringBuilder sb, string value)
        {
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20)
                            sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:X4}", (int)ch);
                        else
                            sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _src;
            private int _pos;

            public Parser(string src) => _src = src;
            public bool IsAtEnd => _pos >= _src.Length;

            public void SkipWhitespace()
            {
                while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos]))
                    _pos++;
            }

            public object? ParseValue()
            {
                SkipWhitespace();
                if (IsAtEnd) throw new FormatException("Unexpected end of JSON input.");

                char ch = _src[_pos];
                if (ch == '{') return ParseObject();
                if (ch == '[') return ParseArray();
                if (ch == '"') return ParseString();
                if (ch == 't') { ExpectLiteral("true"); return true; }
                if (ch == 'f') { ExpectLiteral("false"); return false; }
                if (ch == 'n') { ExpectLiteral("null"); return null; }
                if (ch == '-' || char.IsDigit(ch)) return ParseNumber();

                throw new FormatException(string.Format(CultureInfo.InvariantCulture, "Unexpected character '{0}' at position {1}.", ch, _pos));
            }

            private Dictionary<string, object?> ParseObject()
            {
                _pos++; // '{'
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!IsAtEnd && _src[_pos] == '}')
                {
                    _pos++;
                    return dict;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (IsAtEnd || _src[_pos] != '"')
                        throw new FormatException("Expected string property name in JSON object.");
                    string key = ParseString();
                    SkipWhitespace();
                    if (IsAtEnd || _src[_pos] != ':')
                        throw new FormatException("Expected ':' after property name.");
                    _pos++;
                    object? val = ParseValue();
                    dict[key] = val;
                    SkipWhitespace();
                    if (IsAtEnd) throw new FormatException("Unterminated JSON object.");
                    if (_src[_pos] == ',') { _pos++; continue; }
                    if (_src[_pos] == '}') { _pos++; break; }
                    throw new FormatException("Expected ',' or '}' in JSON object.");
                }
                return dict;
            }

            private List<object?> ParseArray()
            {
                _pos++; // '['
                var list = new List<object?>();
                SkipWhitespace();
                if (!IsAtEnd && _src[_pos] == ']')
                {
                    _pos++;
                    return list;
                }

                while (true)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();
                    if (IsAtEnd) throw new FormatException("Unterminated JSON array.");
                    if (_src[_pos] == ',') { _pos++; continue; }
                    if (_src[_pos] == ']') { _pos++; break; }
                    throw new FormatException("Expected ',' or ']' in JSON array.");
                }
                return list;
            }

            private string ParseString()
            {
                _pos++; // '"'
                var sb = new StringBuilder();
                while (!IsAtEnd)
                {
                    char ch = _src[_pos++];
                    if (ch == '"') return sb.ToString();
                    if (ch == '\\')
                    {
                        if (IsAtEnd) throw new FormatException("Unterminated escape sequence.");
                        char esc = _src[_pos++];
                        switch (esc)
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
                                if (_pos + 4 > _src.Length) throw new FormatException("Invalid unicode escape.");
                                string hex = _src.Substring(_pos, 4);
                                _pos += 4;
                                sb.Append((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                break;
                            default:
                                throw new FormatException("Invalid escape character.");
                        }
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }
                throw new FormatException("Unterminated JSON string.");
            }

            private double ParseNumber()
            {
                int start = _pos;
                if (_src[_pos] == '-') _pos++;
                while (!IsAtEnd && char.IsDigit(_src[_pos])) _pos++;
                if (!IsAtEnd && _src[_pos] == '.')
                {
                    _pos++;
                    while (!IsAtEnd && char.IsDigit(_src[_pos])) _pos++;
                }
                if (!IsAtEnd && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                {
                    _pos++;
                    if (!IsAtEnd && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                    while (!IsAtEnd && char.IsDigit(_src[_pos])) _pos++;
                }
                string token = _src.Substring(start, _pos - start);
                return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private void ExpectLiteral(string literal)
            {
                if (_pos + literal.Length > _src.Length ||
                    !string.Equals(_src.Substring(_pos, literal.Length), literal, StringComparison.Ordinal))
                {
                    throw new FormatException("Invalid JSON literal.");
                }
                _pos += literal.Length;
            }
        }
    }
}
