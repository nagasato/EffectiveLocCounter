using EffectiveLocCounter.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

/// <summary>
/// #if / #elif / #else ブロック内の非アクティブブランチを条件式評価ベースで多パス解決する。
/// ・最大8パスで未到達ブランチ（ネストした #if / #elif / #else・&& !SYM 等）を完全なASTで解析
/// ・readonly フィールドおよび純粋 DI コンストラクタの判定をトークン TextSpan 粒度でパス間マージ
/// ・#if false 等の到達不能ブランチは ParseTokens フォールバックで安全に分類
/// </summary>
internal static class PreprocessorBranchResolver
{
    private const int MaxExtraAstPasses = 8;
    private const int MaxSolverSearchSteps = 512;

    private sealed class DirectiveFrame
    {
        public DirectiveFrame(ExpressionSyntax condition)
        {
            CurrentCondition = condition;
        }

        public List<ExpressionSyntax> PriorConditions { get; } = [];
        public ExpressionSyntax? CurrentCondition { get; set; }
        public bool IsUnreachableBranch { get; set; }
    }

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

        var candidateSymbolSets = BuildCandidateSymbolSets(sourceText, primaryRoot, unresolved);
        var mergedDiTokenSpans = new HashSet<TextSpan>();
        var constructorObservations = new List<(LineTokenProjection Projection, DiBoilerplateDetector.ConstructorDiAnalysis Analysis)>();
        foreach (var analysis in primaryResult.DiResult.ConstructorAnalyses)
        {
            constructorObservations.Add((primaryResult.Projection, analysis));
        }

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

            foreach (var tokenSpan in passResult.DiResult.DiFieldTokenSpans)
            {
                if (!primaryResult.DiResult.DiFieldTokenSpans.Contains(tokenSpan))
                {
                    mergedDiTokenSpans.Add(tokenSpan);
                }
            }

