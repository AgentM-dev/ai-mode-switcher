using System.Text;
using System.Text.RegularExpressions;

namespace ModeSwitcher.Core;

/// <summary>
/// 셸 명령에서 실제로 실행되는 부분만 골라낸다. 따옴표 속 글이나 파일에 저장만 하는 글을 명령으로 오인하지 않기 위함이다.
/// 완전한 셸 해석기가 아니며, 해석하지 못한 부분은 실행되는 것으로 보아 보류하는 쪽에 둔다.
/// </summary>
public sealed class Commands
{
    const char VarStart = '\uE000', VarEnd = '\uE001', LitStart = '\uE003', LitEnd = '\uE004';
    const string Unknown = "\uE002";
    const string VarTarget = "삭제 대상이 변수라 미리 확인할 수 없습니다.", NoTarget = "무엇을 지우는지 미리 확인할 수 없습니다.";

    /// <summary>실행되는 명령 하나씩. 따옴표 속의 공백과 구분 기호는 가운뎃점으로 가려져 있다.</summary>
    public List<string> Lines { get; } = [];
    /// <summary>되돌릴 수 없는 삭제와 그 이유.</summary>
    public List<(string Line, string Why)> Deletes { get; } = [];
    /// <summary>출력을 저장하는 파일의 전체 경로.</summary>
    public List<string> Writes { get; } = [];

    readonly string cwd;
    Dictionary<string, List<string>?> vars = new(StringComparer.OrdinalIgnoreCase);   // null이면 값을 알 수 없다
    List<string> bases;                                                               // 지금 있을 수 있는 폴더. 비어 있으면 알 수 없다
    readonly Dictionary<string, string> saved = new(StringComparer.OrdinalIgnoreCase); // 이 명령이 만든 파일. 이어서 실행하면 내용을 살핀다
    int budget = 3_000_000;

    Commands(string cwd) { this.cwd = cwd; bases = [cwd]; }

    /// <summary>powerShell이 null이면 어느 셸인지 모르는 것이라 두 가지 문법으로 모두 살핀다.</summary>
    public static Commands Read(string command, string cwd, bool? powerShell = false)
    {
        var all = new Commands(cwd);
        foreach (var ps in powerShell is { } p ? [p] : new[] { false, true })
        {
            var one = new Commands(cwd);
            try { one.Run(command, ps, 0); }
            catch (InvalidOperationException)
            {
                one.Lines.Add(command);
                if (Regex.IsMatch(command, @"\b(?:rm|rmdir|del|Remove-Item|rmSync|rmtree)\b", RegexOptions.IgnoreCase)) one.Deletes.Add(("", NoTarget));
            }
            all.Lines.AddRange(one.Lines); all.Deletes.AddRange(one.Deletes); all.Writes.AddRange(one.Writes);
        }
        return all;
    }

    // ---------- 나누기 ----------
    sealed class Word
    {
        public readonly StringBuilder Shown = new(), Value = new();
        public char Redirect;                  // '>' 쓰는 파일, '<' 읽는 파일, 's' 입력으로 주는 글
        public bool Quoted;
        public string V => Value.ToString();
    }
    sealed class Step
    {
        public readonly List<Word> Words = [];
        public string After = "";
        public int Scope;                      // 괄호로 묶은 부분의 시작(1)과 끝(-1)
        public readonly List<string> Inner = [];   // $( )처럼 먼저 실행되는 명령
        public readonly List<string> Input = [];   // 입력으로 받는 글(heredoc)
    }

    static readonly Regex Name = new(@"\G(?:env:)?[A-Za-z_]\w*"), Braced = new(@"^((?:env:)?[A-Za-z_]\w*)(?::\?.*)?$", RegexOptions.Singleline),
        Doc = new(@"\G<<-?[ \t]*(?:'([^'\n]+)'|""([^""\n]+)""|\\?([\w.+-]+))"), Cygpath = new(@"^cygpath\s+(?:-\w+\s+)*(""[^""]*""|'[^']*'|\S+)$");

    void Spend() { if (--budget < 0) throw new InvalidOperationException(); }
    static string Hide(string s) => Regex.Replace(s, @"[\s;|&(){}`]", "·");

