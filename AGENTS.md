---
description: EffectiveLocCounter リポジトリのビルド・テスト手順、Core Roslyn 解析器の不変条件、Git/PR・記述言語ガイドライン。
---

# EffectiveLocCounter ガイドライン

## ビルド・テスト検証
- ソリューション全体を `dotnet build EffectiveLocCounter.slnx` でビルドし、**0 Warnings, 0 Errors** を確認する。
- 単体テストは `dotnet test tests/EffectiveLocCounter.Tests/EffectiveLocCounter.Tests.csproj` で実行する。
- Linux 環境では `Directory.Build.props` の `EnableWindowsTargeting=true` により `EffectiveLocCounter.WinForms` のコンパイルが可能だが、WinForms GUI の実行時動作は Windows 上で確認する必要がある。

## Core 解析器の不変条件
- **プレフィックス切り詰め安全性**: `TextEncodingDetector.ReadPrefixAutoDetect` の結果に対して呼び出される判定器は `TextReadResult.IsTruncated` を尊重し、末尾の未完了行による誤検知を起こしてはならない。
- **属性および個別ルールの独立性**: 非属性の除外ルールは `LineTokenProjection.MarkNodeExcludingAttributes` または `MarkSpanExcludingAttributes` でトークンをマークし、`AttributeListSyntax` トークンの除外可否は `AnalysisOptions.ExcludeAttributes` のみで制御する。複合宣言（単純 `record` 本体など）内部の個別メンバーも、それぞれ対応するトグル（`ExcludeAutoProperties`, `ExcludeFieldsAndConstants`）を尊重する。
- **プリプロセッサ多パス解析のマージ**: `PreprocessorBranchResolver` におけるブランチ横断マージは行全体の上書きではなく、各解決行を担当する `LineTokenProjection` に対してトークン `TextSpan` 粒度で反映し、`CSharpLineAnalyzer.ResolveLineClassification` を再実行する。
- **ヒューリスティックの最小化**: 正規表現・ヒューリスティック（`SqlBlockDetector` 等）は最小限に保ち、`origin/main` との回帰確認を行う。対象 Issue の範囲外のエッジケース向けに二次ヒューリスティックを積み重ねないこと。なお、補間プレースホルダ（`" __expr__ "`）は前後に空白を含む点に留意する。
- **SQL 解析の割り切り方針**: SQL 解析（`SqlBlockDetector` 等）は過度な作り込みを避ける。`origin/main`（または元コード）と比較して実効行数が同等以下に収まる範囲であれば、稀なエッジケースのための複雑な解析や追従修正には注力しない。

## Git・PR ワークフロー
- 各 Issue の修正ブランチは、`git fetch origin` のうえで常に最新の `origin/main` から作成する。
- 明示的な依頼がない限り、GitHub の PR コメント投稿・レビュー・Issue 編集などの書き込み操作は行わない。

## 記述言語ルール
- コミットメッセージおよび GitHub Issue は**日本語**で記述する。
- PR のタイトル・本文、ドキュメント、コードコメント等のその他の記述も原則として**日本語**を使用する（コード識別子・コマンド・技術用語等は英語のままで可）。