            foreach (var analysis in passResult.DiResult.ConstructorAnalyses)
            {
                constructorObservations.Add((passResult.Projection, analysis));
            }
        }

        // M-1: DI フィールドおよび純粋 DI コンストラクタの判定を、各行を解決した射影へトークン単位で反映し再分類
        if (options.ExcludeDiBoilerplate)
        {
            var unmarksByProjection = CollectConstructorCrossPassAdjustments(constructorObservations, mergedDiTokenSpans);

            if (mergedDiTokenSpans.Count > 0 || unmarksByProjection.Count > 0)
            {
                var affectedLines = new HashSet<int>();
                foreach (var projection in retainedProjections)
                {
                    affectedLines.Clear();

                    if (unmarksByProjection.TryGetValue(projection, out var spansToUnmark))
                    {
                        foreach (var span in spansToUnmark)
                        {
                            projection.UnmarkSpan(span, LineRuleFlags.DiBoilerplate, affectedLines);
                        }
                    }

                    foreach (var span in mergedDiTokenSpans)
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
        }

        // 到達不能ブランチ（#if false 等）の残余行をトークンレベルで安全にフォールバック分類
        if (unresolvedCount > 0)
        {
            ApplyTokenFallbackForUnresolved(normalizedLines, unresolved, finalClassifications, finalMatchedFlags, options);
        }

        return (finalClassifications, finalMatchedFlags);
    }

    private static Dictionary<LineTokenProjection, HashSet<TextSpan>> CollectConstructorCrossPassAdjustments(
        List<(LineTokenProjection Projection, DiBoilerplateDetector.ConstructorDiAnalysis Analysis)> observations,
        HashSet<TextSpan> mergedDiTokenSpans)
    {
        var unmarksByProjection = new Dictionary<LineTokenProjection, HashSet<TextSpan>>();
        if (observations.Count == 0)
        {
            return unmarksByProjection;
        }

        var disqualifiedKeys = new HashSet<TextSpan>();
        var groupedByIdentifier = new Dictionary<TextSpan, List<(LineTokenProjection Projection, DiBoilerplateDetector.ConstructorDiAnalysis Analysis)>>();

        foreach (var obs in observations)
        {
            if (obs.Analysis.IsDisqualified)
            {
                disqualifiedKeys.Add(obs.Analysis.IdentifierSpan);
                if (obs.Analysis.BodyAnchorSpan is TextSpan bodySpan)
                {
                    disqualifiedKeys.Add(bodySpan);
                }
            }

            if (!groupedByIdentifier.TryGetValue(obs.Analysis.IdentifierSpan, out var group))
            {
                group = [];
                groupedByIdentifier[obs.Analysis.IdentifierSpan] = group;
            }
            group.Add(obs);
        }

        foreach (var group in groupedByIdentifier.Values)
        {
            var isGroupDisqualified = false;
            foreach (var (_, analysis) in group)
            {
                if (analysis.IsDisqualified ||
                    disqualifiedKeys.Contains(analysis.IdentifierSpan) ||
                    (analysis.BodyAnchorSpan is TextSpan b && disqualifiedKeys.Contains(b)))
                {
                    isGroupDisqualified = true;
                    break;
                }
            }

            if (isGroupDisqualified)
            {
                // いずれかのブランチで非DIロジックを持つコンストラクタが別パスで純粋DI扱いされていた場合、
                // ヘッダ・括弧等の純粋DI専用トークンから DiBoilerplate を解除する
                foreach (var (projection, analysis) in group)
                {
                    if (!analysis.IsPureDiInPass || analysis.StructuralOnlyTokenSpans.Count == 0)
                    {
                        continue;
                    }

                    if (!unmarksByProjection.TryGetValue(projection, out var spans))
                    {
                        spans = [];
                        unmarksByProjection[projection] = spans;
                    }
                    spans.UnionWith(analysis.StructuralOnlyTokenSpans);
                }
                continue;
            }

            var unionAllParams = new HashSet<string>(StringComparer.Ordinal);
            var unionWiredParams = new HashSet<string>(StringComparer.Ordinal);
            var allPassesAlreadyPureDi = true;

            foreach (var (_, analysis) in group)
            {
                unionAllParams.UnionWith(analysis.AllParamNames);
                unionWiredParams.UnionWith(analysis.WiredParamNames);
                if (!analysis.IsPureDiInPass)
                {
                    allPassesAlreadyPureDi = false;
                }
            }

            if (!allPassesAlreadyPureDi &&
                unionAllParams.Count > 0 &&
                unionAllParams.IsSubsetOf(unionWiredParams))
            {
                foreach (var (_, analysis) in group)
                {
                    mergedDiTokenSpans.UnionWith(analysis.AllTokenSpans);
                }
            }
        }

        return unmarksByProjection;
    }

    private static List<IReadOnlyList<string>> BuildCandidateSymbolSets(
        SourceText sourceText,
        SyntaxNode root,
        bool[] unresolved)
    {
        var directives = new List<(int LineIndex, DirectiveTriviaSyntax Directive)>();
        var allSymbols = new HashSet<string>(StringComparer.Ordinal);

        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (!trivia.HasStructure) continue;
            var structure = trivia.GetStructure();

            if (structure is IfDirectiveTriviaSyntax or ElifDirectiveTriviaSyntax or ElseDirectiveTriviaSyntax or EndIfDirectiveTriviaSyntax)
            {
                var lineIndex = sourceText.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber;
                directives.Add((lineIndex, (DirectiveTriviaSyntax)structure));

                ExpressionSyntax? condition = structure switch
                {
                    IfDirectiveTriviaSyntax ifDir => ifDir.Condition,
                    ElifDirectiveTriviaSyntax elifDir => elifDir.Condition,
                    _ => null
                };

                if (condition is not null)
                {
                    CollectSymbols(condition, allSymbols);
                }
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

        // 1. 親ディレクティブの条件スタック（現在条件=真・先行兄弟条件=偽）を加味して未解決ブランチのシンボル集合を生成
        var stack = new List<DirectiveFrame>();
        var lineCount = unresolved.Length;

        for (var i = 0; i < directives.Count; i++)
        {
            var (lineIndex, directive) = directives[i];
            switch (directive)
            {
                case IfDirectiveTriviaSyntax ifDir:
                    stack.Add(new DirectiveFrame(ifDir.Condition));
                    break;

                case ElifDirectiveTriviaSyntax elifDir:
                    if (stack.Count > 0)
                    {
                        var top = stack[^1];
                        if (top.CurrentCondition is not null)
                        {
                            top.PriorConditions.Add(top.CurrentCondition);
                        }
                        else
                        {
                            top.IsUnreachableBranch = true;
                        }
                        top.CurrentCondition = elifDir.Condition;
                    }
                    break;

                case ElseDirectiveTriviaSyntax:
                    if (stack.Count > 0)
                    {
                        var top = stack[^1];
                        if (top.CurrentCondition is not null)
                        {
                            top.PriorConditions.Add(top.CurrentCondition);
                        }
                        else
                        {
                            top.IsUnreachableBranch = true;
                        }
                        top.CurrentCondition = null;
                    }
                    break;

                case EndIfDirectiveTriviaSyntax:
                    if (stack.Count > 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }
                    break;
            }

            if (stack.Count == 0)
            {
                continue;
            }

            var nextLineIndex = i + 1 < directives.Count ? directives[i + 1].LineIndex : lineCount;
            if (!HasUnresolvedLineInRange(unresolved, lineIndex + 1, nextLineIndex))
            {
                continue;
            }

            var solved = TrySolveStackConstraints(stack);
            if (solved is not null && solved.Count > 0)
            {
                TryAdd(solved);
            }
        }

        // 2. フォールバック：全シンボル同時定義（複数独立 #if ブロック等向け）
        if (allSymbols.Count > 1)
        {
            TryAdd(allSymbols);
        }

        return result;
    }

    private static bool HasUnresolvedLineInRange(bool[] unresolved, int startInclusive, int endExclusive)
    {
        var start = Math.Max(0, startInclusive);
        var end = Math.Min(unresolved.Length, endExclusive);
        for (var i = start; i < end; i++)
        {
            if (unresolved[i])
            {
                return true;
            }
        }
        return false;
    }

    private static HashSet<string>? TrySolveStackConstraints(List<DirectiveFrame> stack)
    {
        var constraints = new List<(ExpressionSyntax Expr, bool Expected)>();
        var symbolList = new List<string>();
        var symbolSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var frame in stack)
        {
            if (frame.IsUnreachableBranch)
            {
                return null;
            }

            foreach (var prior in frame.PriorConditions)
            {
                constraints.Add((prior, false));
                CollectSymbolsOrdered(prior, symbolList, symbolSet);
            }

            if (frame.CurrentCondition is not null)
            {
                constraints.Add((frame.CurrentCondition, true));
                CollectSymbolsOrdered(frame.CurrentCondition, symbolList, symbolSet);
            }
        }

        var emptySet = new HashSet<string>(StringComparer.Ordinal);
        if (EvaluateAll(constraints, emptySet))
        {
            return emptySet;
        }

        var forcedTrue = new HashSet<string>(StringComparer.Ordinal);
        var forcedFalse = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (expr, expected) in constraints)
        {
            if (!TryExtractForcedAssignments(expr, expected, forcedTrue, forcedFalse))
            {
                return null;
            }
        }

        if (EvaluateAll(constraints, forcedTrue))
        {
            return forcedTrue;
        }

        var freeSymbols = new List<string>();
        foreach (var sym in symbolList)
        {
            if (!forcedTrue.Contains(sym) && !forcedFalse.Contains(sym))
            {
                freeSymbols.Add(sym);
            }
        }

        if (freeSymbols.Count == 0)
        {
            return null;
        }

        var working = new HashSet<string>(forcedTrue, StringComparer.Ordinal);
        var remainingSteps = MaxSolverSearchSteps;
        if (SearchSatisfyingAssignment(constraints, freeSymbols, 0, working, ref remainingSteps))
        {
            return working;
        }

        var allFreeTrue = new HashSet<string>(forcedTrue, StringComparer.Ordinal);
        allFreeTrue.UnionWith(freeSymbols);
        return EvaluateAll(constraints, allFreeTrue) ? allFreeTrue : null;
    }

    private static bool SearchSatisfyingAssignment(
        List<(ExpressionSyntax Expr, bool Expected)> constraints,
        List<string> freeSymbols,
        int index,
        HashSet<string> current,
        ref int remainingSteps)
    {
        if (remainingSteps <= 0)
        {
            return false;
        }

        if (index == freeSymbols.Count)
        {
            remainingSteps--;
            return EvaluateAll(constraints, current);
        }

        // 最小シンボル集合を優先するため、先に false を試行してから true を試行
        if (SearchSatisfyingAssignment(constraints, freeSymbols, index + 1, current, ref remainingSteps))
        {
            return true;
        }

        if (remainingSteps <= 0)
        {
            return false;
        }

        var sym = freeSymbols[index];
        current.Add(sym);
        if (SearchSatisfyingAssignment(constraints, freeSymbols, index + 1, current, ref remainingSteps))
        {
            return true;
        }
        current.Remove(sym);
        return false;
    }

    private static bool EvaluateAll(
        List<(ExpressionSyntax Expr, bool Expected)> constraints,
        HashSet<string> definedSymbols)
    {
        foreach (var (expr, expected) in constraints)
        {
            if (EvaluateCondition(expr, definedSymbols) != expected)
            {
                return false;
            }
        }
        return true;
    }

    private static bool EvaluateCondition(ExpressionSyntax expr, HashSet<string> definedSymbols) => expr switch
    {
        IdentifierNameSyntax id when !id.IsMissing && !string.IsNullOrEmpty(id.Identifier.Text) =>
            definedSymbols.Contains(id.Identifier.Text),
        LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.TrueLiteralExpression) => true,
        LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.FalseLiteralExpression) => false,
        ParenthesizedExpressionSyntax paren => EvaluateCondition(paren.Expression, definedSymbols),
        PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.LogicalNotExpression) =>
            !EvaluateCondition(unary.Operand, definedSymbols),
        BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.LogicalAndExpression) =>
            EvaluateCondition(bin.Left, definedSymbols) && EvaluateCondition(bin.Right, definedSymbols),
        BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.LogicalOrExpression) =>
            EvaluateCondition(bin.Left, definedSymbols) || EvaluateCondition(bin.Right, definedSymbols),
        BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.EqualsExpression) =>
            EvaluateCondition(bin.Left, definedSymbols) == EvaluateCondition(bin.Right, definedSymbols),
        BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.NotEqualsExpression) =>
            EvaluateCondition(bin.Left, definedSymbols) != EvaluateCondition(bin.Right, definedSymbols),
        _ => false
    };

    private static bool TryExtractForcedAssignments(
        ExpressionSyntax expr,
        bool expected,
        HashSet<string> forcedTrue,
        HashSet<string> forcedFalse)
    {
        switch (expr)
        {
            case IdentifierNameSyntax id when !id.IsMissing && !string.IsNullOrEmpty(id.Identifier.Text):
                var name = id.Identifier.Text;
                if (expected)
                {
                    if (forcedFalse.Contains(name)) return false;
                    forcedTrue.Add(name);
                }
                else
                {
                    if (forcedTrue.Contains(name)) return false;
                    forcedFalse.Add(name);
                }
                return true;

            case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.TrueLiteralExpression):
                return expected;

            case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.FalseLiteralExpression):
                return !expected;

            case ParenthesizedExpressionSyntax paren:
                return TryExtractForcedAssignments(paren.Expression, expected, forcedTrue, forcedFalse);

            case PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.LogicalNotExpression):
                return TryExtractForcedAssignments(unary.Operand, !expected, forcedTrue, forcedFalse);

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.LogicalAndExpression):
                if (expected)
                {
                    return TryExtractForcedAssignments(bin.Left, true, forcedTrue, forcedFalse)
                        && TryExtractForcedAssignments(bin.Right, true, forcedTrue, forcedFalse);
                }
                return true;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.LogicalOrExpression):
                if (!expected)
                {
                    return TryExtractForcedAssignments(bin.Left, false, forcedTrue, forcedFalse)
                        && TryExtractForcedAssignments(bin.Right, false, forcedTrue, forcedFalse);
                }
                return true;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.EqualsExpression):
                if (TryGetBoolLiteral(bin.Right, out var eqRight))
                {
                    return TryExtractForcedAssignments(bin.Left, expected ? eqRight : !eqRight, forcedTrue, forcedFalse);
                }
                if (TryGetBoolLiteral(bin.Left, out var eqLeft))
                {
                    return TryExtractForcedAssignments(bin.Right, expected ? eqLeft : !eqLeft, forcedTrue, forcedFalse);
                }
                return true;

            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.NotEqualsExpression):
                if (TryGetBoolLiteral(bin.Right, out var neRight))
                {
                    return TryExtractForcedAssignments(bin.Left, expected ? !neRight : neRight, forcedTrue, forcedFalse);
                }
                if (TryGetBoolLiteral(bin.Left, out var neLeft))
                {
                    return TryExtractForcedAssignments(bin.Right, expected ? !neLeft : neLeft, forcedTrue, forcedFalse);
                }
                return true;

            default:
                return true;
        }
    }

    private static bool TryGetBoolLiteral(ExpressionSyntax expr, out bool value)
    {
        if (expr is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.TrueLiteralExpression))
            {
                value = true;
                return true;
            }
            if (lit.IsKind(SyntaxKind.FalseLiteralExpression))
            {
                value = false;
                return true;
            }
        }
        value = false;
        return false;
    }

    private static void CollectSymbols(ExpressionSyntax expr, HashSet<string> target)
    {
        foreach (var id in expr.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (!id.IsMissing && !string.IsNullOrEmpty(id.Identifier.Text))
            {
                target.Add(id.Identifier.Text);
            }
        }
    }

    private static void CollectSymbolsOrdered(ExpressionSyntax expr, List<string> ordered, HashSet<string> seen)
    {
        foreach (var id in expr.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (!id.IsMissing && !string.IsNullOrEmpty(id.Identifier.Text) && seen.Add(id.Identifier.Text))
            {
                ordered.Add(id.Identifier.Text);
            }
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
