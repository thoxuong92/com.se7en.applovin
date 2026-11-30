using System.Text;

namespace Unity.AppLovin
{
    /// <summary>
    /// Đọc / ghi khoá CẤP NGOÀI CÙNG của Info*.json, đúng chữ hoa thường. Không đụng tới object lồng bên trong:
    /// file Info*.json của game thường có dữ liệu riêng (vd. "data": { "max": { "sdkKey": ..., "banner": ... } })
    /// trùng tên khoá khi bỏ qua hoa thường — tìm kiểu IndexOf / regex trên cả file sẽ đọc nhầm hoặc ghi đè chúng.
    /// </summary>
    public static class AppLovinInfoJson
    {
        /// <summary>Giá trị của khoá cấp ngoài cùng đầu tiên có trong <paramref name="keys"/>; "" nếu không có.
        /// Chuỗi trả về đã bỏ escape; true / false / số trả về nguyên văn; object / mảng / null trả về "".</summary>
        public static string Get(string json, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (!Find(json, key, out int start, out int end)) continue;
                string raw = json.Substring(start, end - start);
                if (raw.Length >= 2 && raw[0] == '"') return Unescape(raw.Substring(1, raw.Length - 2));
                if (raw == "null" || raw.StartsWith("{") || raw.StartsWith("[")) return "";
                return raw;
            }
            return "";
        }

        /// <summary>Đặt "key": "value" ở cấp ngoài cùng. Có khoá (hoặc một tên cũ trong <paramref name="aliases"/>) thì
        /// thay giá trị tại chỗ; chưa có thì thêm vào trước dấu } đóng object ngoài cùng. Phần còn lại giữ nguyên từng ký tự.</summary>
        public static string Set(string json, string key, string value, params string[] aliases)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Trim()[0] != '{') json = "{\n}\n";
            string quoted = "\"" + Escape(value ?? "") + "\"";
            if (Find(json, key, out int s, out int e)) return json.Substring(0, s) + quoted + json.Substring(e);
            foreach (var a in aliases)
            {
                if (Find(json, a, out s, out e)) return json.Substring(0, s) + quoted + json.Substring(e);
            }

            int close = OuterClose(json);
            if (close < 0) throw new System.FormatException("Info*.json không phải một object JSON hợp lệ");
            string before = json.Substring(0, close).TrimEnd();
            bool hasMembers = before.Length > 0 && before[before.Length - 1] != '{';
            return before + (hasMembers ? "," : "") + "\n  \"" + Escape(key) + "\": " + quoted + "\n" + json.Substring(close);
        }

        // Tìm khoá ở độ sâu 1 (trong object ngoài cùng); start/end là vị trí giá trị của nó.
        private static bool Find(string json, string key, out int start, out int end)
        {
            start = end = -1;
            if (string.IsNullOrEmpty(json)) return false;
            int depth = 0;
            int i = 0;
            while (i < json.Length)
            {
                char c = json[i];
                if (c == '"')
                {
                    int strEnd = SkipString(json, i);
                    if (depth == 1)
                    {
                        int j = SkipWs(json, strEnd);
                        if (j < json.Length && json[j] == ':')
                        {
                            string name = Unescape(json.Substring(i + 1, strEnd - i - 2));
                            int v = SkipWs(json, j + 1);
                            int vEnd = SkipValue(json, v);
                            if (name == key)
                            {
                                start = v;
                                end = vEnd;
                                return true;
                            }
                            i = vEnd;
                            continue;
                        }
                    }
                    i = strEnd;
                    continue;
                }
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
                i++;
            }
            return false;
        }

        // Vị trí dấu } đóng object ngoài cùng.
        private static int OuterClose(string json)
        {
            int depth = 0;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"') { i = SkipString(json, i) - 1; continue; }
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']')
                {
                    depth--;
                    if (depth == 0 && c == '}') return i;
                }
            }
            return -1;
        }

        // i trỏ vào dấu " mở; trả về vị trí ngay sau dấu " đóng.
        private static int SkipString(string s, int i)
        {
            i++;
            while (i < s.Length)
            {
                if (s[i] == '\\') { i += 2; continue; }
                if (s[i] == '"') return i + 1;
                i++;
            }
            return s.Length;
        }

        private static int SkipWs(string s, int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            return i;
        }

        // i trỏ vào đầu một giá trị; trả về vị trí ngay sau giá trị đó.
        private static int SkipValue(string s, int i)
        {
            if (i >= s.Length) return i;
            char c = s[i];
            if (c == '"') return SkipString(s, i);
            if (c == '{' || c == '[')
            {
                int depth = 0;
                while (i < s.Length)
                {
                    char d = s[i];
                    if (d == '"') { i = SkipString(s, i); continue; }
                    if (d == '{' || d == '[') depth++;
                    else if (d == '}' || d == ']')
                    {
                        depth--;
                        if (depth == 0) return i + 1;
                    }
                    i++;
                }
                return i;
            }
            int j = i;
            while (j < s.Length && s[j] != ',' && s[j] != '}' && s[j] != ']' && !char.IsWhiteSpace(s[j])) j++;
            return j;
        }

        private static string Escape(string s)
        {
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 < s.Length && int.TryParse(s.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out int code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else sb.Append("\\u");
                        break;
                    default: sb.Append(n); break;
                }
            }
            return sb.ToString();
        }
    }
}
