using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Aether.Capabilities.Registry;
using Aether.Core.Protocols;

namespace Aether.Core.Execution
{
    /// <summary>
    /// 声明式协议的 <c>when</c> 条件求值器。
    ///
    /// 为什么自己写而不引第三方：
    ///   · DataTable.Compute 只做算术，不支持 file.exists() 这类函数调用
    ///   · Roslyn 脚本能跑任意 C#，等于让 actions.json 变成可执行代码，
    ///     对"从仓库拉下来的 JSON"来说代价太大（编译器本身也占 20 MB）
    ///
    /// 文法（递归下降，无副作用，所有函数只读）：
    /// <code>
    /// expr    := or
    /// or      := and ( '||' and )*
    /// and     := unary ( '&amp;&amp;' unary )*
    /// unary   := '!' unary | primary [ compOp primary ]
    /// primary := '(' expr ')' | ident '(' args? ')' | string | number | true | false
    /// compOp  := '==' | '!=' | '&gt;=' | '&lt;=' | '&gt;' | '&lt;'
    /// </code>
    ///
    /// 内置函数（字符串参数会自动展开 ${VAR}）：
    ///   file.exists(p) / dir.exists(p) / file.size(p)
    ///   reg.exists(hive,key[,name]) / reg.read(hive,key,name)
    ///   proc.running(name) / svc.running(name)
    ///   is.admin() / env(name) / cfg(path)
    /// </summary>
    public static class ExprEval
    {
        /// <summary>内置函数白名单。写错名字在加载期就被拒绝，不留到运行期。</summary>
        private static readonly HashSet<string> KnownFuncs = new HashSet<string>(StringComparer.Ordinal)
        {
            "file.exists", "dir.exists", "file.size",
            "reg.exists", "reg.read",
            "proc.running", "svc.running",
            "is.admin", "env", "cfg"
        };

        /// <summary>空表达式视为恒真（没写 when 就总是执行）。</summary>
        public static bool Eval(string expr, IContext ctx, string protocolId, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(expr)) return true;
            if (ctx == null) { error = "上下文为空"; return false; }

