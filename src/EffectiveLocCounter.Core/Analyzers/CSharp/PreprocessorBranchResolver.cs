using EffectiveLocCounter.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

/// <summary>
/// #if / #elif / #else ブロック内の非アクティブブランチを条件式評価ベースで多パス解決する。
/// ・最大8パスで未到達ブランチ（#elif・&& !SYM 等）を完全なASTで解析
/// ・#if 外 readonly フィールドの DI 判定をパス間ORマージ
/// ・#if false 等の到達不能ブランチは ParseTokens フォールバックで安全に分類
/// </summary>
internal static class PreprocessorBranchResolver
{
    private const int MaxExtraAstPasses = 8;

    public static (LineClassification[] Classifications, LineRuleFlags[] MatchedFlags) Resolve(
        SourceText sourceText,
        NormalizedSourceLine[] normalizedLines,
        SyntaxNode primaryRoot,
        CSharpLineAnalyzer.SinglePassResult primaryResult,
        AnalysisOptions options)
    {
        var lineCount = normalizedLines.Length;
        var finalClassifications = (LineClassification[])primaryResult.Classifications.Clone();
        var finalMatchedFlags = (LineRuleFlags[])primaryResult.MatchedFlags.Clone();
        var unresolved = (bool[])primaryResult.DisabledLines.Clone();

        var unresolvedCount = CountTrue(unresolved);
        if (unresolvedCount == 0)
        {
            return (finalClassifications, finalMatchedFlags);
        }

        var candidateSymbolSets = BuildCandidateSymbolSets(primaryRoot);
        var mergedDiFieldTokenSpans = new HashSet<TextSpan>();
        var resolvedProjections = new LineTokenProjection?[lineCount];
        var retainedProjections = new List<LineTokenProjection> { primaryResult.Projection };
        for (var i = 0; i < lineCount; i++)
        {
            if (!primaryResult.DisabledLines[i])
            {
                resolvedProjections[i] = primaryResult.Projection;
            }
        }

        var passesRun = 0;
        foreach (var symbols in candidateSymbolSets)
        {
            if (unresolvedCount == 0 || passesRun >= MaxExtraAstPasses)
            {
                break;
            }
            passesRun++;

            var parseOptions = CSharpParseOptions.Default
                .WithLanguageVersion(LanguageVersion.Preview)
                .WithPreprocessorSymbols(symbols);

            var tree = CSharpSyntaxTree.ParseText(sourceText, parseOptions);
            var root = tree.GetRoot();
            var passResult = CSharpLineAnalyzer.EvaluateSingleTree(sourceText, normalizedLines, root, options);

            var resolvedAnyInPass = false;
            for (var i = 0; i < lineCount; i++)
            {
                if (unresolved[i] && !passResult.DisabledLines[i])
                {
                    finalClassifications[i] = passResult.Classifications[i];
                    finalMatchedFlags[i] = passResult.MatchedFlags[i];
                    resolvedProjections[i] = passResult.Projection;
                    unresolved[i] = false;
                    unresolvedCount--;
                    resolvedAnyInPass = true;
                }
            }

            if (resolvedAnyInPass)
            {
                retainedProjections.Add(passResult.Projection);
            }

            foreach (var tokenSpan in passResult.DiFieldTokenSpans)
            {
                if (!primaryResult.DiFieldTokenSpans.Contains(tokenSpan))
                {
                    mergedDiFieldTokenSpans.Add(tokenSpan);
                }
            }
        }

        // M-1: いずれかのパスで DI 判定された readonly フィールドを、各行を解決した射影へトークン単位で OR マージし再分類
        if (options.ExcludeDiBoilerplate && mergedDiFieldTokenSpans.Count > 0)
        {
            var affectedLines = new HashSet<int>();
            foreach (var projection in retainedProjections)
            {
                affectedLines.Clear();
                foreach (var span in mergedDiFieldTokenSpans)
                {
                    projection.MarkSpanExcludingAttributes(span, LineRuleFlags.DiBoilerplate, affectedLines);
                }

                foreach (var lineIdx in affectedLines)
                {
                    if (lineIdx >= 0 && lineIdx < lineCount &&
                        ReferenceEquals(resolvedProjections[lineIdx], projection))
                    {
                        var (cls, flags) = CSharpLineAnalyzer.ResolveLineClassification(projection[lineIdx], options);
                        finalClassifications[lineIdx] = cls;
                        finalMatchedFlags[lineIdx] = flags;
                    }
                }
            }
        }

        // 到達不能ブランチ（#if false 等）の残余行をトークンレベルで安全にフォールバック分類
        if (unresolvedCount > 0)
        {
            ApplyTokenFallbackForUnresolved(normalizedLines, unresolved, finalClassifications, finalMatchedFlags, options);
        }

        return (finalClassifications, finalMatchedFlags);
    }

