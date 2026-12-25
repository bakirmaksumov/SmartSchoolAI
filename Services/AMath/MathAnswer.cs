using System.Globalization;
using System.Text;

namespace SmartSchoolAI.Services.AMath;

/// <summary>
/// Reads and compares typed mathematical answers on the server (exit test keys never leave it).
///   * numbers: "2/3", "−1.5", "3√2", "sqrt(5)/2", "2π" — compared exactly, or to the rounding the question asks for;
///   * sets of numbers: "−2, 3/2" or "x = −2 or x = 3/2" — the same values in any order;
///   * expressions in x (or another letter): equal at several sample points where both are defined, so
///     "3 − 2(x − 1)²" and "−2x² + 4x + 1" are the same answer, while "√(x+2)" and "x + 2" are not.
/// Proofs, explanations and drawings are not read here: they go to the teacher.
/// </summary>
public static class MathAnswer
{
    // ── Parsing ────────────────────────────────────────────────────────────

    /// <summary>A parsed expression: evaluate with values for its letters (NaN where undefined).</summary>
    public sealed class Expr
    {
        internal Func<IReadOnlyDictionary<string, double>, double> Eval { get; init; } = _ => double.NaN;
        public HashSet<string> Variables { get; init; } = new();
        public double At(IReadOnlyDictionary<string, double> values) => Eval(values);
        public double Value() => Eval(new Dictionary<string, double>());
    }

    private static readonly string[] Functions = { "sqrt", "ln", "log", "lg", "exp", "sin", "cos", "tan", "sec", "cosec", "csc", "cot", "abs", "arcsin", "arccos", "arctan" };

