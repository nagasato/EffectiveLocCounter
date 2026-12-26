using EffectiveLocCounter.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

/// <summary>
/// using / namespace / 属性 / interface / enum / record / 自動実装プロパティ / 定数・単純フィールド の除外ルール判定。
/// </summary>
internal static class DeclarationRuleDetector
{
    public static void Apply(SyntaxNode root, LineTokenProjection projection, AnalysisOptions options)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case UsingDirectiveSyntax usingDirective when options.ExcludeUsingDirectives:
                    projection.MarkNode(usingDirective, LineRuleFlags.UsingDirective);
                    break;

                case BaseNamespaceDeclarationSyntax nsDecl when options.ExcludeNamespaceDeclarations:
                    MarkNamespaceHeader(nsDecl, projection);
                    break;

                case AttributeListSyntax attrList when options.ExcludeAttributes:
                    projection.MarkNode(attrList, LineRuleFlags.Attribute);
                    break;

                case InterfaceDeclarationSyntax ifaceDecl when options.ExcludeInterfaces:
                    MarkInterfaceDeclaration(ifaceDecl, projection);
                    break;

                case EnumDeclarationSyntax enumDecl when options.ExcludeEnums:
                    projection.MarkNodeExcludingAttributes(enumDecl, LineRuleFlags.EnumDeclaration);
                    break;

                case RecordDeclarationSyntax recordDecl when options.ExcludeSimpleRecords:
                    if (IsSimpleRecord(recordDecl))
                    {
                        MarkSimpleRecordDeclaration(recordDecl, projection);
                    }
                    break;

                case PropertyDeclarationSyntax propDecl when options.ExcludeAutoProperties:
                    if (IsPureAutoProperty(propDecl))
                    {
                        projection.MarkNodeExcludingAttributes(propDecl, LineRuleFlags.AutoProperty);
                    }
                    break;

