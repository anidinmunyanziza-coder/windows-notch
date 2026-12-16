using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Platform.Windows.Interop;

public enum SpotKind { Calc, Convert, App, System, File, Folder, Web }

/// <summary>One Spotlight row. <see cref="Target"/> is what opens: an app id,
/// a system item key, a path, a URL or the value to copy.</summary>
public sealed record SpotResult(SpotKind Kind, string Title, string Sub, string Target);

/// <summary>
/// Spotlight's search: maths, unit conversion, apps, Atoll's system items,
/// files from the Windows search index, and a web search fallback.
/// </summary>
public static class SpotlightSearch
{
    /// <summary>Quick results that need no disk: maths, units, apps, system items.</summary>
    public static List<SpotResult> Instant(string query)
    {
        var q = query.Trim();
        var list = new List<SpotResult>();
        if (q.Length == 0) return list;

        if (Calculate(q) is { } v)
        {
            var text = Format(v);
            list.Add(new SpotResult(SpotKind.Calc, $"= {text}", "Press Enter to copy", text));
        }
        else if (Convert(q) is { } c)
        {
            list.Add(new SpotResult(SpotKind.Convert, c.Text, "Press Enter to copy", c.Value));
        }

        if (Normalize(q).Length == 0) return list;
        var apps = AppLauncher.InstalledApps()
            .Select(a => (a, score: AppLauncher.Score(Normalize(q), a.Name)))
            .Where(x => x.score >= 0.62)
            .OrderByDescending(x => x.score).ThenBy(x => x.a.Name.Length)
            .Take(5)
            .Select(x => new SpotResult(SpotKind.App, x.a.Name, "App", x.a.Id));
        list.AddRange(apps);

        foreach (var s in SystemShortcuts.All)
            if (AppLauncher.Score(Normalize(q), s.Name) >= 0.7)
                list.Add(new SpotResult(SpotKind.System, s.Name, "Windows", s.Key));
        return list;
    }

