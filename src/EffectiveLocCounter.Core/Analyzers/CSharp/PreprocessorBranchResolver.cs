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
    private const int MaxRankingConditionEvaluations = 4096;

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

    private sealed record UnresolvedBranch(
        List<(ExpressionSyntax Expr, bool Expected)> Constraints,
        List<string> SymbolList,
        HashSet<string> SourceDefined,
        HashSet<string> SourceUndefined);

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

        var (candidateSymbolSets, solverBudgetExceeded) = BuildCandidateSymbolSets(sourceText, primaryRoot, unresolved);
        var mergedDiFieldTokenSpans = new HashSet<TextSpan>();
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
        var hitPassLimit = false;
        foreach (var symbols in candidateSymbolSets)
        {
            if (unresolvedCount == 0)
            {
                break;
            }
            if (passesRun >= MaxExtraAstPasses)
            {
                hitPassLimit = true;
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
                    mergedDiFieldTokenSpans.Add(tokenSpan);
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
            var hasUnverifiedBranches = unresolvedCount > 0 && (hitPassLimit || solverBudgetExceeded);
            var (constructorMergesByProjection, unmarksByProjection) = CollectConstructorCrossPassAdjustments(
                sourceText,
                unresolved,
                hasUnverifiedBranches,
                constructorObservations);

            if (mergedDiFieldTokenSpans.Count > 0 ||
                constructorMergesByProjection.Count > 0 ||
                unmarksByProjection.Count > 0)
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

                    // コンストラクタ用 Span は当該コンストラクタを構文解析した射影のみに限定適用する
                    if (constructorMergesByProjection.TryGetValue(projection, out var ctorSpansToMark))
                    {
                        foreach (var span in ctorSpansToMark)
                        {
                            projection.MarkSpanExcludingAttributes(span, LineRuleFlags.DiBoilerplate, affectedLines);
                        }
                    }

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
        }

        // 到達不能ブランチ（#if false 等）の残余行をトークンレベルで安全にフォールバック分類
        if (unresolvedCount > 0)
        {
            ApplyTokenFallbackForUnresolved(normalizedLines, unresolved, finalClassifications, finalMatchedFlags, options);
        }

        return (finalClassifications, finalMatchedFlags);
    }

    private static (
        Dictionary<LineTokenProjection, HashSet<TextSpan>> MergesByProjection,
        Dictionary<LineTokenProjection, HashSet<TextSpan>> UnmarksByProjection)
        CollectConstructorCrossPassAdjustments(
            SourceText sourceText,
            bool[] unresolved,
            bool hasUnverifiedBranches,
            List<(LineTokenProjection Projection, DiBoilerplateDetector.ConstructorDiAnalysis Analysis)> observations)
    {
        var mergesByProjection = new Dictionary<LineTokenProjection, HashSet<TextSpan>>();
        var unmarksByProjection = new Dictionary<LineTokenProjection, HashSet<TextSpan>>();
        var count = observations.Count;
        if (count == 0)
        {
            return (mergesByProjection, unmarksByProjection);
        }

        // IdentifierSpan または BodyAnchorSpan を共有する観測を連結成分として同一コンストラクタグループへ統合
        var parent = new int[count];
        for (var i = 0; i < count; i++)
        {
            parent[i] = i;
        }

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
            {
                parent[rb] = ra;
            }
        }

        var firstIndexByKey = new Dictionary<TextSpan, int>();
        for (var i = 0; i < count; i++)
        {
            var analysis = observations[i].Analysis;
            if (firstIndexByKey.TryGetValue(analysis.IdentifierSpan, out var existingId))
            {
                Union(i, existingId);
            }
            else
            {
                firstIndexByKey[analysis.IdentifierSpan] = i;
            }

            if (analysis.BodyAnchorSpan is TextSpan bodySpan)
            {
                if (firstIndexByKey.TryGetValue(bodySpan, out var existingBody))
                {
                    Union(i, existingBody);
                }
                else
                {
                    firstIndexByKey[bodySpan] = i;
                }
            }
        }

        var groups = new Dictionary<int, List<(LineTokenProjection Projection, DiBoilerplateDetector.ConstructorDiAnalysis Analysis)>>();
        for (var i = 0; i < count; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var group))
            {
                group = [];
                groups[root] = group;
            }
            group.Add(observations[i]);
        }

        foreach (var group in groups.Values)
        {
            var isDisqualifiedOrIncomplete = false;
            var unionAllParams = new HashSet<string>(StringComparer.Ordinal);
            var unionWiredParams = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (_, analysis) in group)
            {
                if (analysis.IsDisqualified ||
                    (hasUnverifiedBranches && HasUnresolvedLineInSpan(sourceText, unresolved, analysis.NodeSpan)))
                {
                    isDisqualifiedOrIncomplete = true;
                }

                unionAllParams.UnionWith(analysis.AllParamNames);
                unionWiredParams.UnionWith(analysis.WiredParamNames);
            }

            var isPureDiAcrossBranches = !isDisqualifiedOrIncomplete &&
                unionAllParams.Count > 0 &&
                unionAllParams.IsSubsetOf(unionWiredParams);

            if (!isPureDiAcrossBranches)
            {
                // いずれかのブランチで非DIロジック・未配線パラメータ・未確認分岐が存在する場合、
                // 別パスで純粋DI扱いされていた構造トークンから DiBoilerplate を解除する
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

            // 純粋DIコンストラクタ：各射影自身が構文解析したコンストラクタ内トークンのみを対象射影へ反映
            foreach (var (projection, analysis) in group)
            {
                if (analysis.IsPureDiInPass || analysis.AllTokenSpans.Count == 0)
                {
                    continue;
                }

                if (!mergesByProjection.TryGetValue(projection, out var spans))
                {
                    spans = [];
                    mergesByProjection[projection] = spans;
                }
                spans.UnionWith(analysis.AllTokenSpans);
            }
        }

        return (mergesByProjection, unmarksByProjection);
    }

    private static bool HasUnresolvedLineInSpan(SourceText sourceText, bool[] unresolved, TextSpan span)
    {
        if (span.Length == 0 || unresolved.Length == 0)
        {
            return false;
        }

        var startLine = Math.Clamp(sourceText.Lines.GetLineFromPosition(span.Start).LineNumber, 0, unresolved.Length - 1);
        var endLine = Math.Clamp(sourceText.Lines.GetLineFromPosition(span.End - 1).LineNumber, 0, unresolved.Length - 1);
        for (var i = startLine; i <= endLine; i++)
        {
            if (unresolved[i])
            {
                return true;
            }
        }
        return false;
    }

    private static (List<IReadOnlyList<string>> CandidateSymbolSets, bool SolverBudgetExceeded) BuildCandidateSymbolSets(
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

            if (structure is IfDirectiveTriviaSyntax or ElifDirectiveTriviaSyntax or ElseDirectiveTriviaSyntax or EndIfDirectiveTriviaSyntax
                or DefineDirectiveTriviaSyntax or UndefDirectiveTriviaSyntax)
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

        // 1. 親ディレクティブの条件スタックおよびトップレベル #define / #undef を追跡し、未解決区間ごとの制約を収集
        var stack = new List<DirectiveFrame>();
        var sourceDefined = new HashSet<string>(StringComparer.Ordinal);
        var sourceUndefined = new HashSet<string>(StringComparer.Ordinal);
        var unresolvedBranches = new List<UnresolvedBranch>();
        var symbolFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        var lineCount = unresolved.Length;

        for (var i = 0; i < directives.Count; i++)
        {
            var (lineIndex, directive) = directives[i];
            switch (directive)
            {
                case DefineDirectiveTriviaSyntax defDir when stack.Count == 0:
                    if (!defDir.Name.IsMissing && !string.IsNullOrEmpty(defDir.Name.Text))
                    {
                        sourceDefined.Add(defDir.Name.Text);
                        sourceUndefined.Remove(defDir.Name.Text);
                    }
                    break;

                case UndefDirectiveTriviaSyntax undefDir when stack.Count == 0:
                    if (!undefDir.Name.IsMissing && !string.IsNullOrEmpty(undefDir.Name.Text))
                    {
                        sourceUndefined.Add(undefDir.Name.Text);
                        sourceDefined.Remove(undefDir.Name.Text);
                    }
                    break;

                case DefineDirectiveTriviaSyntax:
                case UndefDirectiveTriviaSyntax:
                    break;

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

            var branch = TryBuildUnresolvedBranch(stack, sourceDefined, sourceUndefined);
            if (branch is not null)
            {
                unresolvedBranches.Add(branch);
                foreach (var sym in branch.SymbolList)
                {
                    symbolFrequency[sym] = symbolFrequency.TryGetValue(sym, out var freq) ? freq + 1 : 1;
                }
            }
        }

        var rawCandidates = new List<string[]>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(IEnumerable<string> symbols)
        {
            var arr = symbols.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            if (arr.Length == 0) return;
            var key = string.Join('|', arr);
            if (seenKeys.Add(key))
            {
                rawCandidates.Add(arr);
            }
        }

        // 2. 各未解決区間を充足するシンボル集合を頻度優先・単体優先で生成
        var solverBudgetExceeded = false;
        foreach (var branch in unresolvedBranches)
        {
            var solved = TrySolveBranchConstraints(branch, symbolFrequency, out var branchBudgetExceeded);
            if (branchBudgetExceeded)
            {
                solverBudgetExceeded = true;
            }

            if (solved is not null && solved.Count > 0)
            {
                TryAdd(solved);
            }
        }

        // 3. フォールバック：全シンボル同時定義（複数独立 #if ブロック等向け）
        if (allSymbols.Count > 1)
        {
            var fallbackSymbols = allSymbols.Where(s => !sourceUndefined.Contains(s) && !sourceDefined.Contains(s)).ToArray();
            if (fallbackSymbols.Length > 1)
            {
                TryAdd(fallbackSymbols);
            }
        }

        // 4. 同時に活性化する未解決区間数が多い候補を優先（同点は生成順を維持）
        // 大規模ファイルの O(n³) 評価を避けるため、見積もり条件評価回数が予算を超える場合は生成順をそのまま使用
        long totalBranchConstraints = 0;
        foreach (var branch in unresolvedBranches)
        {
            totalBranchConstraints += branch.Constraints.Count;
        }

        if (rawCandidates.Count <= 1 ||
            unresolvedBranches.Count <= 1 ||
            totalBranchConstraints > MaxRankingConditionEvaluations ||
            (long)rawCandidates.Count * totalBranchConstraints > MaxRankingConditionEvaluations)
        {
            return (rawCandidates.Cast<IReadOnlyList<string>>().ToList(), solverBudgetExceeded);
        }

        var ranked = new List<(string[] Symbols, int Coverage, int Order)>(rawCandidates.Count);
        for (var idx = 0; idx < rawCandidates.Count; idx++)
        {
            var candidate = rawCandidates[idx];
            var coverage = CountActivatedBranches(candidate, unresolvedBranches);
            ranked.Add((candidate, coverage, idx));
        }

        ranked.Sort(static (a, b) =>
        {
            var cmp = b.Coverage.CompareTo(a.Coverage);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var result = new List<IReadOnlyList<string>>(ranked.Count);
        foreach (var item in ranked)
        {
            result.Add(item.Symbols);
        }

        return (result, solverBudgetExceeded);
    }

    private static UnresolvedBranch? TryBuildUnresolvedBranch(
        List<DirectiveFrame> stack,
        HashSet<string> sourceDefined,
        HashSet<string> sourceUndefined)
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

        return new UnresolvedBranch(
            constraints,
            symbolList,
            new HashSet<string>(sourceDefined, StringComparer.Ordinal),
            new HashSet<string>(sourceUndefined, StringComparer.Ordinal));
    }

    private static int CountActivatedBranches(string[] candidate, List<UnresolvedBranch> branches)
    {
        var activated = 0;
        var effective = new HashSet<string>(StringComparer.Ordinal);

        foreach (var branch in branches)
        {
            effective.Clear();
            foreach (var sym in candidate)
            {
                if (!branch.SourceUndefined.Contains(sym))
                {
                    effective.Add(sym);
                }
            }
            effective.UnionWith(branch.SourceDefined);

            if (EvaluateAll(branch.Constraints, effective))
            {
                activated++;
            }
        }

        return activated;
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

    private static HashSet<string>? TrySolveBranchConstraints(
        UnresolvedBranch branch,
        Dictionary<string, int> symbolFrequency,
        out bool budgetExceeded)
    {
        budgetExceeded = false;

        if (EvaluateAll(branch.Constraints, branch.SourceDefined))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var forcedTrue = new HashSet<string>(branch.SourceDefined, StringComparer.Ordinal);
        var forcedFalse = new HashSet<string>(branch.SourceUndefined, StringComparer.Ordinal);
        foreach (var (expr, expected) in branch.Constraints)
        {
            if (!TryExtractForcedAssignments(expr, expected, forcedTrue, forcedFalse))
            {
                return null;
            }
        }

        if (EvaluateAll(branch.Constraints, forcedTrue))
        {
            return SubtractSourceDefined(forcedTrue, branch.SourceDefined);
        }

        // 未解決区間全体での出現頻度降順（同点は元の出現順）で自由変数を整列
        var freeCandidates = new List<(string Symbol, int Frequency, int Order)>();
        for (var i = 0; i < branch.SymbolList.Count; i++)
        {
            var sym = branch.SymbolList[i];
            if (!forcedTrue.Contains(sym) && !forcedFalse.Contains(sym))
            {
                var freq = symbolFrequency.TryGetValue(sym, out var f) ? f : 0;
                freeCandidates.Add((sym, freq, i));
            }
        }

        if (freeCandidates.Count == 0)
        {
            return null;
        }

        freeCandidates.Sort(static (a, b) =>
        {
            var cmp = b.Frequency.CompareTo(a.Frequency);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var freeSymbols = new List<string>(freeCandidates.Count);
        foreach (var item in freeCandidates)
        {
            freeSymbols.Add(item.Symbol);
        }

        // 1. 単体追加候補（forcedTrue ∪ { sym }）を頻度優先で先行試行（共通シンボル活用＆多変数式での探索打ち切り回避）
        var working = new HashSet<string>(forcedTrue, StringComparer.Ordinal);
        foreach (var sym in freeSymbols)
        {
            working.Add(sym);
            if (EvaluateAll(branch.Constraints, working))
            {
                return SubtractSourceDefined(working, branch.SourceDefined);
            }
            working.Remove(sym);
        }

        // 2. 有界バックトラッキング探索
        var remainingSteps = MaxSolverSearchSteps;
        if (SearchSatisfyingAssignment(branch.Constraints, freeSymbols, 0, working, ref remainingSteps))
        {
            return SubtractSourceDefined(working, branch.SourceDefined);
        }

        // 3. 自由変数をすべて真にするフォールバック
        var allFreeTrue = new HashSet<string>(forcedTrue, StringComparer.Ordinal);
        allFreeTrue.UnionWith(freeSymbols);
        if (EvaluateAll(branch.Constraints, allFreeTrue))
        {
            return SubtractSourceDefined(allFreeTrue, branch.SourceDefined);
        }

        if (remainingSteps <= 0)
        {
            budgetExceeded = true;
        }
        return null;
    }

    private static HashSet<string> SubtractSourceDefined(HashSet<string> solution, HashSet<string> sourceDefined)
    {
        if (sourceDefined.Count == 0)
        {
            return solution;
        }

        var result = new HashSet<string>(solution, StringComparer.Ordinal);
        result.ExceptWith(sourceDefined);
        return result;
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