    private static List<IReadOnlyList<string>> BuildCandidateSymbolSets(SyntaxNode root)
    {
        var allSymbols = new HashSet<string>(StringComparer.Ordinal);
        var positiveBranchSets = new List<HashSet<string>>();

        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (!trivia.HasStructure) continue;
            var structure = trivia.GetStructure();

            ExpressionSyntax? condition = structure switch
            {
                IfDirectiveTriviaSyntax ifDir => ifDir.Condition,
                ElifDirectiveTriviaSyntax elifDir => elifDir.Condition,
                _ => null
            };

            if (condition is null) continue;

            foreach (var id in condition.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                allSymbols.Add(id.Identifier.Text);
            }

            // 条件式を真にする肯定シンボル集合を抽出（例: DEBUG && !TRACE → { "DEBUG" }）
            var positive = new HashSet<string>(StringComparer.Ordinal);
            ExtractPositiveSymbols(condition, negated: false, positive);
            if (positive.Count > 0)
            {
                positiveBranchSets.Add(positive);
            }
        }

        var result = new List<IReadOnlyList<string>>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(IEnumerable<string> symbols)
        {
            var arr = symbols.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            if (arr.Length == 0) return;
            var key = string.Join('|', arr);
            if (seenKeys.Add(key))
            {
                result.Add(arr);
            }
        }

        // 1. 各 #if / #elif ブランチの肯定シンボル集合（#if DEBUG && !TRACE や #elif NET8_0 を直接活性化）
        foreach (var set in positiveBranchSets)
        {
            TryAdd(set);
        }

        // 2. 個別シンボル単体（#if NET10_0 ... #elif NET8_0 ... の各ブランチ活性化）
        foreach (var sym in allSymbols)
        {
            TryAdd([sym]);
        }

        // 3. 全シンボル同時定義（ネストした #if A の内側の #if B 等を活性化）
        if (allSymbols.Count > 1)
        {
            TryAdd(allSymbols);
        }