            try
            {
                var p = new Parser(expr, ctx, protocolId);
                var v = p.ParseExpr();
                p.ExpectEnd();
                return ToBool(v);
            }
            catch (ExprException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>语法检查：只验证能不能解析，不真正执行函数。用于加载期校验。</summary>
        public static bool Check(string expr, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(expr)) return true;
            try
            {
                var p = new Parser(expr, null, null, syntaxOnly: true);
                p.ParseExpr();
                p.ExpectEnd();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool ToBool(Value v)
        {
            if (v == null) return false;
            if (v.Kind == ValueKind.Bool) return v.Bool;
            if (v.Kind == ValueKind.Number) return Math.Abs(v.Number) > double.Epsilon;
            var s = v.Str ?? string.Empty;
            if (bool.TryParse(s, out var b)) return b;
            if (s.Length == 0) return false;
            if (s == "0") return false;
            return true;
        }

        // ================================================================ 值

        private enum ValueKind { Bool, Number, Str }

        private sealed class Value
        {
            public ValueKind Kind;
            public bool Bool;
            public double Number;
            public string Str;

            public static Value Of(bool b) => new Value { Kind = ValueKind.Bool, Bool = b };
            public static Value Of(double d) => new Value { Kind = ValueKind.Number, Number = d };
            public static Value Of(string s) => new Value { Kind = ValueKind.Str, Str = s ?? string.Empty };

            public string AsString() => Kind switch
            {
                ValueKind.Bool => Bool ? "true" : "false",
                ValueKind.Number => Number.ToString(CultureInfo.InvariantCulture),
                _ => Str
            };
        }

        private sealed class ExprException : Exception
        {
            public ExprException(string msg) : base(msg) { }
        }

        // ================================================================ 词法

        private enum TokKind { Ident, Str, Num, Op, LParen, RParen, Comma, End }

        private struct Token
        {
            public TokKind Kind;
            public string Text;
            public double Num;
            public int Pos;
        }

        private static List<Token> Tokenize(string src)
        {
            var list = new List<Token>();
            int i = 0;

            while (i < src.Length)
            {
                char c = src[i];

                if (char.IsWhiteSpace(c)) { i++; continue; }

                // 字符串
                if (c == '\'' || c == '"')
                {
                    char quote = c;
                    int start = i;
                    i++;
                    var sb = new StringBuilder();
                    while (i < src.Length && src[i] != quote)
                    {
                        // 只认 \' \" \\ 三种转义。
                        // 不能把任何 \x 都当转义 —— Windows 路径里全是反斜杠，
                        // 'D:\data\x.txt' 被吃掉反斜杠就变成 D:datax.txt。
                        if (src[i] == '\\' && i + 1 < src.Length &&
                            (src[i + 1] == quote || src[i + 1] == '\\' || src[i + 1] == '\'' || src[i + 1] == '"'))
                        {
                            i++;
                            sb.Append(src[i]);
                        }
                        else sb.Append(src[i]);
                        i++;
                    }
                    if (i >= src.Length)
                        throw new ExprException($"位置 {start}：字符串没有闭合");
                    i++; // 吃掉结束引号
                    list.Add(new Token { Kind = TokKind.Str, Text = sb.ToString(), Pos = start });
                    continue;
                }

                // 数字
                if (char.IsDigit(c) || (c == '-' && i + 1 < src.Length && char.IsDigit(src[i + 1])))
                {
                    int start = i;
                    if (c == '-') i++;
                    while (i < src.Length && (char.IsDigit(src[i]) || src[i] == '.')) i++;
                    var text = src.Substring(start, i - start);
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                        throw new ExprException($"位置 {start}：数字格式错误 {text}");
                    list.Add(new Token { Kind = TokKind.Num, Num = d, Text = text, Pos = start });
                    continue;
                }

                // 标识符（允许点号，如 file.exists）
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < src.Length && (char.IsLetterOrDigit(src[i]) || src[i] == '_' || src[i] == '.')) i++;
                    list.Add(new Token { Kind = TokKind.Ident, Text = src.Substring(start, i - start), Pos = start });
                    continue;
                }

                switch (c)
                {
                    case '(': list.Add(new Token { Kind = TokKind.LParen, Text = "(", Pos = i }); i++; continue;
                    case ')': list.Add(new Token { Kind = TokKind.RParen, Text = ")", Pos = i }); i++; continue;
                    case ',': list.Add(new Token { Kind = TokKind.Comma, Text = ",", Pos = i }); i++; continue;
                    case '!':
                        if (i + 1 < src.Length && src[i + 1] == '=')
                        { list.Add(new Token { Kind = TokKind.Op, Text = "!=", Pos = i }); i += 2; }
                        else
                        { list.Add(new Token { Kind = TokKind.Op, Text = "!", Pos = i }); i++; }
                        continue;
                    case '&':
                        if (i + 1 < src.Length && src[i + 1] == '&')
                        { list.Add(new Token { Kind = TokKind.Op, Text = "&&", Pos = i }); i += 2; continue; }
                        throw new ExprException($"位置 {i}：单个 & 不合法，逻辑与要写 &&");
                    case '|':
                        if (i + 1 < src.Length && src[i + 1] == '|')
                        { list.Add(new Token { Kind = TokKind.Op, Text = "||", Pos = i }); i += 2; continue; }
                        throw new ExprException($"位置 {i}：单个 | 不合法，逻辑或要写 ||");
                    case '=':
                        if (i + 1 < src.Length && src[i + 1] == '=')
                        { list.Add(new Token { Kind = TokKind.Op, Text = "==", Pos = i }); i += 2; continue; }
                        throw new ExprException($"位置 {i}：单个 = 不合法，相等要写 ==");
                    case '>':
                        if (i + 1 < src.Length && src[i + 1] == '=')
                        { list.Add(new Token { Kind = TokKind.Op, Text = ">=", Pos = i }); i += 2; continue; }
                        list.Add(new Token { Kind = TokKind.Op, Text = ">", Pos = i }); i++; continue;
                    case '<':
                        if (i + 1 < src.Length && src[i + 1] == '=')
                        { list.Add(new Token { Kind = TokKind.Op, Text = "<=", Pos = i }); i += 2; continue; }
                        list.Add(new Token { Kind = TokKind.Op, Text = "<", Pos = i }); i++; continue;
                    default:
                        throw new ExprException($"位置 {i}：不认识的字符 '{c}'");
                }
            }

            list.Add(new Token { Kind = TokKind.End, Text = "", Pos = src.Length });
            return list;
        }

        // ================================================================ 语法

        private sealed class Parser
        {
            private readonly List<Token> _t;
            private readonly IContext _ctx;
            private readonly string _protocolId;
            private readonly bool _syntaxOnly;
            private int _i;

