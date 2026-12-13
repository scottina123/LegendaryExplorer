using System;
using System.Collections.Generic;
using System.Text;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.NodeView
{
    /// <summary>
    /// Lightweight fallback UnrealScript body parser used when full FileLib semantic AST statements
    /// are unavailable (for example, outline-only parses or standalone source snippets).
    /// </summary>
    internal static class ScriptFallbackBodyParser
    {
        internal abstract record ParsedStmt;
        internal sealed record ParsedLocal(string Declaration) : ParsedStmt;
        internal sealed record ParsedAssign(string Target, string Value) : ParsedStmt;
        internal sealed record ParsedCall(string Expression) : ParsedStmt;
        internal sealed record ParsedIf(string Condition, List<ParsedStmt> ThenBranch, List<ParsedStmt> ElseBranch) : ParsedStmt;
        internal sealed record ParsedFor(string Init, string Condition, string Update, List<ParsedStmt> Body) : ParsedStmt;
        internal sealed record ParsedWhile(string Condition, List<ParsedStmt> Body) : ParsedStmt;
        internal sealed record ParsedForEach(string Iterator, List<ParsedStmt> Body) : ParsedStmt;
        internal sealed record ParsedDoUntil(string Condition, List<ParsedStmt> Body) : ParsedStmt;
        internal sealed record ParsedSwitchCase(string Value, bool IsDefault, List<ParsedStmt> Body);
        internal sealed record ParsedSwitch(string Expression, List<ParsedSwitchCase> Cases) : ParsedStmt;
        internal sealed record ParsedReturn(string Value) : ParsedStmt;
        internal sealed record ParsedBreak() : ParsedStmt;
        internal sealed record ParsedContinue() : ParsedStmt;
        internal sealed record ParsedStop() : ParsedStmt;
        internal sealed record ParsedGoto(string Target) : ParsedStmt;
        internal sealed record ParsedLabel(string Name) : ParsedStmt;
        internal sealed record ParsedAssert(string Condition) : ParsedStmt;
        internal sealed record ParsedComment(string Text) : ParsedStmt;
        internal sealed record ParsedProperty(string Name, string Value) : ParsedStmt;
        internal sealed record ParsedSubobject(string ClassName, string ObjectName, bool IsTemplate, List<ParsedStmt> Body) : ParsedStmt;

        internal static List<ParsedStmt> ParseDefaultsBody(string bodyInnerText)
        {
            var result = new List<ParsedStmt>();
            if (string.IsNullOrWhiteSpace(bodyInnerText))
            {
                return result;
            }

            string[] lines = bodyInnerText.Replace("\r\n", "\n").Split('\n');
            int index = 0;
            ParseDefaultsLines(lines, ref index, result, stopAtEndObject: false);
            return result;
        }

        private static void ParseDefaultsLines(string[] lines, ref int index, List<ParsedStmt> target, bool stopAtEndObject)
        {
            while (index < lines.Length)
            {
                string trimmed = lines[index].Trim();
                index++;

                if (string.IsNullOrEmpty(trimmed) || trimmed is "{" or "}")
                {
                    continue;
                }

                if (trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    target.Add(new ParsedComment(trimmed[2..].Trim()));
                    continue;
                }

                if (stopAtEndObject &&
                    (trimmed.StartsWith("End Object", StringComparison.OrdinalIgnoreCase) ||
                     trimmed.StartsWith("End Template", StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                if (trimmed.StartsWith("Begin Object", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("Begin Template", StringComparison.OrdinalIgnoreCase))
                {
                    bool isTemplate = trimmed.StartsWith("Begin Template", StringComparison.OrdinalIgnoreCase);
                    string className = ExtractSubobjectAttr(trimmed, "Class") ?? "Object";
                    string objName = ExtractSubobjectAttr(trimmed, "Name") ?? "Subobject0";
                    var childItems = new List<ParsedStmt>();
                    ParseDefaultsLines(lines, ref index, childItems, stopAtEndObject: true);
                    target.Add(new ParsedSubobject(className, objName, isTemplate, childItems));
                    continue;
                }

                // Multi-line parenthesized struct/array values: accumulate lines until parens balance
                string combined = trimmed;
                while (CountNetParens(combined) > 0 && index < lines.Length)
                {
                    combined += " " + lines[index].Trim();
                    index++;
                }

                string cleaned = combined.EndsWith(';') ? combined[..^1].TrimEnd() : combined;
                if (TrySplitSimpleAssignment(cleaned, out string propName, out string propVal))
                {
                    target.Add(new ParsedProperty(propName, propVal));
                }
            }
        }

        private static string ExtractSubobjectAttr(string headerLine, string key)
        {
            int idx = headerLine.IndexOf(key + "=", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            int start = idx + key.Length + 1;
            int end = start;
            while (end < headerLine.Length && !char.IsWhiteSpace(headerLine[end])) end++;
            return headerLine[start..end].Trim('\'', '"');
        }

        private static int CountNetParens(string s)
        {
            int net = 0;
            bool inStr = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (inStr)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') inStr = true;
                else if (c == '(') net++;
                else if (c == ')') net--;
            }
            return net;
        }

        internal static (List<string> Locals, List<ParsedStmt> Statements) ParseBody(string bodyInnerText)
        {
            var locals = new List<string>();
            var stmts = new List<ParsedStmt>();
            if (string.IsNullOrWhiteSpace(bodyInnerText))
            {
                return (locals, stmts);
            }

            int pos = 0;
            List<ParsedStmt> all = ParseStatementList(bodyInnerText, ref pos, bodyInnerText.Length);
            foreach (ParsedStmt stmt in all)
            {
                if (stmt is ParsedLocal loc)
                {
                    locals.Add(loc.Declaration);
                }
                else
                {
                    stmts.Add(stmt);
                }
            }

            return (locals, stmts);
        }

        /// <summary>
        /// Finds the matching brace span { ... } starting at or after <paramref name="searchStart"/> in <paramref name="source"/>.
        /// Respects strings, names, and comments.
        /// </summary>
        internal static bool TryFindBraceSpan(string source, int searchStart, out int openBrace, out int closeBrace)
        {
            openBrace = -1;
            closeBrace = -1;
            if (string.IsNullOrEmpty(source) || searchStart < 0 || searchStart >= source.Length)
            {
                return false;
            }

            int i = searchStart;
            int depth = 0;
            while (i < source.Length)
            {
                if (SkipCommentOrString(source, ref i))
                {
                    continue;
                }

                char c = source[i];
                if (c == '{')
                {
                    if (depth == 0)
                    {
                        openBrace = i;
                    }
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0 && openBrace >= 0)
                    {
                        closeBrace = i;
                        return true;
                    }
                    if (depth < 0)
                    {
                        return false;
                    }
                }
                i++;
            }

            return false;
        }

        private static List<ParsedStmt> ParseStatementList(string text, ref int pos, int end)
        {
            var result = new List<ParsedStmt>();
            while (pos < end)
            {
                SkipWhitespace(text, ref pos, end);
                if (pos >= end) break;

                if (text[pos] == ';')
                {
                    pos++;
                    continue;
                }

                if (text[pos] == '}')
                {
                    break;
                }

                ParsedStmt stmt = ParseSingleStatement(text, ref pos, end);
                if (stmt != null)
                {
                    result.Add(stmt);
                }
                else
                {
                    pos++;
                }
            }
            return result;
        }

        private static ParsedStmt ParseSingleStatement(string text, ref int pos, int end)
        {
            SkipWhitespace(text, ref pos, end);
            if (pos >= end) return null;

            // Single-line comment
            if (pos + 1 < end && text[pos] == '/' && text[pos + 1] == '/')
            {
                int start = pos + 2;
                while (pos < end && text[pos] != '\n' && text[pos] != '\r') pos++;
                return new ParsedComment(text[start..pos].Trim());
            }

            // Block comment
            if (pos + 1 < end && text[pos] == '/' && text[pos + 1] == '*')
            {
                int start = pos + 2;
                int close = text.IndexOf("*/", start, StringComparison.Ordinal);
                if (close < 0 || close >= end)
                {
                    pos = end;
                    return new ParsedComment(text[start..end].Trim());
                }
                pos = close + 2;
                return new ParsedComment(text[start..close].Trim());
            }

            // Nested block { ... }
            if (text[pos] == '{')
            {
                if (TryFindBraceSpan(text, pos, out int open, out int close) && close < end)
                {
                    int innerPos = open + 1;
                    List<ParsedStmt> blockStmts = ParseStatementList(text, ref innerPos, close);
                    pos = close + 1;
                    return blockStmts.Count == 1 ? blockStmts[0] : new ParsedIf("true", blockStmts, null);
                }
            }

            // Keyword checks
            if (MatchKeyword(text, pos, end, "if"))
            {
                pos += 2;
                string cond = ReadParenExpression(text, ref pos, end);
                List<ParsedStmt> thenBranch = ParseBlockOrSingle(text, ref pos, end);
                List<ParsedStmt> elseBranch = null;
                int saved = pos;
                SkipWhitespace(text, ref saved, end);
                if (MatchKeyword(text, saved, end, "else"))
                {
                    pos = saved + 4;
                    elseBranch = ParseBlockOrSingle(text, ref pos, end);
                }
                return new ParsedIf(cond, thenBranch, elseBranch);
            }

            if (MatchKeyword(text, pos, end, "for"))
            {
                pos += 3;
                string header = ReadParenExpression(text, ref pos, end);
                string[] parts = SplitTopLevelSemicolons(header);
                string init = parts.Length > 0 ? parts[0].Trim() : string.Empty;
                string cond = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                string update = parts.Length > 2 ? parts[2].Trim() : string.Empty;
                List<ParsedStmt> body = ParseBlockOrSingle(text, ref pos, end);
                return new ParsedFor(init, cond, update, body);
            }

            if (MatchKeyword(text, pos, end, "while"))
            {
                pos += 5;
                string cond = ReadParenExpression(text, ref pos, end);
                List<ParsedStmt> body = ParseBlockOrSingle(text, ref pos, end);
                return new ParsedWhile(cond, body);
            }

            if (MatchKeyword(text, pos, end, "foreach"))
            {
                pos += 7;
                string iter = ReadUntilBlockOrStatement(text, ref pos, end).Trim();
                List<ParsedStmt> body = ParseBlockOrSingle(text, ref pos, end);
                return new ParsedForEach(iter, body);
            }

            if (MatchKeyword(text, pos, end, "do"))
            {
                pos += 2;
                List<ParsedStmt> body = ParseBlockOrSingle(text, ref pos, end);
                SkipWhitespace(text, ref pos, end);
                string cond = "true";
                if (MatchKeyword(text, pos, end, "until"))
                {
                    pos += 5;
                    cond = ReadParenExpression(text, ref pos, end);
                    SkipWhitespace(text, ref pos, end);
                    if (pos < end && text[pos] == ';') pos++;
                }
                return new ParsedDoUntil(cond, body);
            }

            if (MatchKeyword(text, pos, end, "switch"))
            {
                pos += 6;
                string switchExpr = ReadParenExpression(text, ref pos, end);
                SkipWhitespace(text, ref pos, end);
                var cases = new List<ParsedSwitchCase>();
                if (pos < end && text[pos] == '{' && TryFindBraceSpan(text, pos, out int open, out int close) && close < end)
                {
                    cases = ParseSwitchCases(text, open + 1, close);
                    pos = close + 1;
                }
                return new ParsedSwitch(switchExpr, cases);
            }

            if (MatchKeyword(text, pos, end, "local"))
            {
                string raw = ReadUntilSemicolon(text, ref pos, end).Trim();
                return new ParsedLocal(raw);
            }

            if (MatchKeyword(text, pos, end, "return"))
            {
                pos += 6;
                string val = ReadUntilSemicolon(text, ref pos, end).Trim();
                return new ParsedReturn(val);
            }

            if (MatchKeyword(text, pos, end, "break"))
            {
                pos += 5;
                ReadUntilSemicolon(text, ref pos, end);
                return new ParsedBreak();
            }

            if (MatchKeyword(text, pos, end, "continue"))
            {
                pos += 8;
                ReadUntilSemicolon(text, ref pos, end);
                return new ParsedContinue();
            }

            if (MatchKeyword(text, pos, end, "stop"))
            {
                pos += 4;
                ReadUntilSemicolon(text, ref pos, end);
                return new ParsedStop();
            }

            if (MatchKeyword(text, pos, end, "goto"))
            {
                pos += 4;
                string target = ReadUntilSemicolon(text, ref pos, end).Trim();
                return new ParsedGoto(target);
            }

            if (MatchKeyword(text, pos, end, "assert"))
            {
                pos += 6;
                string cond = ReadParenExpression(text, ref pos, end);
                SkipWhitespace(text, ref pos, end);
                if (pos < end && text[pos] == ';') pos++;
                return new ParsedAssert(cond);
            }

            // Label check: Identifier followed immediately by ':' (not '::')
            if (TryReadLabel(text, ref pos, end, out string labelName))
            {
                return new ParsedLabel(labelName);
            }

            // General statement up to ';'
            string stmtText = ReadUntilSemicolon(text, ref pos, end).Trim();
            if (string.IsNullOrWhiteSpace(stmtText))
            {
                return null;
            }

            if (TrySplitSimpleAssignment(stmtText, out string lhs, out string rhs))
            {
                return new ParsedAssign(lhs, rhs);
            }

            return new ParsedCall(stmtText);
        }

        private static List<ParsedSwitchCase> ParseSwitchCases(string text, int start, int end)
        {
            var cases = new List<ParsedSwitchCase>();
            int pos = start;
            ParsedSwitchCase currentCase = null;

            while (pos < end)
            {
                SkipWhitespace(text, ref pos, end);
                if (pos >= end) break;

                if (MatchKeyword(text, pos, end, "case"))
                {
                    pos += 4;
                    string val = ReadUntilColon(text, ref pos, end).Trim();
                    currentCase = new ParsedSwitchCase(val, IsDefault: false, []);
                    cases.Add(currentCase);
                    continue;
                }

                if (MatchKeyword(text, pos, end, "default"))
                {
                    pos += 7;
                    ReadUntilColon(text, ref pos, end);
                    currentCase = new ParsedSwitchCase(string.Empty, IsDefault: true, []);
                    cases.Add(currentCase);
                    continue;
                }

                ParsedStmt stmt = ParseSingleStatement(text, ref pos, end);
                if (stmt != null)
                {
                    if (currentCase == null)
                    {
                        currentCase = new ParsedSwitchCase(string.Empty, IsDefault: true, []);
                        cases.Add(currentCase);
                    }
                    currentCase.Body.Add(stmt);
                }
            }

            return cases;
        }

        private static List<ParsedStmt> ParseBlockOrSingle(string text, ref int pos, int end)
        {
            SkipWhitespace(text, ref pos, end);
            if (pos >= end) return [];

            if (text[pos] == '{' && TryFindBraceSpan(text, pos, out int open, out int close) && close < end)
            {
                int innerPos = open + 1;
                List<ParsedStmt> list = ParseStatementList(text, ref innerPos, close);
                pos = close + 1;
                return list;
            }

            ParsedStmt single = ParseSingleStatement(text, ref pos, end);
            return single != null ? [single] : [];
        }

        private static bool TrySplitSimpleAssignment(string stmt, out string lhs, out string rhs)
        {
            int depth = 0;
            bool inDouble = false;
            bool inSingle = false;

            for (int i = 0; i < stmt.Length; i++)
            {
                char c = stmt[i];
                if (inDouble)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inDouble = false;
                    continue;
                }
                if (inSingle)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '\'') inSingle = false;
                    continue;
                }

                if (c == '"') { inDouble = true; continue; }
                if (c == '\'') { inSingle = true; continue; }
                if (c is '(' or '[' or '{') { depth++; continue; }
                if (c is ')' or ']' or '}') { depth--; continue; }

                if (depth == 0 && c == '=')
                {
                    char prev = i > 0 ? stmt[i - 1] : '\0';
                    char next = i + 1 < stmt.Length ? stmt[i + 1] : '\0';
                    if (next == '=' || prev is '=' or '!' or '<' or '>' or '+' or '-' or '*' or '/' or '$' or '@' or '~')
                    {
                        if (next == '=') i++;
                        continue;
                    }

                    lhs = stmt[..i].Trim();
                    rhs = stmt[(i + 1)..].Trim();
                    return lhs.Length > 0 && rhs.Length > 0;
                }
            }

            lhs = null;
            rhs = null;
            return false;
        }

        private static bool TryReadLabel(string text, ref int pos, int end, out string labelName)
        {
            labelName = null;
            int i = pos;
            if (i >= end || !(char.IsLetter(text[i]) || text[i] == '_'))
            {
                return false;
            }

            while (i < end && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            string ident = text[pos..i];
            while (i < end && (text[i] == ' ' || text[i] == '\t')) i++;

            if (i < end && text[i] == ':' && (i + 1 >= end || text[i + 1] != ':'))
            {
                pos = i + 1;
                labelName = ident;
                return true;
            }

            return false;
        }

        private static string ReadParenExpression(string text, ref int pos, int end)
        {
            SkipWhitespace(text, ref pos, end);
            if (pos >= end || text[pos] != '(') return string.Empty;

            int start = pos + 1;
            int depth = 0;
            while (pos < end)
            {
                if (SkipCommentOrString(text, ref pos)) continue;
                if (text[pos] == '(') depth++;
                else if (text[pos] == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        string inner = text[start..pos].Trim();
                        pos++;
                        return inner;
                    }
                }
                pos++;
            }

            return text[start..end].Trim();
        }

        private static string ReadUntilBlockOrStatement(string text, ref int pos, int end)
        {
            int start = pos;
            int parenDepth = 0;
            while (pos < end)
            {
                if (SkipCommentOrString(text, ref pos)) continue;
                char c = text[pos];
                if (c == '(') parenDepth++;
                else if (c == ')')
                {
                    parenDepth--;
                    if (parenDepth == 0)
                    {
                        pos++;
                        return text[start..pos];
                    }
                }
                else if (parenDepth == 0 && (c == '{' || c == ';'))
                {
                    return text[start..pos];
                }
                pos++;
            }
            return text[start..end];
        }

        private static string ReadUntilSemicolon(string text, ref int pos, int end)
        {
            int start = pos;
            int parenDepth = 0;
            while (pos < end)
            {
                if (SkipCommentOrString(text, ref pos)) continue;
                char c = text[pos];
                if (c is '(' or '[') parenDepth++;
                else if (c is ')' or ']') parenDepth = Math.Max(0, parenDepth - 1);
                else if (parenDepth == 0 && (c == ';' || c == '}'))
                {
                    string res = text[start..pos];
                    if (c == ';') pos++;
                    return res;
                }
                pos++;
            }
            return text[start..end];
        }

        private static string ReadUntilColon(string text, ref int pos, int end)
        {
            int start = pos;
            int parenDepth = 0;
            while (pos < end)
            {
                if (SkipCommentOrString(text, ref pos)) continue;
                char c = text[pos];
                if (c is '(' or '[') parenDepth++;
                else if (c is ')' or ']') parenDepth = Math.Max(0, parenDepth - 1);
                else if (parenDepth == 0 && c == ':' && (pos + 1 >= end || text[pos + 1] != ':'))
                {
                    string res = text[start..pos];
                    pos++;
                    return res;
                }
                pos++;
            }
            return text[start..end];
        }

        private static string[] SplitTopLevelSemicolons(string text)
        {
            var parts = new List<string>();
            int depth = 0;
            int start = 0;
            int i = 0;
            while (i < text.Length)
            {
                if (SkipCommentOrString(text, ref i)) continue;
                char c = text[i];
                if (c is '(' or '[') depth++;
                else if (c is ')' or ']') depth--;
                else if (depth == 0 && c == ';')
                {
                    parts.Add(text[start..i]);
                    start = i + 1;
                }
                i++;
            }
            parts.Add(text[start..]);
            return parts.ToArray();
        }

        private static bool MatchKeyword(string text, int pos, int end, string keyword)
        {
            if (pos + keyword.Length > end) return false;
            if (!text.AsSpan(pos, keyword.Length).Equals(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (pos + keyword.Length < end)
            {
                char next = text[pos + keyword.Length];
                if (char.IsLetterOrDigit(next) || next == '_') return false;
            }
            return true;
        }

        private static void SkipWhitespace(string text, ref int pos, int end)
        {
            while (pos < end && char.IsWhiteSpace(text[pos])) pos++;
        }

        private static bool SkipCommentOrString(string text, ref int i)
        {
            if (i >= text.Length) return false;

            if (text[i] == '"' || text[i] == '\'')
            {
                char quote = text[i];
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == quote) { i++; break; }
                    i++;
                }
                return true;
            }

            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '/')
            {
                i += 2;
                while (i < text.Length && text[i] != '\n') i++;
                return true;
            }

            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            {
                int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close >= 0 ? close + 2 : text.Length;
                return true;
            }

            return false;
        }
    }
}