    private static string Normalize(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");

    public static SpotResult Web(string query) =>
        new(SpotKind.Web, $"Search the web for “{query.Trim()}”", "Opens your browser",
            "https://www.google.com/search?q=" + Uri.EscapeDataString(query.Trim()));

    // ------------------------------------------------------------------
    // Files (Windows search index)
    // ------------------------------------------------------------------

    /// <summary>Files and folders under your user folder whose name starts a
    /// word with the query, newest first. Empty if Windows Search is off.</summary>
    public static Task<List<SpotResult>> FilesAsync(string query, int max, CancellationToken ct) => Task.Run(() =>
    {
        var list = new List<SpotResult>();
        var q = Regex.Replace(query.Trim(), "[\"'%*\\[\\]]", " ").Trim();
        if (q.Length < 2) return list;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(4)
            .Select(w => $"\"{w}*\"");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/');
        var sql =
            $"SELECT TOP {max} System.ItemPathDisplay, System.ItemNameDisplay, System.ItemType " +
            $"FROM SystemIndex WHERE SCOPE='file:{home.Replace("'", "''")}' " +
            $"AND CONTAINS(System.FileName, '{string.Join(" AND ", words)}') " +
            "AND System.FileAttributes <> ALL BITWISE 2 " + // not hidden
            "ORDER BY System.DateModified DESC";
        try
        {
            using var conn = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            conn.Open();
            using var cmd = new OleDbCommand(sql, conn);
            using var r = cmd.ExecuteReader();
            while (r is not null && r.Read() && !ct.IsCancellationRequested)
            {
                var path = r.GetValue(0) as string;
                if (string.IsNullOrEmpty(path)) continue;
                var name = r.GetValue(1) as string ?? Path.GetFileName(path);
                var folder = Directory.Exists(path);
                var parent = Path.GetDirectoryName(path) ?? "";
                list.Add(new SpotResult(folder ? SpotKind.Folder : SpotKind.File, name, Shorten(parent), path));
            }
        }
        catch { /* search service off or query refused */ }
        return list;
    }, ct);

    private static string Shorten(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }

    // ------------------------------------------------------------------
    // Calculator
    // ------------------------------------------------------------------

    /// <summary>Evaluates "2+3*4", "(1.5^2)/3", "sqrt(16)", "15% of 80";
    /// null unless the text is a whole expression with an operator.</summary>
    public static double? Calculate(string text)
    {
        var s = text.Trim().ToLowerInvariant().Replace("×", "*").Replace("÷", "/").Replace(",", "");
        var pct = Regex.Match(s, @"^([\d.]+)\s*%\s*of\s*([\d.]+)$");
        if (pct.Success && double.TryParse(pct.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
            && double.TryParse(pct.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
            return a / 100 * b;
        if (!Regex.IsMatch(s, @"\d") || !Regex.IsMatch(s, @"[+\-*/^%()]|sqrt|pi")) return null;
        if (Regex.IsMatch(s, @"^-?[\d.]+$")) return null;
        try
        {
            var p = new Parser(s);
            var v = p.Expr();
            p.SkipSpace();
            if (!p.Done || double.IsNaN(v) || double.IsInfinity(v)) return null;
            return v;
        }
        catch { return null; }
    }

    public static string Format(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-10 && Math.Abs(v) < 1e15
            ? Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture)
            : v.ToString("#,0.##########", CultureInfo.InvariantCulture);

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;
        public Parser(string s) => _s = s;
        public bool Done => _i >= _s.Length;

        public void SkipSpace() { while (_i < _s.Length && _s[_i] == ' ') _i++; }
        private bool Eat(char c) { SkipSpace(); if (_i < _s.Length && _s[_i] == c) { _i++; return true; } return false; }

        public double Expr()
        {
            var v = Term();
            while (true)
            {
                if (Eat('+')) v += Term();
                else if (Eat('-')) v -= Term();
                else return v;
            }
        }

        private double Term()
        {
            var v = Power();
            while (true)
            {
                if (Eat('*')) v *= Power();
                else if (Eat('/')) v /= Power();
                else return v;
            }
        }

        private double Power()
        {
            var v = Unary();
            return Eat('^') ? Math.Pow(v, Power()) : v;
        }

        private double Unary()
        {
            if (Eat('-')) return -Unary();
            if (Eat('+')) return Unary();
            var v = Atom();
            if (Eat('%')) v /= 100; // 50% → 0.5
            return v;
        }

        private double Atom()
        {
            SkipSpace();
            if (Eat('(')) { var v = Expr(); if (!Eat(')')) throw new FormatException(); return v; }
            if (Word("sqrt")) { if (!Eat('(')) throw new FormatException(); var v = Expr(); if (!Eat(')')) throw new FormatException(); return Math.Sqrt(v); }
            if (Word("pi")) return Math.PI;
            var start = _i;
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
            if (start == _i) throw new FormatException();
            return double.Parse(_s[start.._i], CultureInfo.InvariantCulture);
        }

        private bool Word(string w)
        {
            SkipSpace();
            if (string.CompareOrdinal(_s, _i, w, 0, w.Length) != 0) return false;
            _i += w.Length;
            return true;
        }
    }

    // ------------------------------------------------------------------
    // Unit conversion
    // ------------------------------------------------------------------

    private static readonly Dictionary<string, (string Dim, double Factor)> Units = Build();

    private static Dictionary<string, (string, double)> Build()
    {
        var d = new Dictionary<string, (string, double)>(StringComparer.OrdinalIgnoreCase);
        void Add(string dim, double f, params string[] names) { foreach (var n in names) d[n] = (dim, f); }
        Add("len", 0.001, "mm", "millimeter", "millimeters", "millimetre", "millimetres");
        Add("len", 0.01, "cm", "centimeter", "centimeters", "centimetre", "centimetres");
        Add("len", 1, "m", "meter", "meters", "metre", "metres");
        Add("len", 1000, "km", "kilometer", "kilometers", "kilometre", "kilometres");
        Add("len", 0.0254, "in", "inch", "inches", "\"");
        Add("len", 0.3048, "ft", "foot", "feet", "'");
        Add("len", 0.9144, "yd", "yard", "yards");
        Add("len", 1609.344, "mi", "mile", "miles");
        Add("mass", 1e-6, "mg", "milligram", "milligrams");
        Add("mass", 0.001, "g", "gram", "grams");
        Add("mass", 1, "kg", "kilogram", "kilograms", "kilo", "kilos");
        Add("mass", 0.45359237, "lb", "lbs", "pound", "pounds");
        Add("mass", 0.028349523125, "oz", "ounce", "ounces");
        Add("mass", 6.35029318, "st", "stone");
        Add("vol", 0.001, "ml", "milliliter", "milliliters", "millilitre", "millilitres");
        Add("vol", 1, "l", "liter", "liters", "litre", "litres");
        Add("vol", 3.785411784, "gal", "gallon", "gallons");
        Add("vol", 0.946352946, "qt", "quart", "quarts");
        Add("vol", 0.473176473, "pt", "pint", "pints");
        Add("vol", 0.2365882365, "cup", "cups");
        Add("vol", 0.0295735295625, "floz", "fl oz");
        Add("data", 1, "byte", "bytes");
        Add("data", 1e3, "kb", "kilobyte", "kilobytes");
        Add("data", 1e6, "mb", "megabyte", "megabytes");
        Add("data", 1e9, "gb", "gigabyte", "gigabytes");
        Add("data", 1e12, "tb", "terabyte", "terabytes");
        Add("data", 1024, "kib");
        Add("data", 1048576, "mib");
        Add("data", 1073741824, "gib");
        Add("data", 1099511627776, "tib");
        Add("time", 1, "s", "sec", "secs", "second", "seconds");
        Add("time", 60, "min", "mins", "minute", "minutes");
        Add("time", 3600, "h", "hr", "hrs", "hour", "hours");
        Add("time", 86400, "d", "day", "days");
        Add("time", 604800, "wk", "week", "weeks");
        Add("speed", 1 / 3.6, "kmh", "km/h", "kph");
        Add("speed", 0.44704, "mph");
        Add("speed", 1, "m/s", "mps");
        Add("temp", 0, "c", "°c", "celsius", "f", "°f", "fahrenheit", "k", "kelvin");
        return d;
    }

    /// <summary>"5 km in miles", "100 f to c", "2.5 gb to mb".</summary>
    public static (string Text, string Value)? Convert(string text)
    {
        var m = Regex.Match(text.Trim(), @"^(-?[\d.,]+)\s*([a-z°/""' ]+?)\s+(?:to|in|as|=)\s+([a-z°/""' ]+)$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)) return null;
        var from = m.Groups[2].Value.Trim();
        var to = m.Groups[3].Value.Trim();
        if (!Units.TryGetValue(from, out var f) || !Units.TryGetValue(to, out var t) || f.Dim != t.Dim) return null;

        double result = f.Dim == "temp" ? Temperature(amount, from, to) : amount * f.Factor / t.Factor;
        var shown = Math.Abs(result) >= 0.01 || result == 0
            ? result.ToString("#,0.####", CultureInfo.InvariantCulture)
            : result.ToString("0.######E+0", CultureInfo.InvariantCulture);
        return ($"{Format(amount)} {from} = {shown} {to}", shown.Replace(",", ""));
    }

    private static double Temperature(double v, string from, string to)
    {
        static char Kind(string u) => char.ToLowerInvariant(u.TrimStart('°')[0]);
        var c = Kind(from) switch { 'f' => (v - 32) * 5 / 9, 'k' => v - 273.15, _ => v };
        return Kind(to) switch { 'f' => c * 9 / 5 + 32, 'k' => c + 273.15, _ => c };
    }
}
