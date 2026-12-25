using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Skypro.Core.Common
{
    public static class SimpleJson
    {
        public static object Parse(string json)
        {
            if (json == null)
            {
                throw new FormatException("JSON input is null");
            }
            Parser p = new Parser(json);
            object value = p.ParseValue();
            p.SkipWhitespace();
            if (!p.IsEnd)
            {
                throw new FormatException("Unexpected trailing characters in JSON at index " + p.Index);
            }
            return value;
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            object value = Parse(json);
            Dictionary<string, object> obj = value as Dictionary<string, object>;
            if (obj == null)
            {
                throw new FormatException("Expected JSON object");
            }
            return obj;
        }

        public static string Serialize(object value)
        {
            StringBuilder sb = new StringBuilder(128);
            WriteValue(sb, value);
            return sb.ToString();
        }

        public static string GetString(Dictionary<string, object> dict, string key, string defaultValue)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val is string)
            {
                return (string)val;
            }
            return defaultValue;
        }

        public static bool TryGetBool(Dictionary<string, object> dict, string key, out bool result)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val is bool)
            {
                result = (bool)val;
                return true;
            }
            result = false;
            return false;
        }

        public static bool TryGetDouble(Dictionary<string, object> dict, string key, out double result)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val))
            {
                if (val is double)
                {
                    result = (double)val;
                    return true;
                }
                if (val is long)
                {
                    result = (long)val;
                    return true;
                }
                if (val is int)
                {
                    result = (int)val;
                    return true;
                }
            }
            result = 0.0;
            return false;
        }

        public static bool TryGetLong(Dictionary<string, object> dict, string key, out long result)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val))
            {
                if (val is long)
                {
                    result = (long)val;
                    return true;
                }
                if (val is int)
                {
                    result = (int)val;
                    return true;
                }
                if (val is double)
                {
                    double d = (double)val;
                    if (!double.IsNaN(d) && !double.IsInfinity(d) && d == Math.Floor(d) && d >= long.MinValue && d <= long.MaxValue)
                    {
                        result = (long)d;
                        return true;
                    }
                }
            }
            result = 0L;
            return false;
        }

        private static void WriteValue(StringBuilder sb, object value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            string s = value as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }
            if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
                return;
            }
            if (value is byte)
            {
                sb.Append(((byte)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is sbyte)
            {
                sb.Append(((sbyte)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is short)
            {
                sb.Append(((short)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is ushort)
            {
                sb.Append(((ushort)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is int)
            {
                sb.Append(((int)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is uint)
            {
                sb.Append(((uint)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is long)
            {
                sb.Append(((long)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is ulong)
            {
                sb.Append(((ulong)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is double)
            {
                double d = (double)value;
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    sb.Append("null");
                }
                else
                {
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                }
                return;
            }
            if (value is float)
            {
                float f = (float)value;
                if (float.IsNaN(f) || float.IsInfinity(f))
                {
                    sb.Append("null");
                }
                else
                {
                    sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                }
                return;
            }
            IDictionary dict = value as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    WriteValue(sb, entry.Value);
                }
                sb.Append('}');
                return;
            }
            IEnumerable seq = value as IEnumerable;
            if (seq != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in seq)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }
            WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public int Index
            {
                get { return _i; }
            }

            public bool IsEnd
            {
                get { return _i >= _s.Length; }
            }

            public Parser(string s)
            {
                _s = s;
                _i = 0;
            }

            public void SkipWhitespace()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    {
                        _i++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            public object ParseValue()
            {
                SkipWhitespace();
                if (IsEnd)
                {
                    throw new FormatException("Unexpected end of JSON");
                }
                char c = _s[_i];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't') return ParseLiteral("true", true);
                if (c == 'f') return ParseLiteral("false", false);
                if (c == 'n') return ParseLiteral("null", null);
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                throw new FormatException("Unexpected character '" + c + "' at index " + _i);
            }

            private Dictionary<string, object> ParseObject()
            {
                _i++; // '{'
                Dictionary<string, object> dict = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!IsEnd && _s[_i] == '}')
                {
                    _i++;
                    return dict;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (IsEnd || _s[_i] != '"')
                    {
                        throw new FormatException("Expected string key at index " + _i);
                    }
                    string key = ParseString();
                    SkipWhitespace();
                    if (IsEnd || _s[_i] != ':')
                    {
                        throw new FormatException("Expected ':' at index " + _i);
                    }
                    _i++;
                    object val = ParseValue();
                    dict[key] = val;
                    SkipWhitespace();
                    if (IsEnd)
                    {
                        throw new FormatException("Unterminated JSON object");
                    }
                    if (_s[_i] == '}')
                    {
                        _i++;
                        return dict;
                    }
                    if (_s[_i] != ',')
                    {
                        throw new FormatException("Expected ',' or '}' at index " + _i);
                    }
                    _i++;
                }
            }

            private List<object> ParseArray()
            {
                _i++; // '['
                List<object> list = new List<object>();
                SkipWhitespace();
                if (!IsEnd && _s[_i] == ']')
                {
                    _i++;
                    return list;
                }
                while (true)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();
                    if (IsEnd)
                    {
                        throw new FormatException("Unterminated JSON array");
                    }
                    if (_s[_i] == ']')
                    {
                        _i++;
                        return list;
                    }
                    if (_s[_i] != ',')
                    {
                        throw new FormatException("Expected ',' or ']' at index " + _i);
                    }
                    _i++;
                }
            }

            private string ParseString()
            {
                _i++; // '"'
                StringBuilder sb = new StringBuilder();
                while (!IsEnd)
                {
                    char c = _s[_i++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }
                    if (c == '\\')
                    {
                        if (IsEnd)
                        {
                            throw new FormatException("Unterminated escape sequence");
                        }
                        char esc = _s[_i++];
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
                                if (_i + 4 > _s.Length)
                                {
                                    throw new FormatException("Invalid unicode escape");
                                }
                                string hex = _s.Substring(_i, 4);
                                int code = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                                sb.Append((char)code);
                                _i += 4;
                                break;
                            default:
                                throw new FormatException("Invalid escape '\\" + esc + "'");
                        }
                    }
                    else if (c < 0x20)
                    {
                        throw new FormatException("Unescaped control character in string");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated JSON string");
            }

            private object ParseLiteral(string literal, object value)
            {
                if (_i + literal.Length > _s.Length || string.Compare(_s, _i, literal, 0, literal.Length, StringComparison.Ordinal) != 0)
                {
                    throw new FormatException("Expected '" + literal + "' at index " + _i);
                }
                _i += literal.Length;
                return value;
            }

            private object ParseNumber()
            {
                int start = _i;
                if (_s[_i] == '-')
                {
                    _i++;
                }
                if (IsEnd || !char.IsDigit(_s[_i]))
                {
                    throw new FormatException("Invalid number at index " + start);
                }
                if (_s[_i] == '0')
                {
                    _i++;
                }
                else
                {
                    while (!IsEnd && char.IsDigit(_s[_i])) _i++;
                }
                bool isFloat = false;
                if (!IsEnd && _s[_i] == '.')
                {
                    isFloat = true;
                    _i++;
                    if (IsEnd || !char.IsDigit(_s[_i]))
                    {
                        throw new FormatException("Invalid fractional number at index " + start);
                    }
                    while (!IsEnd && char.IsDigit(_s[_i])) _i++;
                }
                if (!IsEnd && (_s[_i] == 'e' || _s[_i] == 'E'))
                {
                    isFloat = true;
                    _i++;
                    if (!IsEnd && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                    if (IsEnd || !char.IsDigit(_s[_i]))
                    {
                        throw new FormatException("Invalid exponent at index " + start);
                    }
                    while (!IsEnd && char.IsDigit(_s[_i])) _i++;
                }
                string token = _s.Substring(start, _i - start);
                if (!isFloat)
                {
                    long lval;
                    if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lval))
                    {
                        return lval;
                    }
                }
                return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }
}
