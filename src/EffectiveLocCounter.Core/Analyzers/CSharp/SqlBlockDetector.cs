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
    private static readonly Regex EnglishSelectProseRegex = new(@"^[\s(]*SELECT\s+(?:A|AN|THE|ONE|YOUR|ANY|ALL\s+OF)\b(?!\.\w|\s*,)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex EnglishFromProseRegex = new(@"\GFROM\s+(?:THE|A|AN|YOUR|THIS|THESE|OUR|ANY)\s+(?!AS\b)(?<next>[A-Za-z_]{2,}\w*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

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
        @"|\bSET\s+@\w+\s*=",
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

        // 先頭が SELECT で始まり FROM を含む場合（英語メッセージ "Select an item from ..." / "Select ... from the ..." を除外）
        if (LeadingSelectRegex.IsMatch(cleaned) &&
            !EnglishSelectProseRegex.IsMatch(cleaned) &&
            HasNonProseFromClause(cleaned, selectMatch.Index + selectMatch.Length))
        {
            return true;
        }

        return false;
    }

    private static bool HasNonProseFromClause(string cleaned, int startIndex)
    {
        for (var match = FromWordRegex.Match(cleaned, startIndex); match.Success; match = match.NextMatch())
        {
            var proseMatch = EnglishFromProseRegex.Match(cleaned, match.Index);
            if (!proseMatch.Success)
            {
                return true;
            }

            var nextGroup = proseMatch.Groups["next"];
            if (HasQualifiedIdentifierReference(cleaned, nextGroup.Value, nextGroup.Index))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasQualifiedIdentifierReference(string text, string identifier, int declarationIndex)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return false;
        }

        var searchStart = 0;
        while (searchStart < text.Length)
        {
            var idx = text.IndexOf(identifier, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            var afterIdx = idx + identifier.Length;
            var leftBoundary = idx == 0 || !IsWordChar(text[idx - 1]);
            var qualifiedRight = afterIdx + 1 < text.Length &&
                                 text[afterIdx] == '.' &&
                                 IsWordChar(text[afterIdx + 1]);
            if (idx != declarationIndex && leftBoundary && qualifiedRight)
            {
                return true;
            }

            searchStart = idx + 1;
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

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
            // Stage 1: スコープ内の各 StringBuilder 変数候補に蓄積される文字列を結合してSQL判定
            var receiverTexts = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
            CollectReceiverTexts(scope, receiverTexts);

            var sqlReceivers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, textBuilder) in receiverTexts)
            {
                if (IsSqlText(textBuilder.ToString()))
                {
                    sqlReceivers.Add(name);
                }
            }

            if (sqlReceivers.Count == 0)
            {
                continue;
            }

            // Stage 2: スコープ配下の各 BlockSyntax（またはトップレベル文列）ごとに連続 Append* を1行圧縮
            if (scope is CompilationUnitSyntax cu)
            {
                var stmts = cu.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement).ToList();
                CompressContiguousStatements(stmts, sqlReceivers, projection);
            }

            foreach (var block in scope.DescendantNodesAndSelf().OfType<BlockSyntax>())
            {
                // ネストしたローカル関数内部は別スコープで処理されるためスキップ
                if (IsInsideNestedLocalFunction(block, scope))
                {
                    continue;
                }
                CompressContiguousStatements(block.Statements, sqlReceivers, projection);
            }
        }
    }

    private static bool IsInsideNestedLocalFunction(BlockSyntax block, SyntaxNode currentScope)
    {
        var cur = block.Parent;
        while (cur is not null && cur != currentScope)
        {
            if (cur is LocalFunctionStatementSyntax)
            {
                return true;
            }
            cur = cur.Parent;
        }
        return false;
    }

    private static void CollectReceiverTexts(SyntaxNode scope, Dictionary<string, StringBuilder> receiverTexts)
    {
        foreach (var node in scope.DescendantNodes())
        {
            if (node is LocalFunctionStatementSyntax && node != scope)
            {
                continue;
            }

            if (node is LocalDeclarationStatementSyntax localDecl)
            {
                foreach (var variable in localDecl.Declaration.Variables)
                {
                    if (IsStringBuilderCreation(variable.Initializer?.Value, out var initialText))
                    {
                        var name = variable.Identifier.Text;
                        if (!receiverTexts.TryGetValue(name, out var sb))
                        {
                            sb = new StringBuilder();
                            receiverTexts[name] = sb;
                        }
                        if (!string.IsNullOrEmpty(initialText))
                        {
                            sb.Append(initialText).Append('\n');
                        }
                    }
                }
            }
            else if (node is ExpressionStatementSyntax exprStmt &&
                     TryMatchAppendChain(exprStmt.Expression, out var receiver, out var combinedText))
            {
                if (!receiverTexts.TryGetValue(receiver, out var sb))
                {
                    sb = new StringBuilder();
                    receiverTexts[receiver] = sb;
                }
                sb.Append(combinedText).Append('\n');
            }
        }
    }

    private static void CompressContiguousStatements(
        IReadOnlyList<StatementSyntax> statements,
        HashSet<string> sqlReceivers,
        LineTokenProjection projection)
    {
        var i = 0;
        while (i < statements.Count)
        {
            // パターンA: var sb = new StringBuilder(...); の直後に sb.Append*(...) が続く場合
            if (TryGetSqlBuilderDeclarationName(statements[i], sqlReceivers, out var declName))
            {
                var group = new List<StatementSyntax> { statements[i] };
                var j = i + 1;
                while (j < statements.Count && IsSqlAppendStatementFor(statements[j], declName))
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

            // パターンB: 同一 SQL StringBuilder に対する連続 Append* ステートメント（または単一の複数行フルーエントチェーン）
            if (TryGetSqlAppendReceiver(statements[i], sqlReceivers, out var receiverName))
            {
                var group = new List<StatementSyntax> { statements[i] };
                var j = i + 1;
                while (j < statements.Count && IsSqlAppendStatementFor(statements[j], receiverName))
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
    /// 補間文字列内の単純参照（{id}, {a.b}）はSQL所有とし、メソッド呼び出しや三項演算子等の複雑補間式は所有外（Logic保護）とする。
    /// </summary>
    private static HashSet<TextSpan> CollectSqlOwnedTokens(SyntaxNode node)
    {
        var owned = new HashSet<TextSpan>();
        var complexInterpolations = new HashSet<TextSpan>();

        foreach (var interp in node.DescendantNodesAndSelf().OfType<InterpolationSyntax>())
        {
            if (!IsSimpleInterpolationExpression(interp.Expression))
            {
                foreach (var t in interp.Expression.DescendantTokens(descendIntoTrivia: false))
                {
                    complexInterpolations.Add(t.Span);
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
                    foreach (var t in arg.Expression.DescendantTokens(descendIntoTrivia: false))
                    {
                        complexInterpolations.Add(t.Span);
                    }
                }
            }
        }

        foreach (var token in node.DescendantTokens(descendIntoTrivia: false))
        {
            if (token.Span.Length == 0 || complexInterpolations.Contains(token.Span))
            {
                continue;
            }
            owned.Add(token.Span);
        }

        return owned;
    }

    private static bool IsSimpleInterpolationExpression(ExpressionSyntax expr) => expr switch
    {
        IdentifierNameSyntax => true,
        LiteralExpressionSyntax => true,
        MemberAccessExpressionSyntax ma => IsSimpleInterpolationExpression(ma.Expression),
        ThisExpressionSyntax => true,
        _ => false
    };

    private static void FlattenAddExpression(ExpressionSyntax expr, List<ExpressionSyntax> output)
    {
        if (expr is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
        {
            FlattenAddExpression(bin.Left, output);
            FlattenAddExpression(bin.Right, output);
        }
        else if (expr is ParenthesizedExpressionSyntax paren)
        {
            FlattenAddExpression(paren.Expression, output);
        }
        else
        {
            output.Add(expr);
        }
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

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression):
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

    private static bool IsStringBuilderCreation(ExpressionSyntax? expr, out string? initialText)
    {
        initialText = null;
        if (expr is ObjectCreationExpressionSyntax objCreate)
        {
            var typeName = objCreate.Type.ToString();
            if (typeName == "StringBuilder" || typeName.EndsWith(".StringBuilder", StringComparison.Ordinal))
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
        else if (expr is ImplicitObjectCreationExpressionSyntax implicitCreate)
        {
            if (implicitCreate.Parent?.Parent is VariableDeclarationSyntax varDecl)
            {
                var typeName = varDecl.Type.ToString();
                if (typeName == "StringBuilder" || typeName.EndsWith(".StringBuilder", StringComparison.Ordinal))
                {
                    if (implicitCreate.ArgumentList.Arguments.Count > 0 &&
                        TryExtractStaticStringText(implicitCreate.ArgumentList.Arguments[0].Expression, out var text))
                    {
                        initialText = text;
                    }
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetSqlBuilderDeclarationName(
        StatementSyntax stmt,
        HashSet<string> sqlReceivers,
        out string name)
    {
        name = string.Empty;
        if (stmt is LocalDeclarationStatementSyntax localDecl && localDecl.Declaration.Variables.Count == 1)
        {
            var variable = localDecl.Declaration.Variables[0];
            if (sqlReceivers.Contains(variable.Identifier.Text) &&
                IsStringBuilderCreation(variable.Initializer?.Value, out _))
            {
                name = variable.Identifier.Text;
                return true;
            }
        }
        return false;
    }

    private static bool TryGetSqlAppendReceiver(
        StatementSyntax stmt,
        HashSet<string> sqlReceivers,
        out string receiverName)
    {
        receiverName = string.Empty;
        if (stmt is ExpressionStatementSyntax exprStmt &&
            TryMatchAppendChain(exprStmt.Expression, out var receiver, out _) &&
            sqlReceivers.Contains(receiver))
        {
            receiverName = receiver;
            return true;
        }
        return false;
    }

    private static bool IsSqlAppendStatementFor(StatementSyntax stmt, string receiverName)
        => stmt is ExpressionStatementSyntax exprStmt
        && TryMatchAppendChain(exprStmt.Expression, out var receiver, out _)
        && string.Equals(receiver, receiverName, StringComparison.Ordinal);

    private static bool TryMatchAppendChain(
        ExpressionSyntax expr,
        out string receiverName,
        out string combinedText)
    {
        receiverName = string.Empty;
        combinedText = string.Empty;

        var texts = new List<string>();
        var cur = expr;
        var matchedAny = false;

        while (cur is InvocationExpressionSyntax inv &&
               inv.Expression is MemberAccessExpressionSyntax ma &&
               AppendMethodNames.Contains(ma.Name.Identifier.Text))
        {
            matchedAny = true;
            foreach (var arg in inv.ArgumentList.Arguments)
            {
                if (TryExtractStaticStringText(arg.Expression, out var text))
                {
                    texts.Add(text);
                }
            }
            cur = ma.Expression;
        }

        if (!matchedAny)
        {
            return false;
        }

        if (cur is IdentifierNameSyntax id)
        {
            receiverName = id.Identifier.Text;
        }
        else if (cur is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax fieldId })
        {
            receiverName = fieldId.Identifier.Text;
        }
        else
        {
            return false;
        }

        texts.Reverse();
        combinedText = string.Join('\n', texts);
        return true;
    }
}