    List<Step> Split(string s, bool ps)
    {
        var steps = new List<Step>();
        var step = new Step();
        Word? word = null;
        var redirect = '\0';
        var docs = new List<(string End, bool Quoted, Step Owner)>();

        Word W() { if (word == null) { step.Words.Add(word = new Word { Redirect = redirect }); redirect = '\0'; } return word; }
        void Add(string shown, string value) { W().Shown.Append(shown); W().Value.Append(value); }
        void End(string sep, int scope = 0)
        {
            word = null; redirect = '\0';
            step.After = sep;
            if (step.Words.Count + step.Inner.Count > 0 || docs.Any(d => d.Owner == step)) steps.Add(step);
            if (scope != 0) steps.Add(new Step { Scope = scope });
            step = new Step();
        }
        string Dollar(string t, ref int i, bool quoted)
        {
            var n = i + 1 < t.Length ? t[i + 1] : '\0';
            if (n == '(')
            {
                var e = Match(t, i + 1, ps);
                if (e < 0) return "$";
                var body = t[(i + 2)..e];
                i = e;
                if (!ps && body.StartsWith('(')) return Unknown;             // 계산식
                step.Inner.Add(body);
                body = body.Trim();
                if (body == "pwd") return VarStart + "PWD" + VarEnd;
                if (body is "mktemp" or "mktemp -d") return Path.Combine(Path.GetTempPath(), "mktemp");
                return Cygpath.Match(body) is { Success: true } c && Split(c.Groups[1].Value, ps) is [{ Words: [var only] }] ? only.V : Unknown;
            }
            if (n == '{')
            {
                var e = t.IndexOf('}', i);
                if (e < 0) return "$";
                var m = Braced.Match(t[(i + 2)..e]);
                i = e;
                return m.Success ? VarStart + m.Groups[1].Value + VarEnd : Unknown;
            }
            if (Name.Match(t, i + 1) is { Success: true } v)
            {
                i += v.Length;
                if (ps && !quoted && i + 1 < t.Length && t[i + 1] is '.' or '[') return Unknown;   // $x.FullName
                return VarStart + v.Value + VarEnd;
            }
            if (n is '@' or '*' or '#' or '?' or '!' or '$' or '-' || char.IsDigit(n)) { i++; return Unknown; }
            return "$";
        }
        void Quoted(string t, bool dbl)
        {
            var w = W();
            w.Quoted = true;
            w.Shown.Append('"').Append(Hide(t)).Append('"');
            if (!dbl) { w.Value.Append(ps ? t.Replace("''", "'") : t); return; }
            for (var i = 0; i < t.Length; i++)
            {
                var c = t[i];
                if (c == (ps ? '`' : '\\') && i + 1 < t.Length && (ps || t[i + 1] is '$' or '`' or '"' or '\\' or '\n')) { w.Value.Append(t[++i]); continue; }
                if (!ps && c == '`' && t.IndexOf('`', i + 1) is > 0 and var e) { step.Inner.Add(t[(i + 1)..e]); w.Value.Append(Unknown); i = e; continue; }
                if (c == '$') w.Value.Append(Dollar(t, ref i, true)); else w.Value.Append(c);
            }
        }

        for (var i = 0; i < s.Length; i++)
        {
            Spend();
            char c = s[i], next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (c == (ps ? '`' : '\\') && next != '\0')
            {
                if (next is '\r' or '\n') { i += next == '\r' && i + 2 < s.Length && s[i + 2] == '\n' ? 2 : 1; word = null; }
                else if (!ps && (char.IsLetterOrDigit(next) || next is '.' or '_' or '\\' or '*')) Add("\\", "\\");      // C:\x 표기로 본다
                else { Add(Hide(next.ToString()), next.ToString()); i++; }
                continue;
            }
            if (c == '\n')
            {
                End("\n");
                foreach (var d in docs)
                {
                    i = Body(s, i + 1, d.End, out var body);
                    d.Owner.Input.Add(body);
                    if (!d.Quoted) for (var k = body.IndexOf("$("); k >= 0; k = body.IndexOf("$(", k + 1)) if (Match(body, k + 1, ps) is > 0 and var e) d.Owner.Inner.Add(body[(k + 2)..e]);
                }
                docs.Clear();
                continue;
            }
            if (char.IsWhiteSpace(c)) { word = null; continue; }
            if (c == '#' && word == null) { while (i + 1 < s.Length && s[i + 1] != '\n') i++; continue; }
            if (ps && c == '<' && next == '#') { var e = s.IndexOf("#>", i); i = e < 0 ? s.Length : e + 1; continue; }
            if (ps && c == '@' && next is '"' or '\'' && s.IndexOf('\n', i) is > 0 and var line && s[(i + 2)..line].Trim() == "")
            {
                var e = s.IndexOf("\n" + next + "@", line);
                if (e >= 0) { Quoted(s[(line + 1)..Math.Max(e, line + 1)], next == '"'); i = e + 2; continue; }
            }
            if (c is '"' or '\'' && Close(s, i, ps) is > 0 and var close) { Quoted(s[(i + 1)..close], c == '"'); i = close; continue; }
            if (c == '$')
            {
                if (!ps && next is '"' or '\'') continue;              // $'...'
                var from = i;
                var v = Dollar(s, ref i, false);
                Add(Hide(s[from..(i + 1)]), v);
                continue;
            }
            if (!ps && c == '`' && s.IndexOf('`', i + 1) is > 0 and var tick) { step.Inner.Add(s[(i + 1)..tick]); Add("·", Unknown); i = tick; continue; }
            if (c is '>' or '<' || c == '&' && next == '>')
            {
                if (word != null && word.V.All(x => char.IsDigit(x) || x == '*')) step.Words.Remove(word);   // 2>
                word = null;
                if (!ps && c == '<' && next == '<')
                {
                    if (i + 2 < s.Length && s[i + 2] == '<') { i += 2; redirect = 's'; continue; }
                    if (Doc.Match(s, i) is { Success: true } d) { docs.Add((d.Groups[1].Value + d.Groups[2].Value + d.Groups[3].Value, !d.Groups[3].Success, step)); i += d.Length - 1; continue; }
                }
                if (c == '&') { i++; next = i + 1 < s.Length ? s[i + 1] : '\0'; }
                if (next is '>' or '|') { i++; next = i + 1 < s.Length ? s[i + 1] : '\0'; }
                if (next == '&') { i++; while (i + 1 < s.Length && (char.IsDigit(s[i + 1]) || s[i + 1] == '-')) i++; continue; }          // 2>&1
                redirect = c == '<' ? '<' : '>';
                continue;
            }
            if (c == ';') { End(";"); continue; }
            if (c == '|') { if (next == '|') { End("||"); i++; } else { End("|"); if (next == '&') i++; } continue; }
            if (c == '&') { if (next == '&') { End("&&"); i++; } else End("&"); continue; }
            if (ps && (c == '(' || c == '@' && next == '{') && Match(s, c == '(' ? i : i + 1, ps) is > 0 and var close2)
            {
                step.Inner.Add(s[(c == '(' ? i + 1 : i + 2)..close2]);
                Add("·", Unknown);
                i = close2;
                continue;
            }
            if (!ps && c is '(' or ')') { End(c.ToString(), c == '(' ? 1 : -1); continue; }
            if (c is '{' or '}' && (ps || word == null && (c == '}' || char.IsWhiteSpace(next)))) { End(c.ToString()); continue; }
            Add(c.ToString(), c.ToString());
        }
        End("");
        foreach (var d in docs) if (d.Owner.Input.Count == 0 && !steps.Contains(d.Owner)) steps.Add(d.Owner);
        return steps;
    }

