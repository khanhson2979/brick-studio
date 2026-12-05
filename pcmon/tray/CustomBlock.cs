// Custom block: one block on the Brick filled from the user's own source of numbers.
//
// The user describes it in %APPDATA%\BrickStudio\custom-block.json (see custom-block.example.json in the repository):
// an address that answers with JSON, which value is the big number, and a few label/value rows. This file does one
// GET at the chosen pace, picks those values out by path, formats them and hands them to the agent as plain text.
// Read-only by design: nothing in the answer is executed, nothing is sent except the request (plus the headers the
// user listed), and neither the answer nor the headers are ever written to a log or shown in the window.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static class CustomBlock
{
    public static string ConfigPath { get { return Path.Combine(Paths.ConfigDir, "custom-block.json"); } }

    class Row { public string Label = "", Path = "", Format = ""; }
    class Setup
    {
        public string Title = "CUSTOM", Subtitle = "", Url = "", ValuePath = "", Unit = "", UpdatedPath = "";
        public int Decimals, Every = 300, StaleMinutes;
        public bool UnitBefore, Enabled = true;
        public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
        public List<Row> Rows = new List<Row>();
    }
    // what the last good answer held
    class Reading { public bool HasValue; public double Value; public List<string> Rows = new List<string>(); public DateTime At; public double SourceEpoch = -1; }

    static readonly object gate = new object();
    static Setup setup; static string setupError = ""; static DateTime setupStamp = DateTime.MinValue; static bool setupSeen;
    static Reading last; static string lastError = ""; static DateTime nextFetch = DateTime.MinValue;
    static Thread worker; static volatile bool stop;

    // ---- for the rest of the program ---------------------------------------------------------------------
    public static void Start()
    {
        if (worker != null) return;
        worker = new Thread(Loop); worker.IsBackground = true; worker.Start();
    }
    public static void Stop() { stop = true; }

    // the tokens for the telemetry line ("" = the block is not set up)
    public static string Fragment()
    {
        lock (gate) { return Build(DateTime.UtcNow); }
    }

    // one sentence for the Settings page
    public static string Status()
    {
        lock (gate)
        {
            if (setup == null && !setupSeen && File.Exists(ConfigPath)) return "Reading the setup...";      // the first look at the file is a moment away
            if (setup == null) return setupError.Length > 0 ? "Setup problem: " + setupError : "Not set up yet.";
            if (!setup.Enabled) return "Switched off.";
            string t = "\"" + setup.Title + "\", asked every " + Span(setup.Every) + ". ";
            if (last != null) t += "Last answer " + Span((DateTime.UtcNow - last.At).TotalSeconds) + " ago." + (lastError.Length > 0 ? "  Since then: " + lastError + "." : "");
            else t += lastError.Length > 0 ? Cap(lastError) + "." : "Waiting for the first answer.";
            return t;
        }
    }

    // ---- the setup page in Brick Studio ----------------------------------------------------------------------
    public class Edit
    {
        public bool Enabled = true, UnitBefore;
        public string Title = "CUSTOM", Subtitle = "", Url = "", ValuePath = "", Unit = "";
        public int Decimals, Every = 300;
        public string[] RowLabel = { "", "", "", "", "" }, RowPath = { "", "", "", "", "" }, RowFormat = { "", "", "", "", "" };
    }
    static IDictionary<string, object> ReadFile()
    {
        try { return File.Exists(ConfigPath) ? new JavaScriptSerializer().DeserializeObject(File.ReadAllText(ConfigPath, Encoding.UTF8)) as IDictionary<string, object> : null; } catch { return null; }
    }
    public static Edit LoadEdit()
    {
        Edit e = new Edit();
        IDictionary<string, object> d = ReadFile();
        if (d == null) return e;
        object en; if (d.TryGetValue("enabled", out en) && en is bool) e.Enabled = (bool)en;
        e.Title = Str(d, "title", "CUSTOM"); e.Subtitle = Str(d, "subtitle", ""); e.Url = Str(d, "url", ""); e.Every = Math.Max(30, Math.Min(86400, Int(d, "every_seconds", 300)));
        IDictionary<string, object> v = Obj(d, "value");
        if (v != null) { e.ValuePath = Str(v, "path", ""); e.Decimals = Math.Max(0, Math.Min(2, Int(v, "decimals", 0))); e.Unit = Str(v, "unit", ""); e.UnitBefore = Bool(v, "unit_before"); }
        object rows; IList list = d.TryGetValue("rows", out rows) ? rows as IList : null;
        int n = 0;
        if (list != null)
            foreach (object o in list)
            {
                IDictionary<string, object> r = o as IDictionary<string, object>;
                if (r == null || n >= 5) continue;
                e.RowLabel[n] = Str(r, "label", ""); e.RowPath[n] = Str(r, "path", ""); e.RowFormat[n] = Str(r, "format", ""); n++;
            }
        return e;
    }
    // Writes the setup file. Keys this page does not show (request headers, the "updated" check) are kept as they are.
    // Returns null, or a sentence saying what is wrong.
    public static string SaveEdit(Edit e)
    {
        Uri u;
        if (e.Enabled && (!Uri.TryCreate((e.Url ?? "").Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https"))) return "The address must start with http:// or https://";
        bool anyRow = false; for (int i = 0; i < 5; i++) if (e.RowLabel[i].Trim().Length > 0 && e.RowPath[i].Trim().Length > 0) anyRow = true;
        if (e.Enabled && e.ValuePath.Trim().Length == 0 && !anyRow) return "Nothing to show yet: give the big number's path, or at least one row with a label and a path.";
        Dictionary<string, object> d = new Dictionary<string, object>();
        IDictionary<string, object> old = ReadFile();
        if (old != null) foreach (KeyValuePair<string, object> kv in old) d[kv.Key] = kv.Value;
        d["enabled"] = e.Enabled; d["title"] = e.Title.Trim(); d["subtitle"] = e.Subtitle.Trim(); d["url"] = (e.Url ?? "").Trim(); d["every_seconds"] = e.Every;
        Dictionary<string, object> v = new Dictionary<string, object>();
        v["path"] = e.ValuePath.Trim(); v["decimals"] = e.Decimals; v["unit"] = e.Unit.Trim(); v["unit_before"] = e.UnitBefore;
        d["value"] = v;
        List<object> rows = new List<object>();
        for (int i = 0; i < 5; i++)
        {
            if (e.RowLabel[i].Trim().Length == 0 || e.RowPath[i].Trim().Length == 0) continue;
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["label"] = e.RowLabel[i].Trim(); r["path"] = e.RowPath[i].Trim(); r["format"] = e.RowFormat[i].Trim();
            rows.Add(r);
        }
        d["rows"] = rows;
        try
        {
            StringBuilder b = new StringBuilder(); WriteJson(b, d, 0); b.Append("\r\n");
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(ConfigPath, b.ToString(), new UTF8Encoding(false));
            return null;
        }
        catch (Exception x) { return "Could not save: " + x.Message; }
    }
    static void WriteJson(StringBuilder b, object o, int depth)
    {
        string pad = new string(' ', depth * 2), pad2 = new string(' ', depth * 2 + 2);
        IDictionary<string, object> d = o as IDictionary<string, object>;
        if (d != null)
        {
            if (d.Count == 0) { b.Append("{ }"); return; }
            b.Append("{\r\n"); int i = 0;
            foreach (KeyValuePair<string, object> kv in d) { b.Append(pad2).Append(Quote(kv.Key)).Append(": "); WriteJson(b, kv.Value, depth + 1); b.Append(++i < d.Count ? ",\r\n" : "\r\n"); }
            b.Append(pad).Append('}'); return;
        }
        if (!(o is string) && o is IEnumerable)
        {
            List<object> items = new List<object>(); foreach (object x in (IEnumerable)o) items.Add(x);
            if (items.Count == 0) { b.Append("[ ]"); return; }
            b.Append("[\r\n");
            for (int i = 0; i < items.Count; i++) { b.Append(pad2); WriteJson(b, items[i], depth + 1); b.Append(i + 1 < items.Count ? ",\r\n" : "\r\n"); }
            b.Append(pad).Append(']'); return;
        }
        if (o == null) b.Append("null");
        else if (o is bool) b.Append((bool)o ? "true" : "false");
        else if (o is string) b.Append(Quote((string)o));
        else b.Append(Convert.ToString(o, CultureInfo.InvariantCulture));
    }
    static string Quote(string s)
    {
        StringBuilder b = new StringBuilder("\"");
        foreach (char ch in s) { if (ch == '"' || ch == '\\') b.Append('\\').Append(ch); else if (ch < 32) b.Append("\\u").Append(((int)ch).ToString("x4")); else b.Append(ch); }
        return b.Append('"').ToString();
    }
    // the last answer in words, for the setup page ("" = none yet)
    public static string Preview()
    {
        lock (gate)
        {
            if (setup == null || !setup.Enabled || last == null) return "";
            List<string> parts = new List<string>();
            if (setup.ValuePath.Length > 0)
            {
                string n = last.HasValue ? last.Value.ToString("F" + setup.Decimals, CultureInfo.InvariantCulture) : "--";
                parts.Add("Big number: " + (setup.UnitBefore ? setup.Unit + n : n + (setup.Unit.Length > 0 ? " " + setup.Unit : "")));
            }
            for (int i = 0; i < setup.Rows.Count && i < last.Rows.Count; i++) parts.Add(setup.Rows[i].Label + ": " + last.Rows[i]);
            return string.Join("     ", parts.ToArray());
        }
    }

    // BrickStudio.exe --custom-block-test <setup.json> : one request, then what would be sent to the Brick
    public static string Test(string file)
    {
        string err; Setup s = Parse(File.ReadAllText(file, Encoding.UTF8), out err);
        if (s == null) return "setup: " + err;
        lock (gate) { setup = s; setupError = ""; last = null; lastError = ""; }
        Fetch(s);
        lock (gate) { return "status: " + Status() + "\r\nfragment:" + Build(DateTime.UtcNow); }
    }

    // ---- worker ------------------------------------------------------------------------------------------
    static void Loop()
    {
        try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        while (!stop)
        {
            try
            {
                Reload();
                Setup s; bool due;
                lock (gate) { s = setup; due = s != null && s.Enabled && DateTime.UtcNow >= nextFetch; if (due) nextFetch = DateTime.UtcNow.AddSeconds(s.Every); }
                if (due) Fetch(s);
            }
            catch { }
            for (int i = 0; i < 20 && !stop; i++) Thread.Sleep(100);
        }
    }

    // the setup file is read again whenever it changes, so editing it needs no restart
    static void Reload()
    {
        string f = ConfigPath;
        if (!File.Exists(f))
        {
            lock (gate) { if (setupSeen) { setup = null; setupError = ""; last = null; lastError = ""; setupSeen = false; setupStamp = DateTime.MinValue; } }
            return;
        }
        DateTime stamp = File.GetLastWriteTimeUtc(f);
        lock (gate) { if (setupSeen && stamp == setupStamp) return; }
        string err; Setup s = null;
        try { s = Parse(File.ReadAllText(f, Encoding.UTF8), out err); } catch (Exception) { err = "the setup file could not be read"; }   // no system text: it would name the folder
        lock (gate)
        {
            setupSeen = true; setupStamp = stamp; setup = s; setupError = s == null ? err : "";
            last = null; lastError = ""; nextFetch = DateTime.MinValue;
        }
    }

    static Setup Parse(string json, out string err)
    {
        err = "";
        IDictionary<string, object> d;
        try { d = new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>; }
        catch (Exception) { err = "not valid JSON"; return null; }      // the parser's own text can quote the file, a header value included
        if (d == null) { err = "the file must hold one JSON object"; return null; }
        Setup s = new Setup();
        s.Title = Str(d, "title", "CUSTOM"); s.Subtitle = Str(d, "subtitle", ""); s.Url = Str(d, "url", "");
        s.Every = Math.Max(30, Math.Min(86400, Int(d, "every_seconds", 300)));
        object en; if (d.TryGetValue("enabled", out en) && en is bool && !(bool)en) { s.Enabled = false; return s; }      // switched off: nothing else is needed
        Uri u;
        if (!Uri.TryCreate(s.Url, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) { err = "\"url\" must be an http or https address"; return null; }
        IDictionary<string, object> v = Obj(d, "value");
        if (v != null) { s.ValuePath = Str(v, "path", ""); s.Decimals = Math.Max(0, Math.Min(2, Int(v, "decimals", 0))); s.Unit = Str(v, "unit", ""); s.UnitBefore = Bool(v, "unit_before"); }
        IDictionary<string, object> up = Obj(d, "updated");
        if (up != null) { s.UpdatedPath = Str(up, "path", ""); s.StaleMinutes = Math.Max(0, Int(up, "stale_minutes", 0)); }
        IDictionary<string, object> h = Obj(d, "headers");
        if (h != null) foreach (KeyValuePair<string, object> kv in h) s.Headers.Add(new KeyValuePair<string, string>(kv.Key, Convert.ToString(kv.Value, CultureInfo.InvariantCulture)));
        object rows; IList list = d.TryGetValue("rows", out rows) ? rows as IList : null;
        if (list != null)
            foreach (object o in list)
            {
                IDictionary<string, object> r = o as IDictionary<string, object>;
                if (r == null || s.Rows.Count >= 5) continue;
                Row row = new Row(); row.Label = Str(r, "label", ""); row.Path = Str(r, "path", ""); row.Format = Str(r, "format", "");
                if (row.Label.Length > 0 && row.Path.Length > 0) s.Rows.Add(row);
            }
        if (s.ValuePath.Length == 0 && s.Rows.Count == 0) { err = "nothing to show: give \"value\" or \"rows\""; return null; }
        return s;
    }

    static void Fetch(Setup s)
    {
        string problem = ""; Reading r = null;
        try
        {
            HttpWebRequest rq = (HttpWebRequest)WebRequest.Create(s.Url);
            rq.Method = "GET"; rq.Timeout = 10000; rq.ReadWriteTimeout = 10000; rq.AllowAutoRedirect = false;
            rq.UserAgent = "BrickStudio"; rq.Accept = "application/json";
            rq.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            foreach (KeyValuePair<string, string> h in s.Headers)
            {
                if (string.Equals(h.Key, "Accept", StringComparison.OrdinalIgnoreCase)) rq.Accept = h.Value;
                else if (string.Equals(h.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) rq.UserAgent = h.Value;
                else rq.Headers[h.Key] = h.Value;
            }
            string body;
            using (HttpWebResponse rs = (HttpWebResponse)rq.GetResponse())
            using (Stream st = rs.GetResponseStream())
            {
                if ((int)rs.StatusCode != 200) throw new WebException("status " + (int)rs.StatusCode);
                MemoryStream ms = new MemoryStream(); byte[] buf = new byte[16384]; int n;
                while ((n = st.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > 2 * 1048576) throw new InvalidDataException("the answer is larger than 2 MB"); }
                body = Encoding.UTF8.GetString(ms.ToArray());
            }
            JavaScriptSerializer js = new JavaScriptSerializer(); js.MaxJsonLength = 4 * 1048576;
            object root = js.DeserializeObject(body);
            r = new Reading(); r.At = DateTime.UtcNow;
            if (s.ValuePath.Length > 0)
            {
                double v; if (Num(Pick(root, s.ValuePath), out v)) { r.HasValue = true; r.Value = v; }
            }
            foreach (Row row in s.Rows) r.Rows.Add(Show(Pick(root, row.Path), row.Format));
            if (s.UpdatedPath.Length > 0) { double e; if (Num(Pick(root, s.UpdatedPath), out e)) r.SourceEpoch = e; }
        }
        catch (WebException e)
        {
            HttpWebResponse rs = e.Response as HttpWebResponse;
            problem = rs != null ? "the source answered " + (int)rs.StatusCode : e.Status == WebExceptionStatus.NameResolutionFailure ? "the address was not found" : e.Status == WebExceptionStatus.Timeout ? "no answer in time" : "no answer from the source";
            if (rs != null) rs.Close();
        }
        catch (InvalidDataException e) { problem = e.Message; }
        catch (Exception) { problem = "the answer is not JSON"; }
        lock (gate)
        {
            if (!ReferenceEquals(s, setup)) return;          // the setup changed while this request was out
            if (r != null) { last = r; lastError = ""; } else lastError = problem;
        }
    }

    // ---- JSON paths:  a.b   list[0]   list[-1]   list[key]   list[key=value] ---------------------------------
    // [key] is the first entry of a list whose "key" is true / non-empty; [key=value] the first whose "key" equals value.
    static object Pick(object root, string path)
    {
        object cur = root;
        foreach (string seg in path.Split('.'))
        {
            if (cur == null) return null;
            string name = seg, sel = null;
            int b = seg.IndexOf('[');
            if (b >= 0 && seg.EndsWith("]")) { name = seg.Substring(0, b); sel = seg.Substring(b + 1, seg.Length - b - 2); }
            if (name.Length > 0)
            {
                IDictionary<string, object> d = cur as IDictionary<string, object>; object next;
                if (d == null || !d.TryGetValue(name, out next)) return null;
                cur = next;
            }
            if (sel == null) continue;
            IList list = cur as IList;
            if (list == null) return null;
            int idx;
            if (int.TryParse(sel, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx))
            {
                if (idx < 0) idx += list.Count;
                cur = idx >= 0 && idx < list.Count ? list[idx] : null;
                continue;
            }
            int eq = sel.IndexOf('=');
            string key = eq < 0 ? sel : sel.Substring(0, eq), want = eq < 0 ? null : sel.Substring(eq + 1);
            object found = null;
            foreach (object o in list)
            {
                IDictionary<string, object> d = o as IDictionary<string, object>; object val;
                if (d == null || !d.TryGetValue(key, out val)) continue;
                bool hit = want != null ? Convert.ToString(val, CultureInfo.InvariantCulture) == want : Truthy(val);
                if (hit) { found = o; break; }
            }
            cur = found;
        }
        return cur;
    }
    static bool Truthy(object o)
    {
        if (o == null) return false;
        if (o is bool) return (bool)o;
        if (o is string) return ((string)o).Length > 0;
        double v; return !Num(o, out v) || v != 0;
    }
    static bool Num(object o, out double v)
    {
        v = 0;
        if (o == null || o is bool) return false;
        if (o is string) return double.TryParse((string)o, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        try { v = Convert.ToDouble(o, CultureInfo.InvariantCulture); return !double.IsNaN(v) && !double.IsInfinity(v); } catch { return false; }
    }
    // a row's text: numbers through the row's .NET format string ("$0.00", "#,0", "0.0 kWh"), other values as they are
    static string Show(object o, string format)
    {
        if (o == null || o is IList || o is IDictionary<string, object>) return "--";
        if (o is bool) return (bool)o ? "yes" : "no";
        double v;
        if (Num(o, out v))
        {
            try { return v.ToString(format.Length > 0 ? format : "0.##", CultureInfo.InvariantCulture); } catch { return v.ToString("0.##", CultureInfo.InvariantCulture); }
        }
        return Convert.ToString(o, CultureInfo.InvariantCulture);
    }

    // ---- the telemetry tokens --------------------------------------------------------------------------------
    // Spaces travel as "_" (the Brick turns them back); anything outside printable ASCII becomes "?".
    static string Tok(string s, int max)
    {
        StringBuilder b = new StringBuilder();
        foreach (char ch in (s ?? "").Trim()) { if (b.Length >= max) break; b.Append(ch == ' ' || ch == '_' ? '_' : ch > 32 && ch < 127 ? ch : '?'); }
        return b.ToString();
    }
    static void Add(StringBuilder b, string key, string val, int max) { string t = Tok(val, max); if (t.Length > 0) b.Append(' ').Append(key).Append('=').Append(t); }

    static string Build(DateTime now)
    {
        Setup s = setup;
        StringBuilder b = new StringBuilder();
        if (s == null)
        {
            if (setupError.Length == 0) return "";
            Add(b, "xt", "CUSTOM", 19); Add(b, "xn", "The setup file on the PC has a mistake", 43);
            return b.ToString();
        }
        if (!s.Enabled) return "";
        Add(b, "xt", s.Title, 19);
        Reading r = last;
        // an answer older than a day is no longer shown as if it were current
        if (r != null && (now - r.At).TotalHours >= 24) r = null;
        if (r == null)
        {
            Add(b, "xs", s.Subtitle, 27);
            Add(b, "xn", lastError.Length > 0 ? Cap(lastError) : "Waiting for the first answer", 43);
            return b.ToString();
        }
        // the subtitle gives way to a warning when the numbers are not fresh
        string sub = s.Subtitle;
        double late = (now - r.At).TotalSeconds;
        if (late > s.Every * 3 + 60) sub = "no update " + Span(late);
        else if (s.StaleMinutes > 0 && r.SourceEpoch > 0)
        {
            double age = (now - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds - r.SourceEpoch;
            if (age > s.StaleMinutes * 60.0) sub = "source " + Span(age) + " old";
        }
        Add(b, "xs", sub, 27);
        if (r.HasValue)
        {
            b.Append(" xv=").Append(r.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(" xd=").Append(s.Decimals);
            Add(b, "xu", s.Unit, 7);
            if (s.UnitBefore && s.Unit.Length > 0) b.Append(" xb=1");
        }
        for (int i = 0; i < s.Rows.Count && i < r.Rows.Count; i++)
        {
            string label = Tok(s.Rows[i].Label.Replace(':', ' '), 19), val = Tok(r.Rows[i], 23);
            if (label.Length > 0 && val.Length > 0) b.Append(" xr=").Append(label).Append(':').Append(val);
        }
        return b.ToString();
    }

    static string Cap(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }
    static string Span(double seconds)
    {
        if (seconds < 90) return Math.Max(1, (int)Math.Round(seconds)) + " s";
        if (seconds < 5400) return (int)Math.Round(seconds / 60) + " min";
        return (int)Math.Round(seconds / 3600) + " h";
    }

    // ---- small readers for the setup object ------------------------------------------------------------------
    static string Str(IDictionary<string, object> d, string k, string def) { object o; return d.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture).Trim() : def; }
    static int Int(IDictionary<string, object> d, string k, int def) { object o; double v; return d.TryGetValue(k, out o) && Num(o, out v) ? (int)v : def; }
    static bool Bool(IDictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o is bool && (bool)o; }
    static IDictionary<string, object> Obj(IDictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) ? o as IDictionary<string, object> : null; }
}