                case FieldDeclarationSyntax fieldDecl when options.ExcludeFieldsAndConstants:
                    if (IsSimpleFieldOrConstant(fieldDecl))
                    {
                        projection.MarkNodeExcludingAttributes(fieldDecl, LineRuleFlags.FieldOrConstant);
                    }
                    break;
            }
        }
    }

    private static void MarkNamespaceHeader(BaseNamespaceDeclarationSyntax nsDecl, LineTokenProjection projection)
    {
        projection.MarkToken(nsDecl.NamespaceKeyword, LineRuleFlags.NamespaceDeclaration);
        projection.MarkNode(nsDecl.Name, LineRuleFlags.NamespaceDeclaration);

        if (nsDecl is FileScopedNamespaceDeclarationSyntax fileScoped)
        {
            projection.MarkToken(fileScoped.SemicolonToken, LineRuleFlags.NamespaceDeclaration);
        }
    }

    private static void MarkInterfaceDeclaration(InterfaceDeclarationSyntax ifaceDecl, LineTokenProjection projection)
    {
        // ヘッダ部分と外側波括弧をマーク
        foreach (var mod in ifaceDecl.Modifiers)
        {
            projection.MarkToken(mod, LineRuleFlags.InterfaceDeclaration);
        }
        projection.MarkToken(ifaceDecl.Keyword, LineRuleFlags.InterfaceDeclaration);
        projection.MarkToken(ifaceDecl.Identifier, LineRuleFlags.InterfaceDeclaration);
        projection.MarkNodeExcludingAttributes(ifaceDecl.TypeParameterList, LineRuleFlags.InterfaceDeclaration);
        projection.MarkNodeExcludingAttributes(ifaceDecl.BaseList, LineRuleFlags.InterfaceDeclaration);
        foreach (var constraint in ifaceDecl.ConstraintClauses)
        {
            projection.MarkNodeExcludingAttributes(constraint, LineRuleFlags.InterfaceDeclaration);
        }
        projection.MarkToken(ifaceDecl.OpenBraceToken, LineRuleFlags.InterfaceDeclaration);
        projection.MarkToken(ifaceDecl.CloseBraceToken, LineRuleFlags.InterfaceDeclaration);
        projection.MarkToken(ifaceDecl.SemicolonToken, LineRuleFlags.InterfaceDeclaration);

        // 本体を持たないシグネチャメンバーのみマーク（C# 8+ デフォルトインターフェース実装はロジック保護）
        foreach (var member in ifaceDecl.Members)
        {
            if (IsBodylessInterfaceMember(member))
            {
                projection.MarkNodeExcludingAttributes(member, LineRuleFlags.InterfaceDeclaration);
            }
        }
    }

    private static void MarkSimpleRecordDeclaration(RecordDeclarationSyntax recordDecl, LineTokenProjection projection)
    {
        // ヘッダ・プライマリコンストラクタ引数・継承リスト・型制約・外側波括弧/セミコロンのみマーク。
        // 本体内の自動プロパティ・単純フィールドは ExcludeAutoProperties / ExcludeFieldsAndConstants に委ねる。
        foreach (var mod in recordDecl.Modifiers)
        {
            projection.MarkToken(mod, LineRuleFlags.RecordDeclaration);
        }
        projection.MarkToken(recordDecl.Keyword, LineRuleFlags.RecordDeclaration);
        projection.MarkToken(recordDecl.ClassOrStructKeyword, LineRuleFlags.RecordDeclaration);
        projection.MarkToken(recordDecl.Identifier, LineRuleFlags.RecordDeclaration);
        projection.MarkNodeExcludingAttributes(recordDecl.TypeParameterList, LineRuleFlags.RecordDeclaration);
        projection.MarkNodeExcludingAttributes(recordDecl.ParameterList, LineRuleFlags.RecordDeclaration);
        projection.MarkNodeExcludingAttributes(recordDecl.BaseList, LineRuleFlags.RecordDeclaration);
        foreach (var constraint in recordDecl.ConstraintClauses)
        {
            projection.MarkNodeExcludingAttributes(constraint, LineRuleFlags.RecordDeclaration);
        }
        projection.MarkToken(recordDecl.OpenBraceToken, LineRuleFlags.RecordDeclaration);
        projection.MarkToken(recordDecl.CloseBraceToken, LineRuleFlags.RecordDeclaration);
        projection.MarkToken(recordDecl.SemicolonToken, LineRuleFlags.RecordDeclaration);
    }

    private static bool IsBodylessInterfaceMember(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax m => m.Body is null && m.ExpressionBody is null,
        PropertyDeclarationSyntax p => p.ExpressionBody is null
            && p.AccessorList is not null
            && p.AccessorList.Accessors.All(a => a.Body is null && a.ExpressionBody is null),
        IndexerDeclarationSyntax ix => ix.ExpressionBody is null
            && ix.AccessorList is not null
            && ix.AccessorList.Accessors.All(a => a.Body is null && a.ExpressionBody is null),
        EventFieldDeclarationSyntax => true,
        EventDeclarationSyntax ev => ev.AccessorList is not null
            && ev.AccessorList.Accessors.All(a => a.Body is null && a.ExpressionBody is null),
        _ => false
    };

    private static bool IsSimpleRecord(RecordDeclarationSyntax recordDecl)
    {
        if (recordDecl.ParameterList is null)
        {
            return false;
        }

        // メンバーなし（public record UserDto(int Id, string Name); または空の { }）
        if (recordDecl.Members.Count == 0)
        {
            return true;
        }

        // メンバーがある場合でもすべて純粋な自動プロパティ・単純フィールドのみであればDTO的recordとみなす
        foreach (var member in recordDecl.Members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax p when IsPureAutoProperty(p):
                case FieldDeclarationSyntax f when IsSimpleFieldOrConstant(f):
                    continue;
                default:
                    return false;
            }
        }

        return true;
    }

    internal static bool IsPureAutoProperty(PropertyDeclarationSyntax propDecl)
    {
        if (propDecl.ExpressionBody is not null || propDecl.AccessorList is null)
        {
            return false;
        }

        // C# 14 の field キーワード利用アクセサは Body または ExpressionBody を持つため自動的にここで保護される
        foreach (var accessor in propDecl.AccessorList.Accessors)
        {
            if (accessor.Body is not null || accessor.ExpressionBody is not null)
            {
                return false;
            }
        }

        // 初期化子がある場合は単純初期値のみ自動プロパティ扱い（ラムダや複雑な生成式はロジック保護）
        return IsSimpleInitializer(propDecl.Initializer?.Value);
    }

    internal static bool IsSimpleFieldOrConstant(FieldDeclarationSyntax fieldDecl)
    {
        foreach (var variable in fieldDecl.Declaration.Variables)
        {
            if (!IsSimpleInitializer(variable.Initializer?.Value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// ラムダ式・匿名メソッド・メソッド呼び出しチェーン・複数行SQLリテラル等を含まない「単純初期値」かを判定する。
    /// </summary>
    internal static bool IsSimpleInitializer(ExpressionSyntax? expr)
    {
        if (expr is null)
        {
            return true;
        }

        switch (expr)
        {
            case LiteralExpressionSyntax lit:
                // 複数行リテラル（特にSQL文字列定数など）は単純定数として消さず、SQL圧縮やロジック側で評価する
                var span = lit.GetLocation().GetLineSpan();
                return span.StartLinePosition.Line == span.EndLinePosition.Line;

            case DefaultExpressionSyntax:
            case TypeOfExpressionSyntax:
            case SizeOfExpressionSyntax:
            case IdentifierNameSyntax:
            case PredefinedTypeSyntax:
                return true;

            case PrefixUnaryExpressionSyntax unary:
                return IsSimpleInitializer(unary.Operand);

            case ParenthesizedExpressionSyntax paren:
                return IsSimpleInitializer(paren.Expression);

            case CastExpressionSyntax cast:
                return IsSimpleInitializer(cast.Expression);

            case MemberAccessExpressionSyntax memberAccess:
                return IsSimpleInitializer(memberAccess.Expression);

            case InvocationExpressionSyntax inv:
                // nameof(...) および Array.Empty<T>() のみ単純初期値とみなす
                if (inv.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" })
                {
                    return true;
                }
                if (inv.Expression is MemberAccessExpressionSyntax
                    {
                        Expression: IdentifierNameSyntax { Identifier.Text: "Array" },
                        Name: GenericNameSyntax { Identifier.Text: "Empty" }
                    } && inv.ArgumentList.Arguments.Count == 0)
                {
                    return true;
                }
                return false;

            case ObjectCreationExpressionSyntax objCreate:
                return objCreate.Initializer is null
                    && (objCreate.ArgumentList is null || objCreate.ArgumentList.Arguments.All(a => IsSimpleInitializer(a.Expression)));

            case ImplicitObjectCreationExpressionSyntax implicitCreate:
                return implicitCreate.Initializer is null
                    && implicitCreate.ArgumentList.Arguments.All(a => IsSimpleInitializer(a.Expression));

            case CollectionExpressionSyntax collection:
                return collection.Elements.All(e => e is ExpressionElementSyntax ee && IsSimpleInitializer(ee.Expression));

            case ArrayCreationExpressionSyntax arrayCreate:
                return arrayCreate.Initializer is null
                    || arrayCreate.Initializer.Expressions.All(IsSimpleInitializer);

            case ImplicitArrayCreationExpressionSyntax implicitArray:
                return implicitArray.Initializer.Expressions.All(IsSimpleInitializer);

            default:
                // ラムダ、匿名メソッド、三項演算子、二項演算、LINQ、補間文字列等はロジックとして保護
                return false;
        }
    }
}