    /// <summary>Text as typed by a student, made uniform: Unicode minus, ×, ÷, superscripts, √, π, "x =" prefixes.</summary>
    public static string Normalise(string? raw)
    {
        var s = (raw ?? "").Trim();
        // sin⁻¹ x, sin^-1(x), sin^(-1) x: the inverse functions.
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(sin|cos|tan)\s*(\^\s*\(?\s*[-−]\s*1\s*\)?|⁻¹)", "arc$1");
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            sb.Append(ch switch
            {
                '−' or '–' or '—' => "-", '×' or '·' or '⋅' => "*", '÷' => "/", '²' => "^2", '³' => "^3", '⁴' => "^4",
                '½' => "(1/2)", 'π' => "pi", '√' => "sqrt", '∞' => "inf", ' ' => " ",
                _ => ch.ToString()
            });
        }
        // "theta" and "alpha" are how θ and α are typed on most keyboards.
        return sb.ToString().Replace("**", "^").Replace("theta", "θ").Replace("alpha", "α").Trim();
    }

    public static Expr? Parse(string? raw)
    {
        var text = Normalise(raw);
        if (text.Length == 0 || text.Length > 200) return null;
        try
        {
            var p = new Parser(text);
            var e = p.ParseExpression();
            p.SkipSpaces();
            return p.AtEnd ? e : null;
        }
        catch (FormatException) { return null; }
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;
        private readonly HashSet<string> _vars = new();
        public Parser(string s) => _s = s;
        public bool AtEnd => _i >= _s.Length;
        public void SkipSpaces() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private char Peek() { SkipSpaces(); return _i < _s.Length ? _s[_i] : '\0'; }

        public Expr ParseExpression()
        {
            var left = Term();
            while (true)
            {
                var c = Peek();
                if (c != '+' && c != '-') return Wrap(left);
                _i++;
                var right = Term();
                var l = left; var sign = c == '+' ? 1 : -1;
                left = v => l(v) + sign * right(v);
            }
        }
        private Expr Wrap(Func<IReadOnlyDictionary<string, double>, double> f) => new() { Eval = f, Variables = _vars };

        private Func<IReadOnlyDictionary<string, double>, double> Term()
        {
            var left = Unary();
            while (true)
            {
                var c = Peek();
                if (c == '*' || c == '/')
                {
                    _i++;
                    var right = Unary(); var l = left;
                    left = c == '*' ? v => l(v) * right(v) : v => l(v) / right(v);
                }
                else if (StartsFactor(c))                                             // implicit: 2x, 3(x+1), (x+1)(x-2)
                {
                    var right = Power(); var l = left;
                    left = v => l(v) * right(v);
                }
                else return left;
            }
        }
        private static bool StartsFactor(char c) => char.IsLetterOrDigit(c) || c == '(' || c == '.' || c == '|';

        private Func<IReadOnlyDictionary<string, double>, double> Unary()
        {
            var c = Peek();
            if (c == '-') { _i++; var u = Unary(); return v => -u(v); }
            if (c == '+') { _i++; return Unary(); }
            return Power();
        }

        private Func<IReadOnlyDictionary<string, double>, double> Power()
        {
            var b = Primary();
            if (Peek() == '^')
            {
                _i++;
                var e = Peek() == '-' ? Unary() : Power();                         // right-associative
                return v => Pow(b(v), e(v));
            }
            return b;
        }

        private static double Pow(double b, double e)
        {
            if (b < 0 && Math.Abs(e - Math.Round(e)) > 1e-12)
            {
                // A real odd root of a negative number, e.g. (-8)^(1/3).
                var inv = 1 / e; var n = Math.Round(inv);
                if (Math.Abs(inv - n) < 1e-9 && ((long)n & 1) == 1) return -Math.Pow(-b, e);
                return double.NaN;
            }
            return Math.Pow(b, e);
        }

        private Func<IReadOnlyDictionary<string, double>, double> Primary()
        {
            var c = Peek();
            if (c == '(') { _i++; var e = ParseExpression(); Expect(')'); return e.Eval; }
            if (c == '|') { _i++; var e = ParseExpression(); Expect('|'); return v => Math.Abs(e.Eval(v)); }
            if (char.IsDigit(c) || c == '.')
            {
                var start = _i;
                while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                if (!double.TryParse(_s[start.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) throw new FormatException();
                return _ => n;
            }
            if (char.IsLetter(c))
            {
                foreach (var f in Functions.OrderByDescending(f => f.Length))
                    if (string.CompareOrdinal(_s, _i, f, 0, f.Length) == 0 && (_i + f.Length >= _s.Length || !char.IsLetter(_s[_i + f.Length]) || f == "sqrt"))
                    {
                        _i += f.Length;
                        // sqrt5 / sqrt(5) / sin x
                        var arg = Peek() == '(' ? Primary() : Power();
                        return f switch
                        {
                            "sqrt" => v => Math.Sqrt(arg(v)), "ln" => v => Math.Log(arg(v)), "log" or "lg" => v => Math.Log10(arg(v)),
                            "exp" => v => Math.Exp(arg(v)), "sin" => v => Math.Sin(arg(v)), "cos" => v => Math.Cos(arg(v)),
                            "tan" => v => Math.Tan(arg(v)), "sec" => v => 1 / Math.Cos(arg(v)),
                            "cosec" or "csc" => v => 1 / Math.Sin(arg(v)), "cot" => v => 1 / Math.Tan(arg(v)), "abs" => v => Math.Abs(arg(v)), "arcsin" => v => Math.Asin(arg(v)),
                            "arccos" => v => Math.Acos(arg(v)), _ => v => Math.Atan(arg(v))
                        };
                    }
                if (string.CompareOrdinal(_s, _i, "pi", 0, 2) == 0) { _i += 2; return _ => Math.PI; }
                if (string.CompareOrdinal(_s, _i, "inf", 0, 3) == 0) { _i += 3; return _ => double.PositiveInfinity; }
                var name = _s[_i].ToString(); _i++;                                  // one-letter variables: 2xy = 2·x·y
                if (name == "e" ) return _ => Math.E;
                _vars.Add(name);
                return v => v.TryGetValue(name, out var x) ? x : double.NaN;
            }
            throw new FormatException();
        }

        private void Expect(char c)
        {
            if (Peek() != c) throw new FormatException();
            _i++;
        }
    }

    // ── Comparing ──────────────────────────────────────────────────────────

    /// <summary>The value of a number answer, or null when it is not a number (it has a letter in it, or does not parse).</summary>
    public static double? Number(string? raw)
    {
        var text = StripLeftSide(raw);
        var e = Parse(text);
        if (e is null || e.Variables.Count > 0) return null;
        var v = e.Value();
        return double.IsFinite(v) ? v : null;
    }

    /// <summary>"x = 3" → "3", "f⁻¹(x) = …" → "…" (the left-hand side names the answer, it is not part of it).</summary>
    public static string StripLeftSide(string? raw)
    {
        var s = (raw ?? "").Trim();
        var eq = s.LastIndexOf('=');
        return eq >= 0 ? s[(eq + 1)..] : s;
    }

    /// <summary>
    /// A number matches the key: exactly (to 1e-9, relative), or — when the question asks for rounding — when the student's
    /// value, rounded the same way, equals the key rounded that way (3.14 and π to 3 s.f.; 2.24 for √5 to 2 d.p.).
    /// </summary>
    public static bool SameNumber(double given, double key, int? dp = null, int? sf = null)
    {
        if (Close(given, key)) return true;
        if (dp is { } d) return Math.Abs(Math.Round(given, d, MidpointRounding.AwayFromZero) - Math.Round(key, d, MidpointRounding.AwayFromZero)) < Math.Pow(10, -d) / 2;
        if (sf is { } f) return Close(RoundSf(given, f), RoundSf(key, f));
        return false;
    }

    public static double RoundSf(double v, int sf)
    {
        if (v == 0) return 0;
        var scale = Math.Pow(10, sf - 1 - (int)Math.Floor(Math.Log10(Math.Abs(v))));
        return Math.Round(v * scale, MidpointRounding.AwayFromZero) / scale;
    }

    // Equal up to rounding error: 1e-9 for ordinary sizes, 1e-12 relative for large counts (10^10 + 1 ≠ 10^10).
    private static bool Close(double a, double b) => Math.Abs(a - b) <= Math.Max(1e-9, 1e-12 * Math.Max(Math.Abs(a), Math.Abs(b)));

    /// <summary>Several numbers ("−2, 3/2", "x = −2 or x = 1.5", "−2; 1.5"), or null when one of them is not a number.</summary>
    public static List<double>? Numbers(string? raw)
    {
        var s = Normalise(raw);
        var parts = System.Text.RegularExpressions.Regex.Split(s, @"\s*(?:,|;|\bor\b|\band\b)\s*")
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var values = new List<double>();
        foreach (var p in parts)
        {
            if (Number(p) is not { } v) return null;
            values.Add(v);
        }
        return values;
    }

    /// <summary>The same values in any order (each key value used once).</summary>
    public static bool SameSet(IReadOnlyList<double> given, IReadOnlyList<double> keys, int? dp = null, int? sf = null)
    {
        if (given.Count != keys.Count) return false;
        var left = keys.ToList();
        foreach (var g in given)
        {
            var i = left.FindIndex(k => SameNumber(g, k, dp, sf));
            if (i < 0) return false;
            left.RemoveAt(i);
        }
        return true;
    }

    // Spread over both signs: some answers are only defined on a narrow range (e.g. ln(2 − e^(3x)) for x < 0.23).
    private static readonly double[] Samples = { 0.37, 1.21, 2.53, -0.71, 3.17, 0.83, -1.9, 4.6, 0.11, 6.3, -0.43, -2.65 };

    /// <summary>
    /// Two expressions are the same function: equal wherever both are defined at the sample points (at least four points,
    /// and the same points undefined), so a different domain — √(x + 2) against x + 2 — is a different answer.
    /// </summary>
    /// <param name="plusC">An indefinite integral: a trailing "+ c" is ignored and any constant difference from the key is accepted.</param>
    public static bool SameExpression(string? given, string key, bool plusC = false)
    {
        var text = StripLeftSide(given);
        if (plusC) text = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s*[+\-]\s*[cCkK]\s*$", "");
        var g = Parse(text); var k = Parse(key);
        if (g is null || k is null) return false;
        var vars = k.Variables.Union(g.Variables).ToList();
        if (g.Variables.Except(k.Variables).Any()) return false;                       // a letter the key does not have
        var compared = 0; double? offset = null;
        for (var i = 0; i < Samples.Length; i++)
        {
            var values = vars.Select((v, j) => (v, Samples[(i + 3 * j) % Samples.Length])).ToDictionary(t => t.v, t => t.Item2);
            var a = g.At(values); var b = k.At(values);
            var aOk = double.IsFinite(a); var bOk = double.IsFinite(b);
            if (aOk != bOk) return false;
            if (!aOk) continue;
            if (plusC) offset ??= a - b;
            var d = plusC ? a - b - offset!.Value : a - b;
            if (Math.Abs(d) > 1e-7 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)))) return false;
            compared++;
        }
        return compared >= 4;
    }

    /// <summary>
    /// Two equations in x and y are the same curve: left − right of one is a constant non-zero multiple of the other's at
    /// the sample points, so "(x − 5)² + y² = 8", "x² + y² − 10x + 17 = 0" and "2x² + 2y² = 20x − 34" are one answer.
    /// The answer must be an equation (have one "=").
    /// </summary>
    public static bool SameEquation(string? given, string key)
    {
        static Expr? Side(string? text)
        {
            var sides = (text ?? "").Split('=');
            if (sides.Length != 2) return null;
            return Parse($"({sides[0]}) - ({sides[1]})");
        }
        var g = Side(given); var k = Side(key);
        if (g is null || k is null || g.Variables.Except(k.Variables).Any()) return false;
        var vars = k.Variables.ToList();
        double? ratio = null; var compared = 0;
        for (var i = 0; i < Samples.Length; i++)
        {
            var values = vars.Select((v, j) => (v, Samples[(i + 5 * j) % Samples.Length])).ToDictionary(t => t.v, t => t.Item2);
            var a = g.At(values); var b = k.At(values);
            if (!double.IsFinite(a) || !double.IsFinite(b)) return false;
            if (Math.Abs(b) < 1e-9) { if (Math.Abs(a) > 1e-7) return false; continue; }
            ratio ??= a / b;
            if (Math.Abs(ratio.Value) < 1e-9 || Math.Abs(a / b - ratio.Value) > 1e-7 * Math.Max(1, Math.Abs(ratio.Value))) return false;
            compared++;
        }
        return compared >= 4;
    }
}