            public Parser(string src, IContext ctx, string protocolId, bool syntaxOnly = false)
            {
                _t = Tokenize(src);
                _ctx = ctx;
                _protocolId = protocolId;
                _syntaxOnly = syntaxOnly;
            }

            private Token Cur => _t[_i];

            private bool TakeOp(string op)
            {
                if (Cur.Kind == TokKind.Op && Cur.Text == op) { _i++; return true; }
                return false;
            }

            public void ExpectEnd()
            {
                if (Cur.Kind != TokKind.End)
                    throw new ExprException($"位置 {Cur.Pos}：多余的 '{Cur.Text}'");
            }

            public Value ParseExpr() => ParseOr();

            private Value ParseOr()
            {
                var left = ParseAnd();
                while (TakeOp("||"))
                {
                    var right = ParseAnd();
                    left = Value.Of(ToBool(left) || ToBool(right));
                }
                return left;
            }

            private Value ParseAnd()
            {
                var left = ParseUnary();
                while (TakeOp("&&"))
                {
                    var right = ParseUnary();
                    left = Value.Of(ToBool(left) && ToBool(right));
                }
                return left;
            }

            private Value ParseUnary()
            {
                if (TakeOp("!"))
                {
                    var v = ParseUnary();
                    return Value.Of(!ToBool(v));
                }

                var left = ParsePrimary();

                if (Cur.Kind == TokKind.Op)
                {
                    var op = Cur.Text;
                    if (op == "==" || op == "!=" || op == ">" || op == ">=" || op == "<" || op == "<=")
                    {
                        _i++;
                        var right = ParsePrimary();
                        return Value.Of(Compare(left, right, op));
                    }
                }
                return left;
            }

            private static bool Compare(Value a, Value b, string op)
            {
                // 两边都能当数字 → 数值比较；否则字符串比较
                bool numeric = a.Kind == ValueKind.Number && b.Kind == ValueKind.Number;

                if (!numeric &&
                    (a.Kind == ValueKind.Number || a.Kind == ValueKind.Str) &&
                    (b.Kind == ValueKind.Number || b.Kind == ValueKind.Str) &&
                    a.Kind != b.Kind)
                {
                    // 一边数字一边字符串，按字符串比，最不容易出意外
                    numeric = false;
                }

                int cmp;
                if (numeric)
                {
                    cmp = a.Number.CompareTo(b.Number);
                }
                else
                {
                    cmp = string.Compare(a.AsString(), b.AsString(), StringComparison.OrdinalIgnoreCase);
                }

                return op switch
                {
                    "==" => cmp == 0,
                    "!=" => cmp != 0,
                    ">"  => cmp > 0,
                    ">=" => cmp >= 0,
                    "<"  => cmp < 0,
                    "<=" => cmp <= 0,
                    _ => false
                };
            }

            private Value ParsePrimary()
            {
                var tok = Cur;

                if (tok.Kind == TokKind.LParen)
                {
                    _i++;
                    var v = ParseExpr();
                    if (Cur.Kind != TokKind.RParen)
                        throw new ExprException($"位置 {Cur.Pos}：缺少右括号");
                    _i++;
                    return v;
                }

                if (tok.Kind == TokKind.Str) { _i++; return Value.Of(tok.Text); }
                if (tok.Kind == TokKind.Num) { _i++; return Value.Of(tok.Num); }

                if (tok.Kind == TokKind.Ident)
                {
                    _i++;

                    // true / false 字面量
                    if (string.Equals(tok.Text, "true", StringComparison.OrdinalIgnoreCase))
                        return Value.Of(true);
                    if (string.Equals(tok.Text, "false", StringComparison.OrdinalIgnoreCase))
                        return Value.Of(false);

                    if (Cur.Kind == TokKind.LParen)
                    {
                        _i++;
                        var args = new List<string>();
                        if (Cur.Kind != TokKind.RParen)
                        {
                            while (true)
                            {
                                var a = ParseExpr();
                                args.Add(a.AsString());
                                if (Cur.Kind == TokKind.Comma) { _i++; continue; }
                                break;
                            }
                        }
                        if (Cur.Kind != TokKind.RParen)
                            throw new ExprException($"位置 {Cur.Pos}：函数 {tok.Text} 缺少右括号");
                        _i++;
                        return CallFunc(tok.Text, args, tok.Pos);
                    }

                    // 不带括号的标识符：当成环境变量名，省得写 env(...)
                    if (_syntaxOnly) return Value.Of(string.Empty);
                    return Value.Of(Environment.GetEnvironmentVariable(tok.Text) ?? string.Empty);
                }

                throw new ExprException($"位置 {tok.Pos}：这里是 '{tok.Text}'，应该是一个值或函数调用");
            }

