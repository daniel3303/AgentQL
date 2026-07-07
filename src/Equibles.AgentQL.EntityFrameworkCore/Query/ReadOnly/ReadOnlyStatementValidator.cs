namespace Equibles.AgentQL.EntityFrameworkCore.Query.ReadOnly;

// Whitelists the statement shapes the executor is willing to run under
// ReadOnly mode. Only SELECT / VALUES / TABLE / WITH (with read-shaped CTE
// bodies and outer body) are accepted; everything else — transaction
// control, DML, DDL, permissions, session settings, anonymous blocks,
// stored procedure calls — is rejected before the connection is opened.
// This is provider-agnostic and closes the SQL Server / Oracle gap from
// issues #108 / #110 where the DBMS itself cannot be configured to refuse
// writes in-band.
//
// The validator runs on the output of QueryExecutor.SanitizeQuery, so it
// sees the SQL with comments removed and whitespace normalised but with
// every quoted run preserved verbatim. A forbidden keyword that appears
// inside a string literal ('please UPDATE...') or a quoted identifier
// ("UPDATE_TIME") is therefore not treated as a statement verb.
//
// CTE bodies are validated recursively — `WITH x AS (INSERT INTO ...)
// SELECT * FROM x` is rejected because PG's writable CTEs would otherwise
// be a trivial bypass. Parenthesized query heads (`(SELECT ...)`, alone or
// combined via UNION / INTERSECT / EXCEPT) are unwrapped and validated the
// same way; a statement whose shape cannot be read is rejected, never
// waved through.
internal static class ReadOnlyStatementValidator
{
    private static readonly HashSet<string> AllowedReadVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT",
        "VALUES",
        "TABLE",
    };

    // Set operations that may combine a parenthesized query head with a
    // right-hand side, which is then validated as its own statement.
    private static readonly HashSet<string> SetOperationKeywords = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "UNION",
        "INTERSECT",
        "EXCEPT",
        "MINUS",
    };

    // Clauses that may legally trail a parenthesized query head (ORDER BY /
    // LIMIT / OFFSET / FETCH / FOR ...). Everything after them is
    // expression-level content — the same trust level as the tail of a plain
    // SELECT statement, which the whitelist never inspects either: an
    // expression position cannot hold a DML/DDL statement in any dialect.
    private static readonly HashSet<string> TrailingClauseKeywords = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "ORDER",
        "LIMIT",
        "OFFSET",
        "FETCH",
        "FOR",
    };

    // Returns null when the SQL is acceptable; otherwise a human-readable
    // explanation of which statement was rejected. The whole batch is
    // rejected on the first violation — partial execution under ReadOnly is
    // worse than a clean refusal.
    public static string Validate(string sanitizedSql)
    {
        if (string.IsNullOrWhiteSpace(sanitizedSql))
            return null;

        foreach (var statement in SplitStatements(sanitizedSql))
        {
            var violation = ValidateStatement(statement, depth: 0);
            if (violation != null)
                return violation;
        }

        return null;
    }

    // Every recursive hop (paren unwrap, set-operation tail, CTE body, WITH
    // outer body) increments depth. The cap bounds stack usage: without it a
    // MaxSqlLength-sized run of nested parens recurses thousands of frames
    // deep and a StackOverflowException kills the process uncatchably. No
    // legitimate read query nests query heads anywhere near this deep.
    private const int MaxNestingDepth = 64;

    private static string ValidateStatement(string statement, int depth)
    {
        if (depth > MaxNestingDepth)
            return "Statement is nested too deeply";

        var pos = SkipWhitespace(statement, 0);
        if (pos >= statement.Length)
            return "Statement is empty";

        // A parenthesized head — `(SELECT ...)`, optionally followed by a set
        // operation or a trailing clause — hides its verb inside the parens.
        // Unwrap and validate the inner statement recursively, then vet what
        // follows the closing paren. Waving these through unread would be a
        // fail-open hole in the whitelist.
        if (statement[pos] == '(')
        {
            var end = SkipBalancedParens(statement, pos);
            if (end - pos < 2 || statement[end - 1] != ')')
                return "Statement has an unterminated parenthesized query";

            var inner = statement.Substring(pos + 1, end - pos - 2);
            var violation = ValidateStatement(inner, depth + 1);
            if (violation != null)
                return violation;

            return ValidateParenthesizedTail(statement, end, depth + 1);
        }

        var verb = ReadIdentifier(statement, pos, out var afterVerb);
        if (verb == null)
            return $"Statement starting with '{statement[pos]}' is not permitted in ReadOnly mode";

        if (AllowedReadVerbs.Contains(verb))
            return null;

        if (!verb.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            return $"Statement '{verb.ToUpperInvariant()}' is not permitted in ReadOnly mode";

        return ValidateWithStatement(statement, afterVerb, depth);
    }

    // Validates what follows a parenthesized query head. Only two
    // continuations are read-shaped: a set operation whose right-hand side is
    // validated as its own statement, or a trailing clause keyword. Anything
    // else is rejected.
    private static string ValidateParenthesizedTail(string sql, int pos, int depth)
    {
        if (depth > MaxNestingDepth)
            return "Statement is nested too deeply";

        pos = SkipWhitespace(sql, pos);
        if (pos >= sql.Length)
            return null;

        var keyword = ReadIdentifier(sql, pos, out var afterKeyword);
        if (keyword == null)
            return "Statement content after a parenthesized query is not permitted in ReadOnly mode";

        if (SetOperationKeywords.Contains(keyword))
        {
            pos = afterKeyword;
            var modifier = ReadIdentifier(sql, pos, out var afterModifier);
            if (
                modifier != null
                && (
                    modifier.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                    || modifier.Equals("DISTINCT", StringComparison.OrdinalIgnoreCase)
                )
            )
                pos = afterModifier;

            return ValidateStatement(sql.Substring(pos), depth + 1);
        }

        if (TrailingClauseKeywords.Contains(keyword))
            return null;

        return $"'{keyword.ToUpperInvariant()}' after a parenthesized query is not permitted in ReadOnly mode";
    }

    // Walks the CTE definitions of a WITH-led statement, recursively
    // validating each CTE body, then validates the outer body verb.
    private static string ValidateWithStatement(string sql, int pos, int depth)
    {
        var maybeRecursive = ReadIdentifier(sql, pos, out var afterMaybe);
        if (
            maybeRecursive != null
            && maybeRecursive.Equals("RECURSIVE", StringComparison.OrdinalIgnoreCase)
        )
            pos = afterMaybe;

        while (true)
        {
            var name = ReadIdentifier(sql, pos, out var afterName);
            if (name == null)
                return "WITH statement is malformed";
            pos = afterName;

            pos = SkipWhitespace(sql, pos);
            if (pos < sql.Length && sql[pos] == '(')
                pos = SkipBalancedParens(sql, pos);

            var asKeyword = ReadIdentifier(sql, pos, out var afterAs);
            if (asKeyword == null || !asKeyword.Equals("AS", StringComparison.OrdinalIgnoreCase))
                return "WITH statement is malformed";
            pos = afterAs;

            // PG 12+ accepts [NOT] MATERIALIZED between AS and the CTE body.
            var modifier = ReadIdentifier(sql, pos, out var afterModifier);
            if (modifier != null && modifier.Equals("NOT", StringComparison.OrdinalIgnoreCase))
            {
                pos = afterModifier;
                var materialized = ReadIdentifier(sql, pos, out var afterMaterialized);
                if (
                    materialized != null
                    && materialized.Equals("MATERIALIZED", StringComparison.OrdinalIgnoreCase)
                )
                    pos = afterMaterialized;
            }
            else if (
                modifier != null
                && modifier.Equals("MATERIALIZED", StringComparison.OrdinalIgnoreCase)
            )
            {
                pos = afterModifier;
            }

            pos = SkipWhitespace(sql, pos);
            if (pos >= sql.Length || sql[pos] != '(')
                return "WITH statement is malformed";

            // Recursively validate the CTE body as its own statement, then
            // skip past the parens to continue the walk. An unterminated body
            // paren is malformed, not something to guess at.
            var bodyEnd = SkipBalancedParens(sql, pos);
            if (bodyEnd - pos < 2 || sql[bodyEnd - 1] != ')')
                return "WITH statement is malformed";
            var bodyInner = sql.Substring(pos + 1, bodyEnd - pos - 2);
            var nestedViolation = ValidateStatement(bodyInner, depth + 1);
            if (nestedViolation != null)
                return nestedViolation;
            pos = bodyEnd;

            pos = SkipWhitespace(sql, pos);
            if (pos < sql.Length && sql[pos] == ',')
            {
                pos++;
                continue;
            }
            break;
        }

        var body = sql.Substring(pos);
        if (string.IsNullOrWhiteSpace(body))
            return "WITH statement has no body";

        // The outer body is validated as its own statement — it may itself be
        // a WITH, an allowed read verb, or a parenthesized query.
        return ValidateStatement(body, depth + 1);
    }

    // Splits the SQL into statements on top-level ';'. Quoted runs are
    // skipped so a ';' inside a string literal or a PG dollar-quoted body
    // does not act as a statement boundary.
    private static IEnumerable<string> SplitStatements(string sql)
    {
        var start = 0;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == '\'' || c == '"')
                i = SkipQuoted(sql, i, c);
            else if (c == '$' && TrySkipDollarQuoted(sql, i, out var next))
                i = next;
            else if (c == ';')
            {
                var statement = sql.Substring(start, i - start);
                if (!string.IsNullOrWhiteSpace(statement))
                    yield return statement;
                start = i + 1;
                i++;
            }
            else
                i++;
        }
        var tail = sql.Substring(start);
        if (!string.IsNullOrWhiteSpace(tail))
            yield return tail;
    }

    private static int SkipQuoted(string sql, int start, char quote)
    {
        var i = start + 1;
        while (i < sql.Length)
        {
            if (sql[i] == quote)
            {
                if (i + 1 < sql.Length && sql[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return i;
    }

    private static bool TrySkipDollarQuoted(string sql, int start, out int next)
    {
        var tagEnd = start + 1;
        if (tagEnd < sql.Length && sql[tagEnd] != '$')
        {
            if (!char.IsLetter(sql[tagEnd]) && sql[tagEnd] != '_')
            {
                next = start;
                return false;
            }
            tagEnd++;
            while (tagEnd < sql.Length && (char.IsLetterOrDigit(sql[tagEnd]) || sql[tagEnd] == '_'))
                tagEnd++;
        }
        if (tagEnd >= sql.Length || sql[tagEnd] != '$')
        {
            next = start;
            return false;
        }
        var delimiter = sql.Substring(start, tagEnd - start + 1);
        var close = sql.IndexOf(delimiter, tagEnd + 1, StringComparison.Ordinal);
        next = close < 0 ? sql.Length : close + delimiter.Length;
        return true;
    }

    private static int SkipBalancedParens(string sql, int pos)
    {
        if (pos >= sql.Length || sql[pos] != '(')
            return pos;
        var depth = 0;
        while (pos < sql.Length)
        {
            var c = sql[pos];
            if (c == '\'' || c == '"')
            {
                pos = SkipQuoted(sql, pos, c);
                continue;
            }
            if (c == '$' && TrySkipDollarQuoted(sql, pos, out var next))
            {
                pos = next;
                continue;
            }
            if (c == '(')
                depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                    return pos + 1;
            }
            pos++;
        }
        return pos;
    }

    // Reads the next identifier or keyword. Handles double-quoted identifiers
    // (e.g. a CTE name like "InvoiceSummary") so the WITH walker advances past
    // quoted names instead of rejecting the statement as malformed, and allows
    // digits after the first character (a valid identifier like cte1). Returns
    // null only when no identifier is present at the position.
    //
    // The quoted branch returns the unquoted inner text, so a quoted token whose
    // inner text spells a keyword (e.g. "SELECT") does compare equal to it. That
    // stays safe because the only place a quoted token can stand in for a verb is
    // the start of a statement — invalid SQL, which the DB rejects — while in
    // every CTE-name position the returned value is only used to confirm a name
    // is present (the recursive write check on the CTE body is what enforces
    // read-only, and it is unaffected by the name's text).
    private static string ReadIdentifier(string sql, int pos, out int after)
    {
        while (pos < sql.Length && char.IsWhiteSpace(sql[pos]))
            pos++;

        if (pos < sql.Length && sql[pos] == '"')
        {
            // end is just past the closing quote; the inner text spans
            // pos+1..end-2 with "" as an escaped quote. Return it (non-null) so
            // the caller treats the quoted name as present, not missing.
            var end = SkipQuoted(sql, pos, '"');
            after = end;
            var inner = sql.Substring(pos + 1, Math.Max(0, end - pos - 2)).Replace("\"\"", "\"");
            return inner.Length > 0 ? inner : "\"";
        }

        var start = pos;
        if (pos < sql.Length && (char.IsLetter(sql[pos]) || sql[pos] == '_'))
        {
            pos++;
            while (pos < sql.Length && (char.IsLetterOrDigit(sql[pos]) || sql[pos] == '_'))
                pos++;
        }
        after = pos;
        return pos > start ? sql.Substring(start, pos - start) : null;
    }

    private static int SkipWhitespace(string sql, int pos)
    {
        while (pos < sql.Length && char.IsWhiteSpace(sql[pos]))
            pos++;
        return pos;
    }
}
