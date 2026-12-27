using EffectiveLocCounter.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

/// <summary>
/// DIボイラープレート判定（通常コンストラクタ注入・C# 12プライマリコンストラクタDI・DIコンテナ登録）。
/// </summary>
internal static class DiBoilerplateDetector
{
    private static readonly HashSet<string> NonDiBclTypeNames = new(StringComparer.Ordinal)
    {
        "IPAddress", "IPEndPoint", "IntPtr", "UIntPtr",
        "IComparable", "IEquatable", "IFormattable", "IConvertible", "ICloneable",
        "IDisposable", "IAsyncDisposable", "IFormatProvider", "ISpanFormattable",
        "IUtf8SpanFormattable", "INumber", "ICustomFormatter",
        "IEnumerable", "ICollection", "IList", "IDictionary", "ISet",
        "IReadOnlyList", "IReadOnlyCollection", "IReadOnlySet", "IReadOnlyDictionary",
        "IAsyncEnumerable", "IQueryable", "IOrderedEnumerable", "IOrderedQueryable"
    };

    private static readonly HashSet<string> GenericWrapperNeedsInnerCheck = new(StringComparer.Ordinal)
    {
        "IEnumerable", "ICollection", "IList", "IDictionary", "ISet",
        "IReadOnlyList", "IReadOnlyCollection", "IReadOnlySet", "IReadOnlyDictionary",
        "IAsyncEnumerable", "IQueryable", "Lazy", "Func"
    };

    private static readonly HashSet<string> ExactDiTypeNames = new(StringComparer.Ordinal)
    {
        "HttpClient", "TimeProvider", "IConfiguration", "IServiceProvider",
        "IServiceScopeFactory", "IHostEnvironment", "IWebHostEnvironment",
        "ILogger", "IMediator", "IMemoryCache", "IDistributedCache",
        "IHttpClientFactory", "IOptions", "IOptionsSnapshot", "IOptionsMonitor",
        "DbContextOptions"
    };

    private static readonly HashSet<string> DiRegistrationMethodNames = new(StringComparer.Ordinal)
    {
        "AddScoped", "AddTransient", "AddSingleton",
        "TryAddScoped", "TryAddTransient", "TryAddSingleton", "TryAddEnumerable",
        "AddKeyedScoped", "AddKeyedTransient", "AddKeyedSingleton",
        "AddHostedService", "AddHttpClient",
        "AddDbContext", "AddDbContextFactory", "AddDbContextPool",
        "AddOptions", "Configure", "PostConfigure",
        "AddControllers", "AddControllersWithViews", "AddRazorPages",
        "AddEndpointsApiExplorer", "AddSwaggerGen", "AddOpenApi",
        "AddLogging", "AddMemoryCache", "AddDistributedMemoryCache",
        "AddAuthentication", "AddAuthorization", "AddCors",
        "AddHealthChecks", "AddProblemDetails",
        "AddMediatR", "AddAutoMapper", "AddFluentValidation",
        "AddValidatorsFromAssembly", "AddValidatorsFromAssemblyContaining"
    };

    internal sealed record DiDetectionResult(
        HashSet<TextSpan> DiFieldTokenSpans,
        List<ConstructorDiAnalysis> ConstructorAnalyses);

    internal sealed record ConstructorDiAnalysis(
        TextSpan IdentifierSpan,
        TextSpan? BodyAnchorSpan,
        bool IsDisqualified,
        bool IsPureDiInPass,
        HashSet<string> AllParamNames,
        HashSet<string> WiredParamNames,
        HashSet<TextSpan> AllTokenSpans,
        HashSet<TextSpan> StructuralOnlyTokenSpans);