            private Value CallFunc(string name, List<string> args, int pos)
            {
                var n = name.ToLowerInvariant();

                if (_syntaxOnly)
                {
                    // 语法检查阶段不读文件，但函数名必须校验 ——
                    // 写错函数名如果只在运行时才发现，声明式模块就等于随时可能炸。
                    if (!KnownFuncs.Contains(n))
                        throw new ExprException($"位置 {pos}：未知函数 {name}()");
                    return Value.Of(true);
                }

                // 所有字符串参数统一展开 ${VAR}
                for (int k = 0; k < args.Count; k++)
                    args[k] = PathExpander.Expand(args[k], _ctx, _protocolId);

                switch (n)
                {
                    case "file.exists":
                        NeedArgs(name, args, 1, pos);
                        return Value.Of(File.Exists(args[0]));

                    case "dir.exists":
                        NeedArgs(name, args, 1, pos);
                        return Value.Of(Directory.Exists(args[0]));

                    case "file.size":
                        NeedArgs(name, args, 1, pos);
                        try { return Value.Of(File.Exists(args[0]) ? new FileInfo(args[0]).Length : 0); }
                        catch { return Value.Of(0d); }

                    case "reg.exists":
                    {
                        if (args.Count < 2 || args.Count > 3)
                            throw new ExprException($"位置 {pos}：reg.exists 需要 2 或 3 个参数");
                        var hive = ParseHive(args[0], pos);
                        var key = args[1];
                        var valueName = args.Count == 3 ? args[2] : null;
                        return Value.Of(valueName == null
                            ? _ctx.Registry.KeyExists(hive, key)
                            : _ctx.Registry.ValueExists(hive, key, valueName));
                    }

                    case "reg.read":
                    {
                        NeedArgs(name, args, 3, pos);
                        var hive = ParseHive(args[0], pos);
                        var v = _ctx.Registry.GetString(hive, args[1], args[2], null);
                        return Value.Of(v ?? string.Empty);
                    }

                    case "proc.running":
                        NeedArgs(name, args, 1, pos);
                        return Value.Of(_ctx.Processes.IsRunning(args[0]));

                    case "svc.running":
                    {
                        NeedArgs(name, args, 1, pos);
                        var st = _ctx.Processes.GetServiceState(args[0]);
                        return Value.Of(string.Equals(st, "RUNNING", StringComparison.OrdinalIgnoreCase));
                    }

                    case "is.admin":
                        return Value.Of(_ctx.IsElevated);

                    case "env":
                        NeedArgs(name, args, 1, pos);
                        return Value.Of(Environment.GetEnvironmentVariable(args[0]) ?? string.Empty);

                    case "cfg":
                    {
                        NeedArgs(name, args, 1, pos);
                        if (string.IsNullOrWhiteSpace(_protocolId)) return Value.Of(string.Empty);
                        var expanded = PathExpander.Expand("${cfg." + args[0] + "}", _ctx, _protocolId);
                        // 没替换成功会原样返回 ${cfg.x}
                        return Value.Of(expanded.StartsWith("${cfg.", StringComparison.OrdinalIgnoreCase)
                            ? string.Empty : expanded);
                    }

                    default:
                        throw new ExprException($"位置 {pos}：未知函数 {name}()");
                }
            }

            private static void NeedArgs(string name, List<string> args, int min, int pos)
            {
                if (args.Count < min)
                    throw new ExprException($"位置 {pos}：{name}() 至少需要 {min} 个参数");
            }

            private static Hive ParseHive(string s, int pos)
            {
                s = (s ?? string.Empty).Trim();
                switch (s.ToUpperInvariant())
                {
                    case "HKCU": case "HKEY_CURRENT_USER":  return Hive.HKCU;
                    case "HKLM": case "HKEY_LOCAL_MACHINE": return Hive.HKLM;
                    case "HKCR": case "HKEY_CLASSES_ROOT":  return Hive.HKCR;
                    case "HKU":  case "HKEY_USERS":         return Hive.HKU;
                    case "HKCC": case "HKEY_CURRENT_CONFIG": return Hive.HKCC;
                    default:
                        throw new ExprException($"位置 {pos}：不认识的注册表根 {s}，用 HKCU/HKLM/HKCR/HKU/HKCC");
                }
            }
        }
    }
}