        return result;
    }

    private static void ExtractPositiveSymbols(ExpressionSyntax expr, bool negated, HashSet<string> positive)
    {
        switch (expr)
        {
            case IdentifierNameSyntax id:
                if (!negated)
                {
                    positive.Add(id.Identifier.Text);
                }
                break;

            case PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.LogicalNotExpression):
                ExtractPositiveSymbols(unary.Operand, !negated, positive);
                break;

            case ParenthesizedExpressionSyntax paren:
                ExtractPositiveSymbols(paren.Expression, negated, positive);
                break;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.LogicalAndExpression) || bin.IsKind(SyntaxKind.LogicalOrExpression):
                ExtractPositiveSymbols(bin.Left, negated, positive);
                ExtractPositiveSymbols(bin.Right, negated, positive);
                break;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.EqualsExpression):
                if (bin.Left is IdentifierNameSyntax lId && bin.Right is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.TrueLiteralExpression })
                {
                    if (!negated) positive.Add(lId.Identifier.Text);
                }
                break;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.NotEqualsExpression):
                if (bin.Left is IdentifierNameSyntax nlId && bin.Right is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.FalseLiteralExpression })
                {
                    if (!negated) positive.Add(nlId.Identifier.Text);
                }
                break;
        }
    }

    private static void ApplyTokenFallbackForUnresolved(
        NormalizedSourceLine[] normalizedLines,
        bool[] unresolved,
        LineClassification[] classifications,
        LineRuleFlags[] matchedFlags,
        AnalysisOptions options)
    {
        var i = 0;
        while (i < normalizedLines.Length)
        {
            if (!unresolved[i])
            {
                i++;
                continue;
            }

            var blockStart = i;
            while (i < normalizedLines.Length && unresolved[i])
            {
                i++;
            }
            var blockEnd = i - 1;

            // 連続する未解決ブロックを単一スニペットとしてレキシングし、行ごとに分類
            var snippetLines = new string[blockEnd - blockStart + 1];
            for (var k = 0; k < snippetLines.Length; k++)
            {
                snippetLines[k] = normalizedLines[blockStart + k].Text;
            }
            var snippet = string.Join('\n', snippetLines);
            var snippetSourceText = SourceText.From(snippet);
            var snippetNormalized = SourceLineNormalizer.Normalize(snippetSourceText, snippet);

            var tokens = SyntaxFactory.ParseTokens(snippet, options: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview));
            var hasToken = new bool[snippetLines.Length];
            var hasNonSymbolToken = new bool[snippetLines.Length];
            var hasComment = new bool[snippetLines.Length];

            foreach (var token in tokens)
            {
                if (!token.IsKind(SyntaxKind.EndOfFileToken) && token.Span.Length > 0)
                {
                    var s = Math.Clamp(snippetSourceText.Lines.GetLineFromPosition(token.SpanStart).LineNumber, 0, snippetLines.Length - 1);
                    var e = Math.Clamp(snippetSourceText.Lines.GetLineFromPosition(token.Span.End - 1).LineNumber, 0, snippetLines.Length - 1);
                    var isSym = LineTokenProjection.IsPureSymbolToken(token.Kind());
                    for (var l = s; l <= e; l++)
                    {
                        hasToken[l] = true;
                        if (!isSym) hasNonSymbolToken[l] = true;
                    }
                }

                foreach (var trivia in token.LeadingTrivia.Concat(token.TrailingTrivia))
                {
                    if (trivia.Span.Length > 0 && LineTokenProjection.IsCommentTrivia(trivia.Kind()))
                    {
                        var s = Math.Clamp(snippetSourceText.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber, 0, snippetLines.Length - 1);
                        var e = Math.Clamp(snippetSourceText.Lines.GetLineFromPosition(trivia.Span.End - 1).LineNumber, 0, snippetLines.Length - 1);
                        for (var l = s; l <= e; l++)
                        {
                            hasComment[l] = true;
                        }
                    }
                }
            }

            for (var k = 0; k < snippetLines.Length; k++)
            {
                var globalIdx = blockStart + k;
                if (hasNonSymbolToken[k])
                {
                    classifications[globalIdx] = LineClassification.Logic;
                    matchedFlags[globalIdx] = LineRuleFlags.None;
                }
                else if (hasToken[k])
                {
                    if (options.ExcludeSymbolOnlyLines)
                    {
                        classifications[globalIdx] = LineClassification.SymbolOnly;
                        matchedFlags[globalIdx] = LineRuleFlags.SymbolOnly;
                    }
                    else
                    {
                        classifications[globalIdx] = LineClassification.Logic;
                        matchedFlags[globalIdx] = LineRuleFlags.None;
                    }
                }
                else if (string.IsNullOrWhiteSpace(snippetLines[k]))
                {
                    if (options.ExcludeBlankLines)
                    {
                        classifications[globalIdx] = LineClassification.Blank;
                        matchedFlags[globalIdx] = LineRuleFlags.Blank;
                    }
                    else
                    {
                        classifications[globalIdx] = LineClassification.Logic;
                        matchedFlags[globalIdx] = LineRuleFlags.None;
                    }
                }
                else if (hasComment[k])
                {
                    if (options.ExcludeComments)
                    {
                        classifications[globalIdx] = LineClassification.Comment;
                        matchedFlags[globalIdx] = LineRuleFlags.Comment;
                    }
                    else
                    {
                        classifications[globalIdx] = LineClassification.Logic;
                        matchedFlags[globalIdx] = LineRuleFlags.None;
                    }
                }
                else
                {
                    classifications[globalIdx] = LineClassification.Logic;
                    matchedFlags[globalIdx] = LineRuleFlags.None;
                }
            }
        }
    }

    private static int CountTrue(bool[] arr)
    {
        var count = 0;
        foreach (var b in arr)
        {
            if (b) count++;
        }
        return count;
    }
}
