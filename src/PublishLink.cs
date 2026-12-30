using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace DynamicIslandApp
{
    /// <summary>
    /// 「自动发布器 · AutoPublisher」联动（独立模块）。
    /// 只读对方写的 data\live.json，不跑它的引擎、不改它的配置。
    /// live.json 结构：state(run|done|idle) / done / total / current / text / version / ts
    /// </summary>
    internal sealed class PublishLink
    {
        internal static string LivePath = @"D:\自动发布器\data\live.json";

        public string State = "idle";
        public int Done, Total;
        public string Current = "";
        public string Text = "";
        public string Version = "";
        public int Fail;
        public string FailNames = "";
        public string Last = "";
        public long Ts;   // 对方写入的时间戳（毫秒）
        public DateTime At = DateTime.MinValue;
        public DateTime FinishedAt = DateTime.MinValue;

        string _raw;

        /// <summary>正在跑，但对方 90 秒没更新就当作卡死/已退出，别让胶囊永久挂在发布态</summary>
        public bool Running
        {
            get
            {
                if (State != "run") return false;
                if (Ts <= 0) return true;
                long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                return (nowMs - Ts) < 90000;
            }
        }
        /// <summary>「发布完成」只亮 8 秒，之后回到普通「最近动态」</summary>
        public bool Recent
        {
            get { return State == "done" && FinishedAt != DateTime.MinValue && (DateTime.Now - FinishedAt).TotalSeconds < 8; }
        }
        public bool Live { get { return Running || Recent; } }

        public int TotalShown { get { return Total > 0 ? Total : 1; } }
        public int DoneShown
        {
            get
            {
                int n = Running ? Done + 1 : Done;
                if (n < 0) n = 0;
                if (n > TotalShown) n = TotalShown;
                return n;
            }
        }
        public string Badge { get { return DoneShown.ToString() + "/" + TotalShown.ToString(); } }

        /// <summary>内容没变就返回 false，岛不需要重绘</summary>
        public bool Poll()
        {
            string raw;
            try
            {
                if (!File.Exists(LivePath)) return false;
                raw = File.ReadAllText(LivePath, Encoding.UTF8);
            }
            catch { return false; }
            if (raw == _raw) return false;
            _raw = raw;
            try
            {
                string st = Str(raw, "state");
                State = st.Length == 0 ? "idle" : st;
                Done = (int)Num(raw, "done");
                Total = (int)Num(raw, "total");
                Current = Str(raw, "current");
                Text = Str(raw, "text");
                Version = Str(raw, "version");
                Fail = (int)Num(raw, "fail");
                FailNames = Str(raw, "failNames");
                Last = Str(raw, "last");
                Ts = (long)Num(raw, "ts");
                At = DateTime.Now;
                if (State == "done") FinishedAt = At;
            }
            catch { }
            return true;
        }

        static double Num(string json, string key)
        {
            int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (i < 0) return 0;
            int c = json.IndexOf(':', i);
            if (c < 0) return 0;
            int p = c + 1;
            while (p < json.Length && char.IsWhiteSpace(json[p])) p++;
            int st = p;
            while (p < json.Length && (char.IsDigit(json[p]) || json[p] == '-' || json[p] == '.')) p++;
            double v;
            if (p > st && double.TryParse(json.Substring(st, p - st), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return 0;
        }

        static string Str(string json, string key)
        {
            int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (i < 0) return "";
            int c = json.IndexOf(':', i);
            if (c < 0) return "";
            int p = c + 1;
            while (p < json.Length && json[p] != '"') p++;
            if (p >= json.Length) return "";
            p++;
            StringBuilder sb = new StringBuilder();
            while (p < json.Length)
            {
                char ch = json[p];
                if (ch == '\\' && p + 1 < json.Length)
                {
                    char nx = json[p + 1];
                    if (nx == 'u' && p + 5 < json.Length)
                    {
                        int code;
                        if (int.TryParse(json.Substring(p + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            sb.Append((char)code);
                        p += 6;
                        continue;
                    }
                    if (nx == 'n') sb.Append('\n');
                    else if (nx == 't') sb.Append('\t');
                    else sb.Append(nx);
                    p += 2;
                    continue;
                }
                if (ch == '"') break;
                sb.Append(ch);
                p++;
            }
            return sb.ToString();
        }
    }
}