    /// <summary>따옴표가 닫히는 곳. 닫히지 않으면 -1.</summary>
    int Close(string t, int i, bool ps)
    {
        var q = t[i];
        for (var j = i + 1; j < t.Length; j++)
        {
            Spend();
            if (q == '"')
            {
                if (t[j] == (ps ? '`' : '\\')) { j++; continue; }
                if (t[j] == '$' && j + 1 < t.Length && t[j + 1] == '(' && Match(t, j + 1, ps) is > 0 and var e) { j = e; continue; }
            }
            if (t[j] != q) continue;
            if (ps && j + 1 < t.Length && t[j + 1] == q) { j++; continue; }
            return j;
        }
        return -1;
    }

    /// <summary>괄호가 닫히는 곳. 닫히지 않으면 -1.</summary>
    int Match(string t, int i, bool ps)
    {
        char open = t[i], shut = open == '(' ? ')' : '}';
        var depth = 0;
        var docs = new List<string>();
        for (; i < t.Length; i++)
        {
            Spend();
            var c = t[i];
            if (c == (ps ? '`' : '\\')) { i++; continue; }
            if (c is '"' or '\'') { if (Close(t, i, ps) is > 0 and var e) i = e; continue; }
            if (!ps && c == '<' && Doc.Match(t, i) is { Success: true } d) { docs.Add(d.Groups[1].Value + d.Groups[2].Value + d.Groups[3].Value); i += d.Length - 1; continue; }
            if (c == '\n') { foreach (var x in docs) i = Body(t, i + 1, x, out _); docs.Clear(); continue; }
            if (c == open) depth++;
            else if (c == shut && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>heredoc의 내용을 읽고, 끝 표시가 있는 줄의 마지막 위치를 돌려준다.</summary>
    static int Body(string t, int from, string end, out string body)
    {
        for (var i = from; i < t.Length;)
        {
            var e = t.IndexOf('\n', i);
            if (e < 0) e = t.Length;
            if (t[i..e].Trim() == end) { body = t[from..i]; return Math.Min(e, t.Length - 1); }
            i = e + 1;
        }
        body = from < t.Length ? t[from..] : "";
        return t.Length - 1;
    }

    // ---------- 살피기 ----------
    static HashSet<string> Set(string words) => new(words.Split(' '), StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Shells = Set("bash sh zsh dash ksh pwsh powershell cmd wsl"), Prefixes = Set("sudo env time nohup command builtin exec then do else elif if while until ! call start nice timeout stdbuf"),
        Removers = Set("rm rmdir rd del erase unlink shred Remove-Item ri"), Movers = Set("cd chdir pushd Set-Location sl Push-Location"), Printers = Set("echo printf Write-Output Write-Host"),
        Savers = Set("tee Set-Content Add-Content Out-File Tee-Object"), Declares = Set("export local declare readonly typeset");
    static readonly Regex Interpreter = new(@"^(?:node|nodejs|deno|bun|tsx|ts-node|py|python[\d.]*w?|ruby|perl|php)$", RegexOptions.IgnoreCase), Hashed = new("^(?:py|ruby|perl)", RegexOptions.IgnoreCase),
        Eval = new(@"^(?:-e|-c|-p|-pe|-ne|-r|--eval|--print|eval)$"), Assignment = new(@"^([A-Za-z_]\w*)(\+?)=(.*)$", RegexOptions.Singleline),
        PsAssignment = new(@"^(?:\[[^\]]*\])?\uE000([\w:]+)\uE001(?:=(.+))?$", RegexOptions.Singleline);

    string Base(Word w)
    {
        var v = Expand(w.V) is [var x, ..] ? x : w.V;
        if (v == "" || v.EndsWith(VarEnd) || v.EndsWith(Unknown)) return "?";
        return Regex.Replace(v[(v.LastIndexOfAny(['/', '\\']) + 1)..], @"\.(?:exe|cmd|bat)$", "", RegexOptions.IgnoreCase);
    }

    void Isolated(Action a)
    {
        var (v, b) = (vars, bases);
        vars = new(v, v.Comparer); bases = [.. b];
        a();
        (vars, bases) = (v, b);
    }

    void Run(string s, bool ps, int depth)
    {
        if (depth > 8) throw new InvalidOperationException();
        var steps = Split(s, ps);
        var outer = new Stack<(Dictionary<string, List<string>?>, List<string>)>();
        for (var n = 0; n < steps.Count; n++)
        {
            var st = steps[n];
            if (st.Scope > 0) { outer.Push((vars, bases)); vars = new(vars, vars.Comparer); bases = [.. bases]; continue; }
            if (st.Scope < 0) { if (outer.TryPop(out var o)) (vars, bases) = o; continue; }
            foreach (var x in st.Inner) if (ps) Run(x, ps, depth + 1); else Isolated(() => Run(x, ps, depth + 1));

            foreach (var w in st.Words.Where(w => w.Redirect == '>'))
                foreach (var p in Expand(w.V) ?? []) foreach (var b in bases) try { Writes.Add(Workspace.Normalize(p, b)); } catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { }
            var words = Assign(st.Words.Where(w => w.Redirect == '\0').ToList(), ps);
            var line = string.Join(" ", words.Select(w => w.Shown.ToString()));
            if (line != "") Lines.Add(line);
            var at = words.Count == 0 ? -1 : Start(words);
            if (at >= 0)
            {
                var name = Base(words[at]);
                var args = words[(at + 1)..];
                if (Movers.Contains(name)) Move(args, st.After);
                else if (name.Equals("popd", StringComparison.OrdinalIgnoreCase) || name.Equals("Pop-Location", StringComparison.OrdinalIgnoreCase)) bases = [];
                else if (Removers.Contains(name)) { if (ps || name != "rmdir") Delete(args, line, ps); }   // bash의 rmdir은 빈 폴더만 지운다
                else if (Hidden(name, args)) Deletes.Add((line, NoTarget));
                else if (name is "eval" || name.Equals("iex", StringComparison.OrdinalIgnoreCase) || name.Equals("Invoke-Expression", StringComparison.OrdinalIgnoreCase)) Run(string.Join(" ", args.Select(a => a.V)), ps, depth + 1);
            }
            Execute(words, line, depth);
            Feed(steps, n, words, line, ps, depth);
        }
    }

    /// <summary>변수에 값을 넣는 부분을 기억하고, 남은 명령을 돌려준다.</summary>
    List<Word> Assign(List<Word> words, bool ps)
    {
        void Set(string name, IEnumerable<string>? values)
        {
            name = name.StartsWith("env:", StringComparison.OrdinalIgnoreCase) ? name[4..] : name;
            var now = values?.ToList();
            vars[name] = vars.TryGetValue(name, out var old) ? old == null || now == null ? null : old.Union(now).ToList() : now;   // 여러 번 정하면 어느 값인지 모르므로 모두 살핀다
        }
        List<string>? All(IEnumerable<Word> from)
        {
            var list = new List<string>();
            foreach (var w in from) { if (Expand(w.V) is not { } v) return null; list.AddRange(v); }
            return list;
        }
        if (words.Count == 0) return words;
        if (ps)
        {
            if (PsAssignment.Match(words[0].V) is not { Success: true } m)
            {
                if (words.Count > 1 && words[1].V == "=") foreach (Match x in Regex.Matches(words[0].V, @"\uE000([^\uE001]+)\uE001")) Set(x.Groups[1].Value, null);   // $a,$b = ...
                return words;
            }
            var name = m.Groups[1].Value;
            if (m.Groups[2].Success) { Set(name, words.Count == 1 ? Expand(m.Groups[2].Value) : null); return words.Count == 1 ? [] : words; }
            if (words.Count < 2) return words;
            if (words[1].V.Equals("in", StringComparison.OrdinalIgnoreCase)) { Set(name, All(words.Skip(2))); return []; }
            if (words[1].V is not ("=" or "+=")) return words;
            var literal = words.Count == 3 && words[1].V == "=" && (words[2].Quoted || words[2].V.Contains(VarStart));
            Set(name, literal ? Expand(words[2].V) : null);
            return literal ? [] : words[2..];
        }
        if (words[0].V == "for" && words.Count > 3 && words[2].V == "in") { Set(words[1].V, All(words.Skip(3))); return []; }
        if (words.FindIndex(w => w.V == "read") is >= 0 and var read) foreach (var w in words.Skip(read + 1)) if (Regex.IsMatch(w.V, @"^[A-Za-z_]\w*$")) Set(w.V, null);
        var from = Declares.Contains(words[0].V) ? 1 : 0;
        var set = words.Skip(from).Where(w => !w.V.StartsWith('-')).Select(w => Assignment.Match(w.V)).ToList();
        if (set.Count == 0 || set.Any(m => !m.Success)) return words;        // A=1 명령: 그 명령에만 쓰이는 값이다
        foreach (var m in set) Set(m.Groups[1].Value, m.Groups[2].Value == "" ? Expand(m.Groups[3].Value) : null);
        return [];
    }

    /// <summary>변수를 값으로 바꾼다. 하나라도 알 수 없으면 null.</summary>
    List<string>? Expand(string v)
    {
        if (v.Contains(Unknown)) return null;
        List<string> done = [], todo = [v];
        while (todo.Count > 0)
        {
            var x = todo[^1];
            todo.RemoveAt(todo.Count - 1);
            var a = x.IndexOf(VarStart);
            if (a < 0) { done.Add(x); if (done.Count > 32) return null; continue; }
            var b = x.IndexOf(VarEnd, a);
            if (Lookup(x[(a + 1)..b]) is not { Count: > 0 } values) return null;
            foreach (var y in values) todo.Add(x[..a] + y + x[(b + 1)..]);
            if (todo.Count > 32) return null;
        }
        return done;
    }

    List<string>? Lookup(string name)
    {
        if (name.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) name = name[4..];
        if (vars.TryGetValue(name, out var v)) return v;
        if (name.Equals("PWD", StringComparison.OrdinalIgnoreCase)) return bases;
        var known = name.ToUpperInvariant() switch
        {
            "HOME" or "USERPROFILE" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "TEMP" or "TMP" or "TMPDIR" => Path.GetTempPath().TrimEnd('\\'),
            "LOCALAPPDATA" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "APPDATA" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            _ => null,
        };
        return known == null ? null : [known];
    }

    /// <summary>앞에 붙은 말(sudo, then 등)을 건너뛰고 명령의 위치를 찾는다.</summary>
    int Start(List<Word> words)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var v = words[i].V;
            if (Assignment.IsMatch(v)) continue;
            if (!Prefixes.Contains(v)) return i;
            while (i + 1 < words.Count && (words[i + 1].V.StartsWith('-') || Regex.IsMatch(words[i + 1].V, @"^\d+(?:\.\d+)?[smhd]?$"))) i++;
        }
        return -1;
    }

    void Move(List<Word> args, string after)
    {
        var to = args.FirstOrDefault(a => a.V == "-" || !a.V.StartsWith('-'));
        var paths = to == null ? [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)] : to.V == "-" ? null : Expand(to.V);
        if (paths == null) { bases = []; return; }
        var next = new List<string>();
        foreach (var p in paths)
        {
            if (bases.Count == 0 && !Workspace.IsRooted(p)) { bases = []; return; }
            foreach (var b in bases.DefaultIfEmpty("")) next.Add(Workspace.Normalize(p, b));
        }
        // 폴더가 없어 이동에 실패하면 원래 폴더에서 이어질 수 있다
        bases = after is "&&" or "||" || next.All(Directory.Exists) ? next : next.Union(bases).ToList();
    }

    void Delete(List<Word> args, string line, bool ps)
    {
        var seen = false;
        foreach (var w in args)
        {
            var v = w.V;
            if (v == "" || v.StartsWith('-') || Regex.IsMatch(v, "^/{1,2}[sqfSQF]$") || Regex.IsMatch(v, "^(?:SilentlyContinue|Ignore|Stop)$")) continue;
            foreach (var part in ps ? v.Split(',', StringSplitOptions.RemoveEmptyEntries) : [v])
            {
                seen = true;
                if ((Expand(part) is not { } paths ? VarTarget : paths.SelectMany(Braces).Select(Unsafe).FirstOrDefault(x => x != null)) is { } why) { Deletes.Add((line, why)); return; }
            }
        }
        if (!seen) Deletes.Add((line, "무엇을 지우는지 확인할 수 없습니다."));
    }

    static IEnumerable<string> Braces(string p) =>
        Regex.Match(p, @"^(.*?)\{([^{}]*,[^{}]*)\}(.*)$", RegexOptions.Singleline) is { Success: true } m ? m.Groups[2].Value.Split(',').SelectMany(x => Braces(m.Groups[1].Value + x + m.Groups[3].Value)) : [p];

    string? Unsafe(string path)
    {
        if (path.Contains('%')) return VarTarget;
        // rm -rf * 는 그 폴더 전체를 지우는 것과 같다
        path = Regex.Replace(path, @"(^|[\\/])\*+(?:\.\*)?$", "$1.").Replace("*", "_").Replace("?", "_");
        if (bases.Count == 0 && !Workspace.IsRooted(path)) return "어느 폴더에서 지우는지 미리 확인할 수 없습니다.";
        return bases.DefaultIfEmpty("").Select(b => Workspace.DeleteReason(path, b, cwd)).FirstOrDefault(x => x != null);
    }

    /// <summary>찾은 것을 한꺼번에 지우는 명령인가.</summary>
    bool Hidden(string name, List<Word> args)
    {
        var v = args.Select(a => a.V).ToList();
        int run = v.FindIndex(x => Regex.IsMatch(x, "^-(?:exec|execdir|ok)$"));
        return name switch
        {
            "find" => v.Contains("-delete") || run >= 0 && args.Skip(run + 1).Any(a => Removers.Contains(Base(a))),
            "xargs" => args.Any(a => Removers.Contains(Base(a))),
            _ => name.Equals("robocopy", StringComparison.OrdinalIgnoreCase) && v.Any(x => Regex.IsMatch(x, "^/{1,2}(?:MIR|PURGE)$", RegexOptions.IgnoreCase)),
        };
    }

    /// <summary>bash -c "...", node -e "..." 처럼 따옴표 속 글을 실행하는 명령.</summary>
    void Execute(List<Word> words, string line, int depth)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var name = Base(words[i]);
            if (Shells.Contains(name))
            {
                bool power = name.StartsWith("p", StringComparison.OrdinalIgnoreCase), cmd = name.Equals("cmd", StringComparison.OrdinalIgnoreCase);
                var flag = words.FindIndex(i + 1, w => Regex.IsMatch(w.V, power ? "^-c(?:om(?:mand)?)?$" : cmd ? "^/{1,2}[ck]$" : @"^-\w*c$", RegexOptions.IgnoreCase));
                if (flag < 0 || flag + 1 >= words.Count) return;
                var rest = words[(flag + 1)..];
                var body = rest.Count == 1 || !power && !cmd ? rest[0].V : string.Join(" ", rest.Select(w => w.Quoted ? $"\"{w.V}\"" : w.V));
                Isolated(() => Run(body, power || cmd, depth + 1));
                return;
            }
            if (Interpreter.IsMatch(name) && words.FindIndex(i + 1, w => Eval.IsMatch(w.V)) is > 0 and var e && e + 1 < words.Count) { Code(words[e + 1].V, Hashed.IsMatch(name), line, depth); return; }
        }
    }

    /// <summary>입력으로 넘기는 글. 셸이나 언어 실행기가 받으면 실행되는 것이고, 아니면 저장하거나 보여주는 글이다.</summary>
    void Feed(List<Step> steps, int n, List<Word> words, string line, bool ps, int depth)
    {
        foreach (var w in words)                                             // 앞에서 저장한 파일을 이어서 실행한다
        {
            var file = File(w.V);
            if (!saved.TryGetValue(file, out var text) || w != words[Math.Max(0, Start(words))] && !words.Any(x => Base(x) is var b && (Shells.Contains(b) || Interpreter.IsMatch(b)))) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var shell = words.Any(x => Shells.Contains(Base(x)));
            if (ext is ".sh" or ".bash" or ".ps1" or ".bat" or ".cmd" || shell) { saved.Remove(file); Isolated(() => Run(text, ext is ".ps1" or ".bat" or ".cmd", depth + 1)); }
            else if (ext is ".js" or ".mjs" or ".cjs" or ".ts" or ".mts" or ".py" or ".rb" or ".pl" or ".php" || words.Any(x => Interpreter.IsMatch(Base(x)))) { saved.Remove(file); Code(text, ext is ".py" or ".rb" or ".pl", line, depth); }
        }

        var st = steps[n];
        var texts = st.Input.Concat(st.Words.Where(w => w.Redirect == 's').Select(w => w.V)).ToList();
        var direct = texts.Count > 0;
        if (words.Count > 0 && (Printers.Contains(Base(words[0])) || words[0].Quoted && words.Count == 1)) texts.Add(string.Join(" ", words.Skip(words[0].Quoted ? 0 : 1).Select(w => w.V)));
        if (texts.Count == 0) return;
        var files = new List<string>();
        for (var k = n; k < steps.Count; k++)
        {
            var at = steps[k].Words.Where(w => w.Redirect == '\0').ToList();
            if (k > n || direct)
                foreach (var w in at)
                {
                    var name = Base(w);
                    if (Shells.Contains(name)) { foreach (var t in texts) Isolated(() => Run(t, name.StartsWith('p') || name == "cmd", depth + 1)); return; }
                    if (Interpreter.IsMatch(name)) { foreach (var t in texts) Code(t, Hashed.IsMatch(name), line, depth); return; }
                    if (name == "?" && w == at[0]) { foreach (var t in texts) Code(t, Regex.IsMatch(t, @"^\s*(?:import \w+|from \w+ import|def )", RegexOptions.Multiline), line, depth); return; }
                }
            files.AddRange(steps[k].Words.Where(w => w.Redirect == '>').Select(w => File(w.V)));
            if (at.Count > 0 && Savers.Contains(Base(at[0]))) files.AddRange(at.Skip(1).Where(w => !w.V.StartsWith('-')).Select(w => File(w.V)));
            if (steps[k].After != "|") break;
        }
        foreach (var f in files) saved[f] = string.Join("\n", texts);
    }
    static string File(string v) => v[(v.LastIndexOfAny(['/', '\\']) + 1)..];

    // ---------- 프로그램 코드 ----------
    static readonly Regex Call = new(@"(?<![\w$])(?:exec|execSync|execFile|execFileSync|spawn|spawnSync|system|popen|Popen|run|call|check_call|check_output|shell_exec)\s*\("),
        Erase = new(@"\b(?:rmtree|rmSync)\s*\(\s*(?:\uE003(\d+)\uE004|([A-Za-z_$][\w$]*))?\s*([,)])?"), Tagged = new(@"(?<![\w$])\$\uE003(\d+)\uE004");

    /// <summary>바로 실행하는 JS나 Python. 문자열은 빼고 지우는 함수와 다른 명령을 실행하는 함수만 본다.</summary>
    void Code(string text, bool hash, string line, int depth)
    {
        if (depth > 8) throw new InvalidOperationException();
        var lits = new List<string>();
        var sb = new StringBuilder();
        Scan(text, hash, sb, lits, 0);
        var code = sb.ToString();
        foreach (Match m in Erase.Matches(code))
        {
            var path = !m.Groups[3].Success ? null : m.Groups[1].Success ? lits[int.Parse(m.Groups[1].Value)] : null;
            if (path == null && m.Groups[3].Success && m.Groups[2].Success)
            {
                var name = Regex.Escape(m.Groups[2].Value);
                var set = Regex.Matches(code, $@"(?<![\w$.]){name}\s*=(?![=>])\s*(?:\uE003(\d+)\uE004(?=\s*(?:[;,)\n]|$))|((?:await\s+)?[\w.]*mkdtemp(?:Sync)?\s*\())?");
                if (set.Count == 1 && set[0].Groups[2].Success) continue;       // 방금 새로 만든 임시 폴더
                if (set.Count == 1 && set[0].Groups[1].Success) path = lits[int.Parse(set[0].Groups[1].Value)];
            }
            if ((path == null || path.Contains('{') ? NoTarget : Unsafe(path)) is { } why) Deletes.Add((line, why));
        }
        foreach (Match m in Call.Matches(code))
        {
            int e = m.Index + m.Length, open = 1;
            for (; e < code.Length && open > 0; e++) open += code[e] == '(' ? 1 : code[e] == ')' ? -1 : 0;
            var args = Regex.Matches(code[(m.Index + m.Length)..e], @"\uE003(\d+)\uE004").Select(x => lits[int.Parse(x.Groups[1].Value)]).ToList();
            if (args.Count == 0) continue;
            var body = Regex.IsMatch(args[0], @"\s") ? args[0] : string.Join(" ", args.Select(a => Regex.IsMatch(a, @"^[\w./:\\=~+-]*$") ? a : "'" + a.Replace("'", "") + "'"));
            Isolated(() => Run(body, false, depth + 1));
        }
        foreach (Match m in Tagged.Matches(code)) Isolated(() => Run(lits[int.Parse(m.Groups[1].Value)], false, depth + 1));
    }

    /// <summary>문자열을 번호로 바꾸고 주석을 뺀다.</summary>
    void Scan(string s, bool hash, StringBuilder code, List<string> lits, int depth)
    {
        void Literal(string t) { code.Append(LitStart).Append(lits.Count).Append(LitEnd); lits.Add(t.Replace(@"\\", @"\").Replace("\\\"", "\"").Replace(@"\'", "'").Replace(@"\n", "\n")); }
        for (var i = 0; i < s.Length; i++)
        {
            Spend();
            char c = s[i], next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (hash ? c == '#' : c == '/' && next == '/') { while (i + 1 < s.Length && s[i + 1] != '\n') i++; continue; }
            if (!hash && c == '/' && next == '*') { var e = s.IndexOf("*/", i + 2); i = e < 0 ? s.Length : e + 1; continue; }
            if (!hash && c == '/' && Pattern(code))
            {
                var e = RegexEnd(s, i);
                if (e > 0) { Literal(""); i = e; continue; }
            }
            if (hash && c is '"' or '\'' && i + 2 < s.Length && next == c && s[i + 2] == c)
            {
                var e = s.IndexOf(new string(c, 3), i + 3);
                if (e > 0) { Literal(s[(i + 3)..e]); i = e + 2; continue; }
            }
            if (c is '"' or '\'' || !hash && c == '`')
            {
                var inner = new List<string>();
                var e = StringEnd(s, i, inner);
                if (e > 0)
                {
                    Literal(s[(i + 1)..e]);
                    i = e;
                    if (depth < 8) foreach (var x in inner) { code.Append(" ;"); Scan(x, hash, code, lits, depth + 1); code.Append("; "); }   // `${실행되는 식}`
                    continue;
                }
            }
            code.Append(c);
        }
    }

    /// <summary>여기의 / 가 나누기가 아니라 정규식의 시작인가.</summary>
    static bool Pattern(StringBuilder code)
    {
        var i = code.Length - 1;
        while (i >= 0 && code[i] is ' ' or '\t') i--;
        return i < 0 || "(,=:[!&|?{};+-*%~^<>\n".Contains(code[i]) || Regex.IsMatch(code.ToString(Math.Max(0, i - 8), Math.Min(9, i + 1)), @"\b(?:return|typeof|case|in|of)$");
    }
    static int RegexEnd(string s, int i)
    {
        var set = false;
        for (var j = i + 1; j < s.Length && s[j] != '\n'; j++)
        {
            if (s[j] == '\\') j++;
            else if (s[j] == '[') set = true;
            else if (s[j] == ']') set = false;
            else if (s[j] == '/' && !set) return j;
        }
        return -1;
    }
    int StringEnd(string s, int i, List<string> inner)
    {
        var q = s[i];
        for (var j = i + 1; j < s.Length; j++)
        {
            Spend();
            if (s[j] == '\\') { j++; continue; }
            if (s[j] == q) return j;
            if (q != '`') { if (s[j] == '\n') return -1; continue; }
            if (s[j] != '$' || j + 1 >= s.Length || s[j + 1] != '{') continue;
            var open = 1;
            var from = j + 2;
            for (j = from; j < s.Length && open > 0; j++)
            {
                Spend();
                if (s[j] is '"' or '\'' or '`' && StringEnd(s, j, []) is > 0 and var e) { j = e; continue; }
                open += s[j] == '{' ? 1 : s[j] == '}' ? -1 : 0;
            }
            j--;
            if (open > 0) return -1;
            inner.Add(s[from..j]);
        }
        return -1;
    }
}
