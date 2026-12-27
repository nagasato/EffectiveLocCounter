using EffectiveLocCounter.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

internal sealed class TokenSlice
{
    public required SyntaxToken Token { get; init; }
    public required bool IsSymbol { get; init; }
    public LineRuleFlags ExcludedFlags { get; set; }
}

internal sealed class LineSlot
{
    public List<TokenSlice> Tokens { get; } = [];
    public bool HasCommentTrivia { get; set; }
    public bool HasDirectiveTrivia { get; set; }
    public bool HasDisabledTextTrivia { get; set; }
    public bool IsWhitespaceOnly { get; set; }
    public LineRuleFlags DirectLineFlags { get; set; }
}

/// <summary>
/// 第1層：トークン行射影モデル。
/// 複数行に跨がる SyntaxToken / SyntaxTrivia をすべての該当物理行へ射影し、
/// トークン単位・行スライス単位で除外フラグを管理する。
/// </summary>
internal sealed class LineTokenProjection
{
    private readonly SourceText _sourceText;
    private readonly LineSlot[] _slots;
    private readonly Dictionary<TextSpan, List<(int LineIndex, TokenSlice Slice)>> _tokenIndex = [];

    public int LineCount => _slots.Length;

    private LineTokenProjection(SourceText sourceText, int lineCount)
    {
        _sourceText = sourceText;
        _slots = new LineSlot[lineCount];
        for (var i = 0; i < lineCount; i++)
        {
            _slots[i] = new LineSlot();
        }
    }

    public LineSlot this[int lineIndex] => _slots[lineIndex];

