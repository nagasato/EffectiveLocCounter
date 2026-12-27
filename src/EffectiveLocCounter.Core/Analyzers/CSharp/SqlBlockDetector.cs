using System.Text;
using System.Text.RegularExpressions;
using EffectiveLocCounter.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

/// <summary>
/// 第2層：複数行SQLオーバーレイ検出および1行圧縮（SqlRepresentative / SqlCompressed）。
/// 対象：@"..." / """...""" / 補間文字列 / '+' 連結 / StringBuilder 2段階判定。
/// </summary>
internal static class SqlBlockDetector
{
    private static readonly Regex SqlLineCommentRegex = new(@"--[^\r\n]*", RegexOptions.Compiled);
    private static readonly Regex SqlBlockCommentRegex = new(@"/\*[\s\S]*?\*/", RegexOptions.Compiled);

    private static readonly Regex HighConfidenceSqlRegex = new(
        @"\bINSERT\s+INTO\s+" +
        @"|\bUPDATE\s+(?:TOP\s*\([^)]+\)\s+)?[\w\[\]""`.\-]+\s+SET\s+" +
        @"|\bDELETE\s+(?:TOP\s*\([^)]+\)\s+)?(?:[\w\[\]""`]+\s+)?FROM\s+" +
        @"|\bMERGE\s+INTO\s+" +
        @"|\bWITH\s+(?:RECURSIVE\s+)?[\w\[\]""`]+(?:\s*\([^)]*\))?\s+AS\s*\(" +
        @"|\b(?:CREATE|ALTER|DROP)\s+(?:OR\s+REPLACE\s+)?(?:TABLE|VIEW|INDEX|PROCEDURE|PROC|FUNCTION|TRIGGER)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SelectWordRegex = new(@"(?<![@:])\bSELECT\b(?![@:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex FromWordRegex = new(@"(?<![@:])\bFROM\b(?![@:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LeadingSelectRegex = new(@"^[\s(]*SELECT\b(?![@:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex EnglishSelectProseRegex = new(@"^[\s(]*SELECT\s+(?:A|AN|THE|ONE|YOUR|ANY|ALL\s+OF)\b(?!\.\w|\.\s*__expr__|\s*,|\s+AS\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // M-3: 単独の \bAS\b や緩い [@:]\w+（メール・URI・メンション等）を除外し、英語メッセージ誤検知を防ぐSQL固有シグナル
    private static readonly Regex SqlAuxSignalRegex = new(
        @"\bWHERE\b" +
        @"|\b(?:INNER|LEFT|RIGHT|FULL|CROSS)\s+JOIN\b" +
        @"|\bJOIN\b" +
        @"|\bGROUP\s+BY\b" +
        @"|\bORDER\s+BY\b" +
        @"|\bHAVING\b" +
        @"|\bUNION(?:\s+ALL)?\b" +
        @"|\bDISTINCT\b" +
        @"|\bLIMIT\s+\d" +
        @"|\bOFFSET\s+\d" +
        @"|\bFETCH\s+NEXT\b" +
        @"|\bSELECT\s+\*" +
        @"|\bDECLARE\s+@\w+" +
        @"|\bSET\s+@\w+\s*=" +
        @"|\bIF\s+@\w+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> AppendMethodNames = new(StringComparer.Ordinal)
    {
        "Append", "AppendLine", "AppendFormat"
    };

    public static void Apply(SyntaxNode root, LineTokenProjection projection, AnalysisOptions options)
    {
        if (!options.CompressMultiLineSqlToOneLine)
        {
            return;
        }

        var handledNodes = new HashSet<SyntaxNode>();

        // 1. '+' 演算子による複数行文字列連結（最上位 AddExpression から判定）
        foreach (var binary in root.DescendantNodes().OfType<BinaryExpressionSyntax>())
        {
            if (handledNodes.Contains(binary)) continue;
            if (!binary.IsKind(SyntaxKind.AddExpression)) continue;
            if (binary.Parent is BinaryExpressionSyntax parentBin && parentBin.IsKind(SyntaxKind.AddExpression)) continue;

            var startLine = projection.GetStartLineIndex(binary);
            var endLine = projection.GetEndLineIndex(binary);
            if (endLine <= startLine) continue;

            var parts = new List<ExpressionSyntax>();
            FlattenAddExpression(binary, parts);
            var stringPartCount = 0;
            var sb = new StringBuilder();
            foreach (var part in parts)
            {
                if (TryExtractStaticStringText(part, out var text))
                {
                    stringPartCount++;
                    sb.Append(text).Append(' ');
                }
            }

            if (stringPartCount >= 2 && IsSqlText(sb.ToString()))
            {
                var ownedTokens = CollectSqlOwnedTokens(binary);
                ApplySqlOverlay(projection, startLine, endLine, ownedTokens, markInteriorOnlyLines: false);
                foreach (var n in binary.DescendantNodesAndSelf())
                {
                    handledNodes.Add(n);
                }
            }
        }

        // 2. 複数行文字列リテラル (@"...", """...""") および補間文字列 ($@"...", $"""...""")
        foreach (var node in root.DescendantNodes())
        {
            if (handledNodes.Contains(node)) continue;

            if (node is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
            {
                var startLine = projection.GetStartLineIndex(lit);
                var endLine = projection.GetEndLineIndex(lit);
                if (endLine <= startLine) continue;

                var text = lit.Token.ValueText;
                if (IsSqlText(text))
                {
                    var ownedTokens = CollectSqlOwnedTokens(lit);
                    ApplySqlOverlay(projection, startLine, endLine, ownedTokens, markInteriorOnlyLines: true);
                    handledNodes.Add(lit);
                }
            }
            else if (node is InterpolatedStringExpressionSyntax interp)
            {
                var startLine = projection.GetStartLineIndex(interp);
                var endLine = projection.GetEndLineIndex(interp);
                if (endLine <= startLine) continue;

                if (TryExtractStaticStringText(interp, out var text) && IsSqlText(text))
                {
                    var ownedTokens = CollectSqlOwnedTokens(interp);
                    ApplySqlOverlay(projection, startLine, endLine, ownedTokens, markInteriorOnlyLines: true);
                    foreach (var n in interp.DescendantNodesAndSelf())
                    {
                        handledNodes.Add(n);
                    }
                }
            }
        }

        // 3. StringBuilder 2段階判定（メソッド単位判定 → 各BlockSyntax内での連続圧縮）
        ApplyStringBuilderSqlCompression(root, projection);
    }

    internal static bool IsSqlText(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        // M-3: コメント除去時は必ず半角スペース1文字に置換（SELECT/*x*/Id 結合バグ防止）
        var cleaned = SqlBlockCommentRegex.Replace(rawText, " ");
        cleaned = SqlLineCommentRegex.Replace(cleaned, " ");

        if (HighConfidenceSqlRegex.IsMatch(cleaned))
        {
            return true;
        }

        var selectMatch = SelectWordRegex.Match(cleaned);
        if (!selectMatch.Success)
        {
            return false;
        }

        var fromMatch = FromWordRegex.Match(cleaned, selectMatch.Index + selectMatch.Length);
        if (!fromMatch.Success)
        {
            return false;
        }

        // 明確なSQL補助シグナルがある場合は確実
        if (SqlAuxSignalRegex.IsMatch(cleaned))
        {
            return true;
        }

        // 先頭が SELECT で始まり FROM を含む場合（英語メッセージ "Select an item from ..." を除外）
        if (LeadingSelectRegex.IsMatch(cleaned) && !EnglishSelectProseRegex.IsMatch(cleaned))
        {
            return true;
        }

        return false;
    }

    private static void ApplyStringBuilderSqlCompression(SyntaxNode root, LineTokenProjection projection)
    {
        // メソッド / コンストラクタ / アクセサ / ローカル関数 / トップレベル単位で解析
        var scopes = new List<SyntaxNode>();
        foreach (var node in root.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case BaseMethodDeclarationSyntax m when m.Body is not null:
                    scopes.Add(m.Body);
                    break;
                case AccessorDeclarationSyntax a when a.Body is not null:
                    scopes.Add(a.Body);
                    break;
                case LocalFunctionStatementSyntax lf when lf.Body is not null:
                    scopes.Add(lf.Body);
                    break;
                case CompilationUnitSyntax cu when cu.Members.OfType<GlobalStatementSyntax>().Any():
                    scopes.Add(cu);
                    break;
            }
        }

        foreach (var scope in scopes)
        {
            // Stage 1: 宣言スコープおよび Clear() / 再代入で区切られたライフタイム区間単位で文字列を蓄積しSQL判定
            var collector = new StringBuilderScopeCollector();
            collector.Collect(scope);

            var sqlLifetimes = new HashSet<BuilderLifetime>();
            foreach (var lifetime in collector.AllLifetimes)
            {
                if (IsSqlText(lifetime.Text.ToString()))
                {
                    sqlLifetimes.Add(lifetime);
                }
            }

            if (sqlLifetimes.Count == 0)
            {
                continue;
            }

            // Stage 2: スコープ配下の各文列（BlockSyntax / SwitchSectionSyntax / トップレベル文列）ごとに同一SQLライフタイムの連続 Append* を1行圧縮
            foreach (var statements in collector.StatementLists)
            {
                CompressContiguousStatements(
                    statements,
                    collector.BuilderInitStatements,
                    collector.AppendStatements,
                    sqlLifetimes,
                    projection);
            }
        }
    }

    private static void CompressContiguousStatements(
        IReadOnlyList<StatementSyntax> statements,
        Dictionary<StatementSyntax, BuilderLifetime> builderInitStatements,
        Dictionary<StatementSyntax, BuilderLifetime> appendStatements,
        HashSet<BuilderLifetime> sqlLifetimes,
        LineTokenProjection projection)
    {
        var i = 0;
        while (i < statements.Count)
        {
            // パターンA: var sb = new StringBuilder(...); / sb = new StringBuilder(...); の直後に同一ライフタイムの Append* が続く場合
            if (builderInitStatements.TryGetValue(statements[i], out var initLifetime) &&
                sqlLifetimes.Contains(initLifetime))
            {
                var group = new List<StatementSyntax> { statements[i] };
                var j = i + 1;
                while (j < statements.Count &&
                       appendStatements.TryGetValue(statements[j], out var nextLifetime) &&
                       ReferenceEquals(nextLifetime, initLifetime))
                {
                    group.Add(statements[j]);
                    j++;
                }

                if (group.Count >= 2)
                {
                    ApplyStatementGroupOverlay(group, projection);
                    i = j;
                    continue;
                }
            }

            // パターンB: 同一 SQL ライフタイムに対する連続 Append* ステートメント（または単一の複数行フルーエントチェーン）
            if (appendStatements.TryGetValue(statements[i], out var appendLifetime) &&
                sqlLifetimes.Contains(appendLifetime))
            {
                var group = new List<StatementSyntax> { statements[i] };
                var j = i + 1;
                while (j < statements.Count &&
                       appendStatements.TryGetValue(statements[j], out var nextLifetime) &&
                       ReferenceEquals(nextLifetime, appendLifetime))
                {
                    group.Add(statements[j]);
                    j++;
                }

                ApplyStatementGroupOverlay(group, projection);
                i = j;
                continue;
            }

            i++;
        }
    }

    private static void ApplyStatementGroupOverlay(List<StatementSyntax> group, LineTokenProjection projection)
    {
        var startLine = projection.GetStartLineIndex(group[0]);
        var endLine = projection.GetEndLineIndex(group[^1]);
        if (endLine <= startLine)
        {
            return;
        }

        // 各ステートメントのSQL所有トークンを収集（引数内の複雑ロジックは除外して保護）
        var ownedTokens = new HashSet<TextSpan>();
        var statementLines = new HashSet<int>();
        foreach (var stmt in group)
        {
            var sLine = projection.GetStartLineIndex(stmt);
            var eLine = projection.GetEndLineIndex(stmt);
            for (var l = sLine; l <= eLine; l++)
            {
                statementLines.Add(l);
            }

            foreach (var span in CollectSqlOwnedTokens(stmt))
            {
                ownedTokens.Add(span);
            }
        }

        // 代表1行目
        projection[startLine].DirectLineFlags |= LineRuleFlags.SqlRepresentative;

        // 2行目以降：ステートメント自体が存在する行のみを圧縮（文間のC#コメント・空行は本来の分類に委ねる）
        for (var line = startLine + 1; line <= endLine; line++)
        {
            if (!statementLines.Contains(line))
            {
                continue;
            }

            var slot = projection[line];
            if (slot.Tokens.Count == 0)
            {
                continue;
            }

            if (!HasOutsideLogicTokens(slot, ownedTokens))
            {
                foreach (var slice in slot.Tokens)
                {
                    if (ownedTokens.Contains(slice.Token.Span) || slice.IsSymbol)
                    {
                        slice.ExcludedFlags |= LineRuleFlags.SqlCompressed;
                    }
                }
                slot.DirectLineFlags |= LineRuleFlags.SqlCompressed;
            }
        }
    }

    private static void ApplySqlOverlay(
        LineTokenProjection projection,
        int startLine,
        int endLine,
        HashSet<TextSpan> ownedTokens,
        bool markInteriorOnlyLines)
    {
        if (endLine <= startLine)
        {
            return;
        }

        // 第2層：代表1行目に SqlRepresentative を付与
        projection[startLine].DirectLineFlags |= LineRuleFlags.SqlRepresentative;

        // 2行目以降：SQL外ロジックトークンまたは複雑補間式が同居していない行のみ SqlCompressed とする
        for (var line = startLine + 1; line <= endLine; line++)
        {
            var slot = projection[line];
            if (slot.Tokens.Count == 0)
            {
                if (markInteriorOnlyLines)
                {
                    slot.DirectLineFlags |= LineRuleFlags.SqlCompressed;
                }
                continue;
            }

            if (!HasOutsideLogicTokens(slot, ownedTokens))
            {
                foreach (var slice in slot.Tokens)
                {
                    if (ownedTokens.Contains(slice.Token.Span) || slice.IsSymbol)
                    {
                        slice.ExcludedFlags |= LineRuleFlags.SqlCompressed;
                    }
                }
                slot.DirectLineFlags |= LineRuleFlags.SqlCompressed;
            }
        }
    }

    private static bool HasOutsideLogicTokens(LineSlot slot, HashSet<TextSpan> ownedTokens)
    {
        foreach (var slice in slot.Tokens)
        {
            if (slice.IsSymbol)
            {
                continue;
            }

            if (ownedTokens.Contains(slice.Token.Span))
            {
                continue;
            }

            if (slice.ExcludedFlags != LineRuleFlags.None)
            {
                continue;
            }

            // SQL式の外側に未除外のロジックトークン（例: new { id = GetId() } や複雑補間式）が存在
            return true;
        }

        return false;
    }

    /// <summary>
    /// SQL式またはSQL文に属するトークンを収集する。
    /// 補間文字列内の単純参照（{id}, {a.b}）や '+' 連結内のリテラル・単純参照はSQL所有とし、
    /// メソッド呼び出しや三項演算子等の複雑式は所有外（Logic保護）とする。
    /// </summary>
    private static HashSet<TextSpan> CollectSqlOwnedTokens(SyntaxNode node)
    {
        var owned = new HashSet<TextSpan>();
        var complexTokens = new HashSet<TextSpan>();

        foreach (var interp in node.DescendantNodesAndSelf().OfType<InterpolationSyntax>())
        {
            if (!IsSimpleInterpolationExpression(interp.Expression))
            {
                AddDescendantTokenSpans(interp.Expression, complexTokens);
            }
        }

        // '+' 連結内の複雑オペランド（メソッド呼び出し・三項演算子・計算式等）を保護
        if (node is BinaryExpressionSyntax addBinary && addBinary.IsKind(SyntaxKind.AddExpression))
        {
            var parts = new List<ExpressionSyntax>();
            FlattenAddExpression(addBinary, parts);
            foreach (var part in parts)
            {
                if (part is not LiteralExpressionSyntax &&
                    part is not InterpolatedStringExpressionSyntax &&
                    !IsSimpleInterpolationExpression(part))
                {
                    AddDescendantTokenSpans(part, complexTokens);
                }
            }
        }

        // StringBuilder.Append*(...) の引数に複雑式（メソッド呼び出し等）が渡されている場合も保護
        foreach (var inv in node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            foreach (var arg in inv.ArgumentList.Arguments)
            {
                if (arg.Expression is not LiteralExpressionSyntax &&
                    arg.Expression is not InterpolatedStringExpressionSyntax &&
                    !IsSimpleInterpolationExpression(arg.Expression))
                {
                    AddDescendantTokenSpans(arg.Expression, complexTokens);
                }
            }
        }

        // new StringBuilder(...) / new(...) のコンストラクタ引数に複雑式（メソッド呼び出し等）が渡されている場合も保護
        // 単純な文字列 '+' 連結は FlattenAddExpression で分解し、複雑なオペランドのみを保護する
        foreach (var creation in node.DescendantNodesAndSelf().OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (creation.ArgumentList is null)
            {
                continue;
            }

            foreach (var arg in creation.ArgumentList.Arguments)
            {
                AddComplexExpressionTokens(arg.Expression, complexTokens);
            }
        }

        foreach (var token in node.DescendantTokens(descendIntoTrivia: false))
        {
            if (token.Span.Length == 0 || complexTokens.Contains(token.Span))
            {
                continue;
            }
            owned.Add(token.Span);
        }

        return owned;
    }

    private static void AddComplexExpressionTokens(ExpressionSyntax expr, HashSet<TextSpan> complexTokens)
    {
        if (ContainsStaticStringPart(expr) &&
            (expr is BinaryExpressionSyntax || expr is ParenthesizedExpressionSyntax))
        {
            var parts = new List<ExpressionSyntax>();
            FlattenAddExpression(expr, parts);
            foreach (var part in parts)
            {
                if (part is not LiteralExpressionSyntax &&
                    part is not InterpolatedStringExpressionSyntax &&
                    !IsSimpleInterpolationExpression(part))
                {
                    AddDescendantTokenSpans(part, complexTokens);
                }
            }
            return;
        }

        if (expr is not LiteralExpressionSyntax &&
            expr is not InterpolatedStringExpressionSyntax &&
            !IsSimpleInterpolationExpression(expr))
        {
            AddDescendantTokenSpans(expr, complexTokens);
        }
    }

    private static void AddDescendantTokenSpans(SyntaxNode node, HashSet<TextSpan> target)
    {
        foreach (var t in node.DescendantTokens(descendIntoTrivia: false))
        {
            target.Add(t.Span);
        }
    }

    private static bool IsSimpleInterpolationExpression(ExpressionSyntax expr) => expr switch
    {
        ParenthesizedExpressionSyntax paren => IsSimpleInterpolationExpression(paren.Expression),
        IdentifierNameSyntax => true,
        LiteralExpressionSyntax => true,
        MemberAccessExpressionSyntax ma => IsSimpleInterpolationExpression(ma.Expression),
        ThisExpressionSyntax => true,
        _ => false
    };

    private static void FlattenAddExpression(ExpressionSyntax expr, List<ExpressionSyntax> output)
    {
        if (expr is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression) && ContainsStaticStringPart(bin))
        {
            FlattenAddExpression(bin.Left, output);
            FlattenAddExpression(bin.Right, output);
        }
        else if (expr is ParenthesizedExpressionSyntax paren && ContainsStaticStringPart(paren.Expression))
        {
            FlattenAddExpression(paren.Expression, output);
        }
        else
        {
            output.Add(expr);
        }
    }

    /// <summary>
    /// 式が文字列リテラル・補間文字列・静的文字列を含む '+' 連結式であるかを判定する。
    /// `(a + b)` や `a + b + " FROM ..."` のような非文字列の加算部分木を単純識別子へ分解してしまうことを防ぐ。
    /// </summary>
    private static bool ContainsStaticStringPart(ExpressionSyntax expr)
    {
        while (expr is ParenthesizedExpressionSyntax inner)
        {
            expr = inner.Expression;
        }

        return expr switch
        {
            LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression) => true,
            InterpolatedStringExpressionSyntax => true,
            BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression)
                => ContainsStaticStringPart(bin.Left) || ContainsStaticStringPart(bin.Right),
            _ => false
        };
    }

    private static bool TryExtractStaticStringText(ExpressionSyntax expr, out string text)
    {
        switch (expr)
        {
            case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                text = lit.Token.ValueText;
                return true;

            case InterpolatedStringExpressionSyntax interp:
                var sb = new StringBuilder();
                foreach (var content in interp.Contents)
                {
                    if (content is InterpolatedStringTextSyntax textPart)
                    {
                        sb.Append(textPart.TextToken.ValueText);
                    }
                    else
                    {
                        sb.Append(" __expr__ ");
                    }
                }
                text = sb.ToString();
                return true;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression) && ContainsStaticStringPart(bin):
                var parts = new List<ExpressionSyntax>();
                FlattenAddExpression(bin, parts);
                var concat = new StringBuilder();
                var anyString = false;
                foreach (var p in parts)
                {
                    if (TryExtractStaticStringText(p, out var sub))
                    {
                        concat.Append(sub).Append(' ');
                        anyString = true;
                    }
                }
                text = concat.ToString();
                return anyString;

            default:
                text = string.Empty;
                return false;
        }
    }

    private sealed class BuilderLifetime(bool isKnownStringBuilder)
    {
        public bool IsKnownStringBuilder { get; } = isKnownStringBuilder;
        public StringBuilder Text { get; } = new();
    }

    private readonly record struct BuilderChainOp(bool IsClear, string Text);

    private sealed class ScopeFrame(bool isolatesOuterReset)
    {
        public bool IsolatesOuterReset { get; } = isolatesOuterReset;
        public Dictionary<string, BuilderLifetime> Locals { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, BuilderLifetime> Fields { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// レキシカルスコープおよび Clear() / 再代入によるライフタイム区間単位で
    /// StringBuilder の蓄積テキストと対応ステートメントを収集する。
    /// </summary>
    private sealed class StringBuilderScopeCollector
    {
        private readonly List<ScopeFrame> _frames = [];

        public List<BuilderLifetime> AllLifetimes { get; } = [];
        public Dictionary<StatementSyntax, BuilderLifetime> BuilderInitStatements { get; } = [];
        public Dictionary<StatementSyntax, BuilderLifetime> AppendStatements { get; } = [];
        public List<IReadOnlyList<StatementSyntax>> StatementLists { get; } = [];

        public void Collect(SyntaxNode scope)
        {
            PushFrame(isolatesOuterReset: true);

            switch (scope.Parent)
            {
                case BaseMethodDeclarationSyntax m:
                    BindParameters(m.ParameterList);
                    break;
                case LocalFunctionStatementSyntax lf:
                    BindParameters(lf.ParameterList);
                    break;
            }

            if (scope is BlockSyntax block)
            {
                StatementLists.Add(block.Statements);
                foreach (var stmt in block.Statements)
                {
                    VisitStatement(stmt);
                }
            }
            else if (scope is CompilationUnitSyntax cu)
            {
                var stmts = cu.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement).ToList();
                StatementLists.Add(stmts);
                foreach (var stmt in stmts)
                {
                    VisitStatement(stmt);
                }
            }

            PopFrame();
        }

        private void PushFrame(bool isolatesOuterReset) => _frames.Add(new ScopeFrame(isolatesOuterReset));

        private void PopFrame() => _frames.RemoveAt(_frames.Count - 1);

        private static Dictionary<string, BuilderLifetime> GetMap(ScopeFrame frame, bool useFieldMap)
            => useFieldMap ? frame.Fields : frame.Locals;

        private BuilderLifetime DeclareLocal(string name, bool isKnownStringBuilder)
        {
            var lifetime = new BuilderLifetime(isKnownStringBuilder);
            AllLifetimes.Add(lifetime);
            _frames[^1].Locals[name] = lifetime;
            return lifetime;
        }

        private bool HasLocal(string name)
        {
            for (var i = _frames.Count - 1; i >= 0; i--)
            {
                if (_frames[i].Locals.ContainsKey(name))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryResolve(string name, bool isThisQualified, out BuilderLifetime? lifetime)
        {
            if (!isThisQualified)
            {
                for (var i = _frames.Count - 1; i >= 0; i--)
                {
                    if (_frames[i].Locals.TryGetValue(name, out lifetime))
                    {
                        return true;
                    }
                }
            }

            for (var i = _frames.Count - 1; i >= 0; i--)
            {
                if (_frames[i].Fields.TryGetValue(name, out lifetime))
                {
                    return true;
                }
            }

            lifetime = null;
            return false;
        }

        private BuilderLifetime ResolveOrCreate(string name, bool isThisQualified)
        {
            if (TryResolve(name, isThisQualified, out var existing) && existing is not null)
            {
                return existing;
            }

            // フィールド等の未宣言レシーバはルートフレームの Fields に登録
            var lifetime = new BuilderLifetime(isKnownStringBuilder: false);
            AllLifetimes.Add(lifetime);
            _frames[0].Fields[name] = lifetime;
            return lifetime;
        }

        private BuilderLifetime ResetReceiver(string name, bool isThisQualified, bool isKnownStringBuilder)
        {
            var useFieldMap = isThisQualified || !HasLocal(name);
            var cur = _frames.Count - 1;
            while (cur > 0 &&
                   !GetMap(_frames[cur], useFieldMap).ContainsKey(name) &&
                   !_frames[cur].IsolatesOuterReset)
            {
                cur--;
            }

            var lifetime = new BuilderLifetime(isKnownStringBuilder);
            AllLifetimes.Add(lifetime);
            GetMap(_frames[cur], useFieldMap)[name] = lifetime;
            return lifetime;
        }

        private void BindParameters(ParameterListSyntax parameterList)
        {
            foreach (var param in parameterList.Parameters)
            {
                DeclareLocal(param.Identifier.Text, IsStringBuilderType(param.Type));
            }
        }

        private void BindVariableDeclaration(VariableDeclarationSyntax declaration)
        {
            var isDeclaredSb = IsStringBuilderType(declaration.Type);
            foreach (var variable in declaration.Variables)
            {
                if (variable.Initializer?.Value is not null)
                {
                    VisitNestedAnonymousFunctions(variable.Initializer.Value);
                }
                DeclareLocal(variable.Identifier.Text, isDeclaredSb);
            }
        }

        private void VisitBlock(BlockSyntax block, bool isolatesOuterReset)
        {
            PushFrame(isolatesOuterReset);
            StatementLists.Add(block.Statements);
            foreach (var s in block.Statements)
            {
                VisitStatement(s);
            }
            PopFrame();
        }

        private void VisitIsolatedStatement(StatementSyntax stmt)
        {
            if (stmt is BlockSyntax block)
            {
                VisitBlock(block, isolatesOuterReset: true);
                return;
            }

            PushFrame(isolatesOuterReset: true);
            VisitStatement(stmt);
            PopFrame();
        }

        private void VisitUnconditionalStatement(StatementSyntax stmt)
        {
            if (stmt is BlockSyntax block)
            {
                VisitBlock(block, isolatesOuterReset: false);
                return;
            }

            PushFrame(isolatesOuterReset: false);
            VisitStatement(stmt);
            PopFrame();
        }

        private void VisitStatement(StatementSyntax stmt)
        {
            switch (stmt)
            {
                case LocalFunctionStatementSyntax:
                    // ネストしたローカル関数は別スコープで独立して解析する
                    return;

                case BlockSyntax block:
                    // 文列内の無条件ブロックは外側リセットを親スコープへ伝播する
                    VisitBlock(block, isolatesOuterReset: false);
                    return;

                case LocalDeclarationStatementSyntax localDecl:
                {
                    var isDeclaredSb = IsStringBuilderType(localDecl.Declaration.Type);
                    foreach (var variable in localDecl.Declaration.Variables)
                    {
                        if (variable.Initializer?.Value is not null)
                        {
                            VisitNestedAnonymousFunctions(variable.Initializer.Value);
                        }

                        var isSbCreation = IsStringBuilderCreation(
                            variable.Initializer?.Value,
                            allowImplicit: isDeclaredSb,
                            out var initialText);

                        var lifetime = DeclareLocal(variable.Identifier.Text, isSbCreation || isDeclaredSb);
                        if (isSbCreation)
                        {
                            if (!string.IsNullOrEmpty(initialText))
                            {
                                lifetime.Text.Append(initialText).Append('\n');
                            }
                            if (localDecl.Declaration.Variables.Count == 1)
                            {
                                BuilderInitStatements[localDecl] = lifetime;
                            }
                        }
                    }
                    return;
                }

                case ExpressionStatementSyntax exprStmt:
                    VisitExpressionStatement(exprStmt);
                    return;

                case IfStatementSyntax ifStmt:
                    VisitNestedAnonymousFunctions(ifStmt.Condition);
                    VisitIsolatedStatement(ifStmt.Statement);
                    if (ifStmt.Else is not null)
                    {
                        VisitIsolatedStatement(ifStmt.Else.Statement);
                    }
                    return;

                case SwitchStatementSyntax switchStmt:
                    VisitNestedAnonymousFunctions(switchStmt.Expression);
                    foreach (var section in switchStmt.Sections)
                    {
                        PushFrame(isolatesOuterReset: true);
                        StatementLists.Add(section.Statements);
                        foreach (var s in section.Statements)
                        {
                            VisitStatement(s);
                        }
                        PopFrame();
                    }
                    return;

                case TryStatementSyntax tryStmt:
                    VisitBlock(tryStmt.Block, isolatesOuterReset: true);
                    foreach (var catchClause in tryStmt.Catches)
                    {
                        PushFrame(isolatesOuterReset: true);
                        if (catchClause.Declaration is { Identifier.Text.Length: > 0 } decl)
                        {
                            DeclareLocal(decl.Identifier.Text, isKnownStringBuilder: false);
                        }
                        if (catchClause.Filter is not null)
                        {
                            VisitNestedAnonymousFunctions(catchClause.Filter.FilterExpression);
                        }
                        VisitBlock(catchClause.Block, isolatesOuterReset: false);
                        PopFrame();
                    }
                    if (tryStmt.Finally is not null)
                    {
                        VisitBlock(tryStmt.Finally.Block, isolatesOuterReset: false);
                    }
                    return;

                case ForStatementSyntax forStmt:
                    PushFrame(isolatesOuterReset: true);
                    if (forStmt.Declaration is not null)
                    {
                        BindVariableDeclaration(forStmt.Declaration);
                    }
                    foreach (var init in forStmt.Initializers)
                    {
                        VisitNestedAnonymousFunctions(init);
                    }
                    if (forStmt.Condition is not null)
                    {
                        VisitNestedAnonymousFunctions(forStmt.Condition);
                    }
                    foreach (var inc in forStmt.Incrementors)
                    {
                        VisitNestedAnonymousFunctions(inc);
                    }
                    VisitStatement(forStmt.Statement);
                    PopFrame();
                    return;

                case ForEachStatementSyntax forEachStmt:
                    VisitNestedAnonymousFunctions(forEachStmt.Expression);
                    PushFrame(isolatesOuterReset: true);
                    DeclareLocal(forEachStmt.Identifier.Text, IsStringBuilderType(forEachStmt.Type));
                    VisitStatement(forEachStmt.Statement);
                    PopFrame();
                    return;

                case ForEachVariableStatementSyntax forEachVarStmt:
                    VisitNestedAnonymousFunctions(forEachVarStmt.Expression);
                    PushFrame(isolatesOuterReset: true);
                    VisitStatement(forEachVarStmt.Statement);
                    PopFrame();
                    return;

                case WhileStatementSyntax whileStmt:
                    VisitNestedAnonymousFunctions(whileStmt.Condition);
                    VisitIsolatedStatement(whileStmt.Statement);
                    return;

                case DoStatementSyntax doStmt:
                    VisitIsolatedStatement(doStmt.Statement);
                    VisitNestedAnonymousFunctions(doStmt.Condition);
                    return;

                case UsingStatementSyntax usingStmt:
                    PushFrame(isolatesOuterReset: false);
                    if (usingStmt.Declaration is not null)
                    {
                        BindVariableDeclaration(usingStmt.Declaration);
                    }
                    if (usingStmt.Expression is not null)
                    {
                        VisitNestedAnonymousFunctions(usingStmt.Expression);
                    }
                    VisitStatement(usingStmt.Statement);
                    PopFrame();
                    return;

                case FixedStatementSyntax fixedStmt:
                    PushFrame(isolatesOuterReset: false);
                    BindVariableDeclaration(fixedStmt.Declaration);
                    VisitStatement(fixedStmt.Statement);
                    PopFrame();
                    return;

                case LockStatementSyntax lockStmt:
                    VisitNestedAnonymousFunctions(lockStmt.Expression);
                    VisitUnconditionalStatement(lockStmt.Statement);
                    return;

                case CheckedStatementSyntax checkedStmt:
                    VisitBlock(checkedStmt.Block, isolatesOuterReset: false);
                    return;

                case UnsafeStatementSyntax unsafeStmt:
                    VisitBlock(unsafeStmt.Block, isolatesOuterReset: false);
                    return;

                case LabeledStatementSyntax labeledStmt:
                    VisitStatement(labeledStmt.Statement);
                    return;

                default:
                    VisitNestedAnonymousFunctions(stmt);
                    return;
            }
        }

        private void VisitExpressionStatement(ExpressionStatementSyntax exprStmt)
        {
            if (exprStmt.Expression is AssignmentExpressionSyntax assign &&
                assign.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
                TryGetReceiverName(assign.Left, out var assignedName, out var assignedIsThis))
            {
                VisitNestedAnonymousFunctions(assign.Right);

                // 同一レシーバへの Append*/Clear チェーン再代入（例: sb = sb.AppendLine(...);）は既存ライフタイムを継続する
                if (TryParseStringBuilderChain(assign.Right, out var rhsReceiver, out var rhsIsThis, out var rhsOps) &&
                    string.Equals(rhsReceiver, assignedName, StringComparison.Ordinal) &&
                    rhsIsThis == assignedIsThis)
                {
                    ApplyBuilderChain(exprStmt, rhsReceiver, rhsIsThis, rhsOps);
                    return;
                }

                var wasKnownSb = TryResolve(assignedName, assignedIsThis, out var existing) && existing is { IsKnownStringBuilder: true };
                var isSbCreation = IsStringBuilderCreation(assign.Right, allowImplicit: wasKnownSb, out var initialText);
                var lifetime = ResetReceiver(assignedName, assignedIsThis, isKnownStringBuilder: isSbCreation || wasKnownSb);
                if (isSbCreation)
                {
                    if (!string.IsNullOrEmpty(initialText))
                    {
                        lifetime.Text.Append(initialText).Append('\n');
                    }
                    BuilderInitStatements[exprStmt] = lifetime;
                }
                return;
            }

            if (TryParseStringBuilderChain(exprStmt.Expression, out var receiverName, out var receiverIsThis, out var ops))
            {
                VisitNestedAnonymousFunctions(exprStmt.Expression);
                ApplyBuilderChain(exprStmt, receiverName, receiverIsThis, ops);
                return;
            }

            VisitNestedAnonymousFunctions(exprStmt.Expression);
        }

        private void ApplyBuilderChain(
            ExpressionStatementSyntax exprStmt,
            string receiverName,
            bool receiverIsThis,
            List<BuilderChainOp> ops)
        {
            var sawAppend = false;
            var hasAppendBeforeClear = false;
            BuilderLifetime? activeAppendLifetime = null;
            foreach (var op in ops)
            {
                if (op.IsClear)
                {
                    if (sawAppend)
                    {
                        hasAppendBeforeClear = true;
                    }
                    var wasKnownSb = TryResolve(receiverName, receiverIsThis, out var existing) && existing is { IsKnownStringBuilder: true };
                    ResetReceiver(receiverName, receiverIsThis, isKnownStringBuilder: wasKnownSb);
                    activeAppendLifetime = null;
                }
                else
                {
                    var lifetime = ResolveOrCreate(receiverName, receiverIsThis);
                    if (!string.IsNullOrEmpty(op.Text))
                    {
                        lifetime.Text.Append(op.Text).Append('\n');
                    }
                    sawAppend = true;
                    activeAppendLifetime = lifetime;
                }
            }

            // Append 後に Clear を含む混合チェーンはリセット前の非SQL行を保護するため文全体の圧縮対象から外す
            if (activeAppendLifetime is not null && !hasAppendBeforeClear)
            {
                AppendStatements[exprStmt] = activeAppendLifetime;
            }
        }

        private void VisitNestedAnonymousFunctions(SyntaxNode node)
        {
            foreach (var child in node.DescendantNodesAndSelf(descendIntoChildren: n =>
                n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
            {
                if (child is AnonymousFunctionExpressionSyntax anon)
                {
                    VisitAnonymousFunction(anon);
                }
            }
        }

        private void VisitAnonymousFunction(AnonymousFunctionExpressionSyntax anon)
        {
            PushFrame(isolatesOuterReset: true);
            switch (anon)
            {
                case SimpleLambdaExpressionSyntax simple:
                    DeclareLocal(simple.Parameter.Identifier.Text, IsStringBuilderType(simple.Parameter.Type));
                    break;
                case ParenthesizedLambdaExpressionSyntax paren:
                    BindParameters(paren.ParameterList);
                    break;
                case AnonymousMethodExpressionSyntax anonMethod when anonMethod.ParameterList is not null:
                    BindParameters(anonMethod.ParameterList);
                    break;
            }

            if (anon.Block is not null)
            {
                StatementLists.Add(anon.Block.Statements);
                foreach (var s in anon.Block.Statements)
                {
                    VisitStatement(s);
                }
            }
            else if (anon.ExpressionBody is not null)
            {
                VisitNestedAnonymousFunctions(anon.ExpressionBody);
            }

            PopFrame();
        }
    }

    private static bool IsStringBuilderType(TypeSyntax? type)
    {
        if (type is null)
        {
            return false;
        }

        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }

        var typeName = type.ToString();
        return typeName == "StringBuilder" || typeName.EndsWith(".StringBuilder", StringComparison.Ordinal);
    }

    private static bool IsStringBuilderCreation(ExpressionSyntax? expr, bool allowImplicit, out string? initialText)
    {
        initialText = null;
        if (expr is ObjectCreationExpressionSyntax objCreate)
        {
            if (IsStringBuilderType(objCreate.Type))
            {
                if (objCreate.ArgumentList is not null &&
                    objCreate.ArgumentList.Arguments.Count > 0 &&
                    TryExtractStaticStringText(objCreate.ArgumentList.Arguments[0].Expression, out var text))
                {
                    initialText = text;
                }
                return true;
            }
        }
        else if (expr is ImplicitObjectCreationExpressionSyntax implicitCreate && allowImplicit)
        {
            if (implicitCreate.ArgumentList.Arguments.Count > 0 &&
                TryExtractStaticStringText(implicitCreate.ArgumentList.Arguments[0].Expression, out var text))
            {
                initialText = text;
            }
            return true;
        }

        return false;
    }

    private static bool TryGetReceiverName(ExpressionSyntax expr, out string receiverName, out bool isThisQualified)
    {
        if (expr is IdentifierNameSyntax id)
        {
            receiverName = id.Identifier.Text;
            isThisQualified = false;
            return true;
        }

        if (expr is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax fieldId })
        {
            receiverName = fieldId.Identifier.Text;
            isThisQualified = true;
            return true;
        }

        receiverName = string.Empty;
        isThisQualified = false;
        return false;
    }

    private static bool TryParseStringBuilderChain(
        ExpressionSyntax expr,
        out string receiverName,
        out bool isThisQualified,
        out List<BuilderChainOp> operations)
    {
        receiverName = string.Empty;
        isThisQualified = false;
        operations = [];

        var cur = expr;
        while (cur is InvocationExpressionSyntax inv &&
               inv.Expression is MemberAccessExpressionSyntax ma)
        {
            var methodName = ma.Name.Identifier.Text;
            if (AppendMethodNames.Contains(methodName))
            {
                var texts = new List<string>();
                foreach (var arg in inv.ArgumentList.Arguments)
                {
                    if (TryExtractStaticStringText(arg.Expression, out var text))
                    {
                        texts.Add(text);
                    }
                }
                operations.Add(new BuilderChainOp(IsClear: false, Text: string.Join('\n', texts)));
                cur = ma.Expression;
            }
            else if (methodName == "Clear" && inv.ArgumentList.Arguments.Count == 0)
            {
                operations.Add(new BuilderChainOp(IsClear: true, Text: string.Empty));
                cur = ma.Expression;
            }
            else
            {
                break;
            }
        }

        if (operations.Count == 0 || !TryGetReceiverName(cur, out receiverName, out isThisQualified))
        {
            operations.Clear();
            return false;
        }

        operations.Reverse();
        return true;
    }
}
