---
description: EffectiveLocCounter repository build/test workflow and Core Roslyn analyzer invariants.
---

# EffectiveLocCounter Guidelines

## Build & Test Verification
- Build the entire solution with `dotnet build EffectiveLocCounter.slnx` and ensure **0 Warnings, 0 Errors**.
- Run unit tests with `dotnet test tests/EffectiveLocCounter.Tests/EffectiveLocCounter.Tests.csproj`.
- On Linux, `EnableWindowsTargeting=true` in `Directory.Build.props` allows compiling `EffectiveLocCounter.WinForms`, but WinForms GUI runtime behavior must be verified on Windows.

## Core Analyzer Invariants
- **Prefix Truncation Safety**: Any detector invoked on `TextEncodingDetector.ReadPrefixAutoDetect` results must honor `TextReadResult.IsTruncated` and never produce false positives from an incomplete trailing line.
- **Attribute & Rule Isolation**: Non-attribute exclusion rules must mark tokens via `LineTokenProjection.MarkNodeExcludingAttributes` or `MarkSpanExcludingAttributes` so `AttributeListSyntax` tokens are controlled exclusively by `AnalysisOptions.ExcludeAttributes`. Individual member rules inside composite declarations (such as simple `record` bodies) must respect their own toggles (`ExcludeAutoProperties`, `ExcludeFieldsAndConstants`).
- **Preprocessor Multi-Pass Merging**: Cross-branch merges in `PreprocessorBranchResolver` must operate at token-`TextSpan` granularity against each resolved line's owning `LineTokenProjection`, then re-run `CSharpLineAnalyzer.ResolveLineClassification` rather than overwriting whole lines.
- **Heuristic Discipline**: Keep regex/heuristic rules (e.g., `SqlBlockDetector`) minimal and regression-checked against `origin/main`. Avoid stacking secondary heuristics for edge cases outside the target issue; remember interpolation placeholders (`" __expr__ "`) carry surrounding spaces.

## Git & PR Workflow
- Always branch each issue fix cleanly from `origin/main` (after `git fetch origin`).
- Do not post GitHub PR comments, reviews, or issue edits unless explicitly requested.

## 記述言語ルール（Language Policy）
- コミットメッセージおよび GitHub Issue は**日本語**で記述する。
- PR のタイトル・本文、ドキュメント、コードコメント等のその他の記述も原則として**日本語**を使用する（コード識別子・コマンド・技術用語等は英語のままで可）。