    public static LineTokenProjection Build(
        SourceText sourceText,
        NormalizedSourceLine[] normalizedLines,
        SyntaxNode root)
    {
        var projection = new LineTokenProjection(sourceText, normalizedLines.Length);
        if (normalizedLines.Length == 0)
        {
            return projection;
        }

        for (var i = 0; i < normalizedLines.Length; i++)
        {
            projection._slots[i].IsWhitespaceOnly = string.IsNullOrWhiteSpace(normalizedLines[i].Text);
        }

        // 1. 全非EOFトークンを跨がるすべての物理行に射影
        foreach (var token in root.DescendantTokens(descendIntoTrivia: false))
        {
            if (token.IsKind(SyntaxKind.EndOfFileToken) || token.Span.Length == 0)
            {
                continue;
            }

            var startLine = ClampLine(sourceText.Lines.GetLineFromPosition(token.SpanStart).LineNumber, normalizedLines.Length);
            var endLine = ClampLine(sourceText.Lines.GetLineFromPosition(token.Span.End - 1).LineNumber, normalizedLines.Length);
            var isSymbol = IsPureSymbolToken(token.Kind());

            if (!projection._tokenIndex.TryGetValue(token.Span, out var sliceList))
            {
                sliceList = new List<(int, TokenSlice)>(endLine - startLine + 1);
                projection._tokenIndex[token.Span] = sliceList;
            }

            for (var line = startLine; line <= endLine; line++)
            {
                var slice = new TokenSlice
                {
                    Token = token,
                    IsSymbol = isSymbol
                };
                projection._slots[line].Tokens.Add(slice);
                sliceList.Add((line, slice));
            }
        }

        // 2. 全トリビア（コメント・プリプロセッサディレクティブ・非アクティブブランチ）を行へ射影
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: false))
        {
            if (trivia.Span.Length == 0)
            {
                continue;
            }

            var kind = trivia.Kind();
            if (IsCommentTrivia(kind))
            {
                var startLine = ClampLine(sourceText.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber, normalizedLines.Length);
                var endLine = ClampLine(sourceText.Lines.GetLineFromPosition(trivia.Span.End - 1).LineNumber, normalizedLines.Length);
                for (var line = startLine; line <= endLine; line++)
                {
                    projection._slots[line].HasCommentTrivia = true;
                }
            }
            else if (trivia.IsDirective)
            {
                var startLine = ClampLine(sourceText.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber, normalizedLines.Length);
                var endLine = ClampLine(sourceText.Lines.GetLineFromPosition(trivia.Span.End - 1).LineNumber, normalizedLines.Length);
                for (var line = startLine; line <= endLine; line++)
                {
                    projection._slots[line].HasDirectiveTrivia = true;
                }
            }
            else if (kind == SyntaxKind.DisabledTextTrivia)
            {
                var startLine = ClampLine(sourceText.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber, normalizedLines.Length);
                var endLine = ClampLine(sourceText.Lines.GetLineFromPosition(trivia.Span.End - 1).LineNumber, normalizedLines.Length);
                for (var line = startLine; line <= endLine; line++)
                {
                    projection._slots[line].HasDisabledTextTrivia = true;
                }
            }
        }

        return projection;
    }

    public void MarkToken(SyntaxToken token, LineRuleFlags flag)
    {
        if (token.Span.Length == 0) return;
        if (_tokenIndex.TryGetValue(token.Span, out var slices))
        {
            foreach (var (_, slice) in slices)
            {
                slice.ExcludedFlags |= flag;
            }
        }
    }

    /// <summary>
    /// 指定 TextSpan に一致するトークンをマークするが、対象射影側で AttributeListSyntax 配下に属するトークンはスキップする。
    /// </summary>
    public bool MarkSpanExcludingAttributes(TextSpan span, LineRuleFlags flag, HashSet<int> affectedLines)
    {
        if (span.Length == 0) return false;
        if (_tokenIndex.TryGetValue(span, out var slices))
        {
            var marked = false;
            foreach (var (lineIndex, slice) in slices)
            {
                if (IsInsideAttributeList(slice.Token))
                {
                    continue;
                }

                slice.ExcludedFlags |= flag;
                affectedLines.Add(lineIndex);
                marked = true;
            }
            return marked;
        }
        return false;
    }

    /// <summary>
    /// 指定 TextSpan に一致するトークンから指定フラグを解除する。
    /// </summary>
    public bool UnmarkSpan(TextSpan span, LineRuleFlags flag, HashSet<int> affectedLines)
    {
        if (span.Length == 0) return false;
        if (_tokenIndex.TryGetValue(span, out var slices))
        {
            var unmarked = false;
            foreach (var (lineIndex, slice) in slices)
            {
                if ((slice.ExcludedFlags & flag) != 0)
                {
                    slice.ExcludedFlags &= ~flag;
                    affectedLines.Add(lineIndex);
                    unmarked = true;
                }
            }
            return unmarked;
        }
        return false;
    }

    private static bool IsInsideAttributeList(SyntaxToken token)
    {
        for (var node = token.Parent; node is not null; node = node.Parent)
        {
            if (node is AttributeListSyntax)
            {
                return true;
            }
        }
        return false;
    }

    public void MarkTokenOnLine(SyntaxToken token, int lineIndex, LineRuleFlags flag)
    {
        if (token.Span.Length == 0) return;
        if (_tokenIndex.TryGetValue(token.Span, out var slices))
        {
            foreach (var (idx, slice) in slices)
            {
                if (idx == lineIndex)
                {
                    slice.ExcludedFlags |= flag;
                }
            }
        }
    }

    public void MarkNode(SyntaxNode? node, LineRuleFlags flag)
    {
        if (node is null) return;
        foreach (var token in node.DescendantTokens(descendIntoTrivia: false))
        {
            MarkToken(token, flag);
        }
    }

    /// <summary>
    /// 指定ノード配下のトークンをマークするが、AttributeListSyntax 配下（属性トークン）はスキップする。
    /// 属性トークンの除外可否は options.ExcludeAttributes のみで独立制御する。
    /// </summary>
    public void MarkNodeExcludingAttributes(SyntaxNode? node, LineRuleFlags flag)
    {
        if (node is null or AttributeListSyntax) return;
        foreach (var token in node.DescendantTokens(
            descendIntoChildren: static child => child is not AttributeListSyntax,
            descendIntoTrivia: false))
        {
            MarkToken(token, flag);
        }
    }

    public int GetStartLineIndex(SyntaxNode node)
        => ClampLine(_sourceText.Lines.GetLineFromPosition(node.SpanStart).LineNumber, _slots.Length);

    public int GetEndLineIndex(SyntaxNode node)
    {
        if (node.Span.Length == 0) return GetStartLineIndex(node);
        return ClampLine(_sourceText.Lines.GetLineFromPosition(node.Span.End - 1).LineNumber, _slots.Length);
    }

    public int GetStartLineIndex(SyntaxToken token)
        => ClampLine(_sourceText.Lines.GetLineFromPosition(token.SpanStart).LineNumber, _slots.Length);

    public int GetEndLineIndex(SyntaxToken token)
    {
        if (token.Span.Length == 0) return GetStartLineIndex(token);
        return ClampLine(_sourceText.Lines.GetLineFromPosition(token.Span.End - 1).LineNumber, _slots.Length);
    }

    public static bool IsPureSymbolToken(SyntaxKind kind) => kind is
        SyntaxKind.OpenBraceToken or
        SyntaxKind.CloseBraceToken or
        SyntaxKind.OpenParenToken or
        SyntaxKind.CloseParenToken or
        SyntaxKind.OpenBracketToken or
        SyntaxKind.CloseBracketToken or
        SyntaxKind.SemicolonToken or
        SyntaxKind.CommaToken;

    public static bool IsCommentTrivia(SyntaxKind kind) => kind is
        SyntaxKind.SingleLineCommentTrivia or
        SyntaxKind.MultiLineCommentTrivia or
        SyntaxKind.SingleLineDocumentationCommentTrivia or
        SyntaxKind.MultiLineDocumentationCommentTrivia;

    private static int ClampLine(int lineNumber, int totalLines)
    {
        if (lineNumber < 0) return 0;
        if (lineNumber >= totalLines) return totalLines - 1;
        return lineNumber;
    }
}