    /// <summary>
    /// DIボイラープレートを検出し、マークした readonly フィールドの非属性トークンSpan集合と
    /// コンストラクタ解析結果（#if跨ぎパス間マージ用）を返す。
    /// </summary>
    public static DiDetectionResult Apply(SyntaxNode root, LineTokenProjection projection, AnalysisOptions options)
    {
        var diFieldTokenSpans = new HashSet<TextSpan>();
        var constructorAnalyses = new List<ConstructorDiAnalysis>();

        if (options.ExcludeDiBoilerplate)
        {
            foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl is InterfaceDeclarationSyntax)
                {
                    continue;
                }

                var readonlyFields = CollectReadonlyFields(typeDecl);

                // 1. 通常コンストラクタ注入
                foreach (var ctor in typeDecl.Members.OfType<ConstructorDeclarationSyntax>())
                {
                    AnalyzeConstructorInjection(ctor, readonlyFields, projection, options, diFieldTokenSpans, constructorAnalyses);
                }

                // 2. C# 12+ プライマリコンストラクタDI（recordはRecordDeclarationルール側で扱うため除外）
                if (typeDecl is ClassDeclarationSyntax or StructDeclarationSyntax &&
                    typeDecl.ParameterList is not null &&
                    typeDecl.ParameterList.Parameters.Count > 0)
                {
                    AnalyzePrimaryConstructorInjection(typeDecl, readonlyFields, projection, options, diFieldTokenSpans);
                }
            }
        }

        // 3. DIコンテナ登録呼び出し
        if (options.ExcludeDiRegistrations)
        {
            foreach (var exprStmt in root.DescendantNodes().OfType<ExpressionStatementSyntax>())
            {
                AnalyzeDiRegistrationStatement(exprStmt, projection);
            }
        }

        return new DiDetectionResult(diFieldTokenSpans, constructorAnalyses);
    }

    internal static bool IsLikelyDiType(TypeSyntax? typeSyntax, IReadOnlyList<string> suffixes)
    {
        if (typeSyntax is null)
        {
            return false;
        }

        // M-2: NullableTypeSyntax (?) や名前空間修飾を構造的に剥がす
        while (true)
        {
            if (typeSyntax is NullableTypeSyntax nullable)
            {
                typeSyntax = nullable.ElementType;
            }
            else if (typeSyntax is QualifiedNameSyntax qualified)
            {
                typeSyntax = qualified.Right;
            }
            else if (typeSyntax is AliasQualifiedNameSyntax aliasQualified)
            {
                typeSyntax = aliasQualified.Name;
            }
            else
            {
                break;
            }
        }

        if (typeSyntax is not SimpleNameSyntax simpleName)
        {
            return false;
        }

        var name = simpleName.Identifier.Text;

        // 既知のDI型（IOptions<T> 等は T がPOCOでもDI型）
        if (ExactDiTypeNames.Contains(name))
        {
            return true;
        }

        // コレクション系・ジェネリックラッパーは内部の型引数 T が DI 型の場合のみ DI とみなす
        if (simpleName is GenericNameSyntax generic && GenericWrapperNeedsInnerCheck.Contains(name))
        {
            foreach (var arg in generic.TypeArgumentList.Arguments)
            {
                if (IsLikelyDiType(arg, suffixes))
                {
                    return true;
                }
            }
            return false;
        }

        // 非DIのBCLインターフェース・具象型を除外（IPAddress, IReadOnlyList 等）
        if (NonDiBclTypeNames.Contains(name))
        {
            return false;
        }

        // I + 大文字始まりのインターフェース命名規則
        if (name.Length >= 2 && name[0] == 'I' && char.IsUpper(name[1]))
        {
            return true;
        }

        // 設定可能なDIサフィックス一致
        foreach (var suffix in suffixes)
        {
            if (!string.IsNullOrWhiteSpace(suffix) &&
                name.EndsWith(suffix.Trim(), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AnalyzeConstructorInjection(
        ConstructorDeclarationSyntax ctor,
        Dictionary<string, FieldDeclarationSyntax> readonlyFields,
        LineTokenProjection projection,
        AnalysisOptions options,
        HashSet<TextSpan> diFieldTokenSpans,
        List<ConstructorDiAnalysis> constructorAnalyses)
    {
        var identifierSpan = ctor.Identifier.Span;
        TextSpan? bodyAnchorSpan = ctor.Body is not null && ctor.Body.OpenBraceToken.Span.Length > 0
            ? ctor.Body.OpenBraceToken.Span
            : ctor.ExpressionBody is not null && ctor.ExpressionBody.ArrowToken.Span.Length > 0
                ? ctor.ExpressionBody.ArrowToken.Span
                : null;

        void RecordAnalysis(
            bool isDisqualified,
            bool isPureDiInPass,
            HashSet<string>? recordedAllParamNames = null,
            HashSet<string>? recordedWiredParamNames = null)
        {
            if (identifierSpan.Length == 0)
            {
                return;
            }

            var allTokenSpans = new HashSet<TextSpan>();
            if (!isDisqualified)
            {
                RecordNodeTokenSpansExcludingAttributes(ctor, allTokenSpans);
            }

            var structuralSpans = new HashSet<TextSpan>();
            if (isPureDiInPass)
            {
                RecordConstructorStructuralTokenSpans(ctor, structuralSpans);
            }

            constructorAnalyses.Add(new ConstructorDiAnalysis(
                identifierSpan,
                bodyAnchorSpan,
                isDisqualified,
                isPureDiInPass,
                recordedAllParamNames ?? new HashSet<string>(StringComparer.Ordinal),
                recordedWiredParamNames ?? new HashSet<string>(StringComparer.Ordinal),
                allTokenSpans,
                structuralSpans));
        }

        var parameters = ctor.ParameterList.Parameters;
        if (parameters.Count == 0)
        {
            var hasNonDiContent = ctor.Initializer is not null
                || (ctor.Body is not null && ctor.Body.Statements.Count > 0)
                || ctor.ExpressionBody is not null;
            RecordAnalysis(isDisqualified: hasNonDiContent, isPureDiInPass: false);
            return;
        }

        var allParamNames = new HashSet<string>(StringComparer.Ordinal);
        var eligibleParams = new Dictionary<string, ParameterSyntax>(StringComparer.Ordinal);
        foreach (var param in parameters)
        {
            allParamNames.Add(param.Identifier.Text);
            if (!options.DiOnlyLikelyServiceTypes || IsLikelyDiType(param.Type, options.DiTypeSuffixes))
            {
                eligibleParams[param.Identifier.Text] = param;
            }
        }

        var hasIneligibleParam = eligibleParams.Count < parameters.Count;
        if (eligibleParams.Count == 0)
        {
            RecordAnalysis(isDisqualified: true, isPureDiInPass: false, allParamNames);
            return;
        }

        var wiredParamNames = new HashSet<string>(StringComparer.Ordinal);
        var wiredFieldDecls = new HashSet<FieldDeclarationSyntax>();
        var diStatements = new List<SyntaxNode>();
        var hasNonDiBodyStatements = false;
        var hasGenuineNonDiBodyStatements = false;

        // 1) : base(...) / : this(...) 転送の検査 (M-2)
        var initializerIsDiWiring = false;
        if (ctor.Initializer is not null && ctor.Initializer.ArgumentList.Arguments.Count > 0)
        {
            var initParams = new List<string>();
            var allArgsAreEligibleParams = true;
            foreach (var arg in ctor.Initializer.ArgumentList.Arguments)
            {
                if (arg.Expression is IdentifierNameSyntax id && eligibleParams.ContainsKey(id.Identifier.Text))
                {
                    initParams.Add(id.Identifier.Text);
                }
                else
                {
                    allArgsAreEligibleParams = false;
                    break;
                }
            }

            if (allArgsAreEligibleParams && initParams.Count > 0)
            {
                initializerIsDiWiring = true;
                foreach (var pName in initParams)
                {
                    wiredParamNames.Add(pName);
                }
            }
        }

        var hasNonDiInitializer = ctor.Initializer is not null && !initializerIsDiWiring;

        // 2) コンストラクタ本体（ブロックまたは式本体）の検査
        if (ctor.Body is not null)
        {
            // 先にフィールド代入文を収集（ThrowIfNull の対象パラメータが実際にDI配線されているか検証するため）
            var pendingThrowIfNull = new List<(StatementSyntax Stmt, string ParamName)>();
            foreach (var stmt in ctor.Body.Statements)
            {
                if (TryMatchFieldAssignment(stmt, eligibleParams, readonlyFields, out var paramName, out var fieldDecl))
                {
                    wiredParamNames.Add(paramName);
                    wiredFieldDecls.Add(fieldDecl);
                    diStatements.Add(stmt);
                }
                else if (TryMatchThrowIfNull(stmt, eligibleParams, out var guardedParam))
                {
                    pendingThrowIfNull.Add((stmt, guardedParam));
                }
                else
                {
                    hasNonDiBodyStatements = true;
                    hasGenuineNonDiBodyStatements = true;
                }
            }

            foreach (var (stmt, guardedParam) in pendingThrowIfNull)
            {
                if (wiredParamNames.Contains(guardedParam))
                {
                    diStatements.Add(stmt);
                }
                else
                {
                    hasNonDiBodyStatements = true;
                }
            }
        }
        else if (ctor.ExpressionBody is not null)
        {
            if (TryMatchFieldAssignmentExpression(ctor.ExpressionBody.Expression, eligibleParams, readonlyFields, out var paramName, out var fieldDecl))
            {
                wiredParamNames.Add(paramName);
                wiredFieldDecls.Add(fieldDecl);
                diStatements.Add(ctor.ExpressionBody);
            }
            else
            {
                hasNonDiBodyStatements = true;
                hasGenuineNonDiBodyStatements = true;
            }
        }

        var isDisqualified = hasIneligibleParam || hasNonDiInitializer || hasGenuineNonDiBodyStatements;
        var isPureDiInPass = wiredParamNames.Count > 0 &&
            wiredParamNames.Count == parameters.Count &&
            !hasNonDiBodyStatements &&
            !hasNonDiInitializer;

        RecordAnalysis(isDisqualified, isPureDiInPass, allParamNames, wiredParamNames);

        if (wiredParamNames.Count == 0)
        {
            return;
        }

        // 3) 対応する readonly フィールド宣言をマーク
        foreach (var fieldDecl in wiredFieldDecls)
        {
            projection.MarkNodeExcludingAttributes(fieldDecl, LineRuleFlags.DiBoilerplate);
            RecordNodeTokenSpansExcludingAttributes(fieldDecl, diFieldTokenSpans);
        }

        // 4) 全パラメータがDI配線済み かつ 非DIロジック文なし → コンストラクタ全体を除外（閉じ ')' 含む）
        if (isPureDiInPass)
        {
            projection.MarkNodeExcludingAttributes(ctor, LineRuleFlags.DiBoilerplate);
            return;
        }

        // 混在コンストラクタ：DIパラメータ・DI配線文・DI転送initializerのみをマークし、ヘッダとロジック文を保護
        foreach (var pName in wiredParamNames)
        {
            if (eligibleParams.TryGetValue(pName, out var paramSyntax))
            {
                projection.MarkNodeExcludingAttributes(paramSyntax, LineRuleFlags.DiBoilerplate);
            }
        }

        if (initializerIsDiWiring && ctor.Initializer is not null)
        {
            projection.MarkNodeExcludingAttributes(ctor.Initializer, LineRuleFlags.DiBoilerplate);
        }

        foreach (var stmt in diStatements)
        {
            projection.MarkNodeExcludingAttributes(stmt, LineRuleFlags.DiBoilerplate);
        }
    }

    private static void AnalyzePrimaryConstructorInjection(
        TypeDeclarationSyntax typeDecl,
        Dictionary<string, FieldDeclarationSyntax> readonlyFields,
        LineTokenProjection projection,
        AnalysisOptions options,
        HashSet<TextSpan> diFieldTokenSpans)
    {
        var paramList = typeDecl.ParameterList!;
        var diParamNames = new HashSet<string>(StringComparer.Ordinal);
        var diParams = new List<ParameterSyntax>();

        foreach (var param in paramList.Parameters)
        {
            if (!options.DiOnlyLikelyServiceTypes || IsLikelyDiType(param.Type, options.DiTypeSuffixes))
            {
                diParamNames.Add(param.Identifier.Text);
                diParams.Add(param);
            }
        }

        if (diParams.Count == 0)
        {
            return;
        }

        foreach (var param in diParams)
        {
            projection.MarkNodeExcludingAttributes(param, LineRuleFlags.DiBoilerplate);
        }

        // 全パラメータがDI対象なら ParameterList の '(', ',', ')' もマーク（属性は除外しない）
        if (diParams.Count == paramList.Parameters.Count)
        {
            projection.MarkNodeExcludingAttributes(paramList, LineRuleFlags.DiBoilerplate);
        }

        // プライマリコンストラクタ引数を初期値とする readonly フィールドも除外
        foreach (var fieldDecl in readonlyFields.Values.Distinct())
        {
            var allVarsWireDi = fieldDecl.Declaration.Variables.Count > 0 &&
                fieldDecl.Declaration.Variables.All(v =>
                    v.Initializer?.Value is not null &&
                    TryExtractParamOrCoalesceThrow(v.Initializer.Value, diParamNames, out _));

            if (allVarsWireDi)
            {
                projection.MarkNodeExcludingAttributes(fieldDecl, LineRuleFlags.DiBoilerplate);
                RecordNodeTokenSpansExcludingAttributes(fieldDecl, diFieldTokenSpans);
            }
        }

        // : BaseService(logger, repo) の PrimaryConstructorBaseTypeSyntax 転送を除外 (M-2)
        if (typeDecl.BaseList is not null)
        {
            var markedBaseCount = 0;
            foreach (var baseType in typeDecl.BaseList.Types.OfType<PrimaryConstructorBaseTypeSyntax>())
            {
                if (baseType.ArgumentList.Arguments.Count > 0 &&
                    baseType.ArgumentList.Arguments.All(a =>
                        a.Expression is IdentifierNameSyntax id && diParamNames.Contains(id.Identifier.Text)))
                {
                    projection.MarkNodeExcludingAttributes(baseType, LineRuleFlags.DiBoilerplate);
                    markedBaseCount++;
                }
            }

            if (markedBaseCount > 0 && markedBaseCount == typeDecl.BaseList.Types.Count)
            {
                projection.MarkToken(typeDecl.BaseList.ColonToken, LineRuleFlags.DiBoilerplate);
            }
        }
    }

    private static void AnalyzeDiRegistrationStatement(ExpressionStatementSyntax exprStmt, LineTokenProjection projection)
    {
        if (exprStmt.Expression is not InvocationExpressionSyntax topInvocation)
        {
            return;
        }

        string? rootMethodName = null;
        ExpressionSyntax cur = topInvocation;

        while (cur is InvocationExpressionSyntax inv && inv.Expression is MemberAccessExpressionSyntax ma)
        {
            var methodName = ma.Name.Identifier.Text;
            // BuildServiceProvider() は登録フェーズからサービス解決・実処理フェーズへ遷移するため除外しない
            if (string.Equals(methodName, "BuildServiceProvider", StringComparison.Ordinal))
            {
                return;
            }
            rootMethodName = methodName;
            cur = ma.Expression;
        }

        // チェーン起点（レシーバ直後のメソッド呼び出し）が既知のDI登録メソッドであれば、
        // 後続のビルダー設定チェーン呼び出しもDI登録として扱う
        if (rootMethodName is null ||
            !DiRegistrationMethodNames.Contains(rootMethodName) ||
            !IsServiceCollectionReceiver(cur))
        {
            return;
        }

        // M-2: ブロックラムダ / 匿名メソッド { ... } 内部のステートメントは保護し、外側呼び出し＋単一式ラムダのみDI登録として除外
        var protectedTokens = new HashSet<TextSpan>();
        foreach (var anonFunc in topInvocation.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (anonFunc.Block is not null)
            {
                foreach (var stmt in anonFunc.Block.Statements)
                {
                    foreach (var token in stmt.DescendantTokens(descendIntoTrivia: false))
                    {
                        protectedTokens.Add(token.Span);
                    }
                }
            }
        }

        foreach (var token in exprStmt.DescendantTokens(
            descendIntoChildren: static child => child is not AttributeListSyntax,
            descendIntoTrivia: false))
        {
            if (token.Span.Length > 0 && !protectedTokens.Contains(token.Span))
            {
                projection.MarkToken(token, LineRuleFlags.DiBoilerplate);
            }
        }
    }

    private static bool IsServiceCollectionReceiver(ExpressionSyntax expr) => expr switch
    {
        IdentifierNameSyntax id =>
            id.Identifier.Text.Equals("services", StringComparison.OrdinalIgnoreCase) ||
            id.Identifier.Text.Equals("serviceCollection", StringComparison.OrdinalIgnoreCase) ||
            id.Identifier.Text.Equals("container", StringComparison.OrdinalIgnoreCase),
        MemberAccessExpressionSyntax ma =>
            ma.Name.Identifier.Text.Equals("Services", StringComparison.OrdinalIgnoreCase) ||
            ma.Name.Identifier.Text.Equals("ServiceCollection", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static Dictionary<string, FieldDeclarationSyntax> CollectReadonlyFields(TypeDeclarationSyntax typeDecl)
    {
        var map = new Dictionary<string, FieldDeclarationSyntax>(StringComparer.Ordinal);
        foreach (var field in typeDecl.Members.OfType<FieldDeclarationSyntax>())
        {
            if (!field.Modifiers.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword)))
            {
                continue;
            }

            foreach (var variable in field.Declaration.Variables)
            {
                map[variable.Identifier.Text] = field;
            }
        }
        return map;
    }

    private static bool TryMatchFieldAssignment(
        StatementSyntax stmt,
        Dictionary<string, ParameterSyntax> eligibleParams,
        Dictionary<string, FieldDeclarationSyntax> readonlyFields,
        out string paramName,
        out FieldDeclarationSyntax fieldDecl)
    {
        paramName = string.Empty;
        fieldDecl = null!;

        if (stmt is ExpressionStatementSyntax exprStmt)
        {
            return TryMatchFieldAssignmentExpression(exprStmt.Expression, eligibleParams, readonlyFields, out paramName, out fieldDecl);
        }

        return false;
    }

    private static bool TryMatchFieldAssignmentExpression(
        ExpressionSyntax expr,
        Dictionary<string, ParameterSyntax> eligibleParams,
        Dictionary<string, FieldDeclarationSyntax> readonlyFields,
        out string paramName,
        out FieldDeclarationSyntax fieldDecl)
    {
        paramName = string.Empty;
        fieldDecl = null!;

        if (expr is not AssignmentExpressionSyntax assign || !assign.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            return false;
        }

        string? fieldName = assign.Left switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax fid } => fid.Identifier.Text,
            _ => null
        };

        if (fieldName is null || !readonlyFields.TryGetValue(fieldName, out fieldDecl!))
        {
            return false;
        }

        return TryExtractParamOrCoalesceThrow(assign.Right, eligibleParams.Keys, out paramName);
    }

    private static bool TryExtractParamOrCoalesceThrow(
        ExpressionSyntax expr,
        IEnumerable<string> validParamNames,
        out string paramName)
    {
        paramName = string.Empty;
        var validSet = validParamNames as IReadOnlySet<string> ?? new HashSet<string>(validParamNames, StringComparer.Ordinal);

        if (expr is IdentifierNameSyntax id && validSet.Contains(id.Identifier.Text))
        {
            paramName = id.Identifier.Text;
            return true;
        }

        // param ?? throw new ArgumentNullException(...)
        if (expr is BinaryExpressionSyntax bin &&
            bin.IsKind(SyntaxKind.CoalesceExpression) &&
            bin.Left is IdentifierNameSyntax leftId &&
            validSet.Contains(leftId.Identifier.Text) &&
            bin.Right is ThrowExpressionSyntax)
        {
            paramName = leftId.Identifier.Text;
            return true;
        }

        return false;
    }

    private static bool TryMatchThrowIfNull(
        StatementSyntax stmt,
        Dictionary<string, ParameterSyntax> eligibleParams,
        out string guardedParam)
    {
        guardedParam = string.Empty;
        if (stmt is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax inv })
        {
            return false;
        }

        if (inv.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "ThrowIfNull" } &&
            inv.ArgumentList.Arguments.Count >= 1 &&
            inv.ArgumentList.Arguments[0].Expression is IdentifierNameSyntax argId &&
            eligibleParams.ContainsKey(argId.Identifier.Text))
        {
            guardedParam = argId.Identifier.Text;
            return true;
        }

        return false;
    }

    private static void RecordNodeTokenSpansExcludingAttributes(SyntaxNode node, HashSet<TextSpan> target)
    {
        if (node is AttributeListSyntax) return;
        foreach (var token in node.DescendantTokens(
            descendIntoChildren: static child => child is not AttributeListSyntax,
            descendIntoTrivia: false))
        {
            if (token.Span.Length > 0)
            {
                target.Add(token.Span);
            }
        }
    }

    private static void RecordConstructorStructuralTokenSpans(ConstructorDeclarationSyntax ctor, HashSet<TextSpan> target)
    {
        static void AddToken(SyntaxToken token, HashSet<TextSpan> set)
        {
            if (token.Span.Length > 0)
            {
                set.Add(token.Span);
            }
        }

        foreach (var mod in ctor.Modifiers)
        {
            AddToken(mod, target);
        }

        AddToken(ctor.Identifier, target);
        AddToken(ctor.ParameterList.OpenParenToken, target);
        AddToken(ctor.ParameterList.CloseParenToken, target);
        foreach (var sep in ctor.ParameterList.Parameters.GetSeparators())
        {
            AddToken(sep, target);
        }

        if (ctor.Body is not null)
        {
            AddToken(ctor.Body.OpenBraceToken, target);
            AddToken(ctor.Body.CloseBraceToken, target);
        }

        if (ctor.ExpressionBody is not null)
        {
            AddToken(ctor.ExpressionBody.ArrowToken, target);
        }

        AddToken(ctor.SemicolonToken, target);
    }
}
