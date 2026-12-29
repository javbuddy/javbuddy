---
name: dotnet-format-workflow
description: Use when checking or fixing .NET formatting in Javbuddy. Covers verification, scoped fixes, CI, and analyzer failures.
---

# dotnet format Workflow (Javbuddy)

`.editorconfig` at the repo root encodes this project's real formatting conventions (verified against the existing codebase, not aspirational defaults) plus the built-in .NET analyzers (`EnableNETAnalyzers`/`AnalysisLevel=latest` in `Directory.Build.props`). `AGENTS.md` requires running the check before considering any change done. This skill covers the mechanics — how to check, how to fix, and how the CI gate works — not the rules themselves (those live in `.editorconfig`; read it directly rather than guessing a rule's intent).

## When to Use This Skill

Use this skill before finishing any code change, and whenever a `dotnet format --verify-no-changes` failure needs fixing rather than just re-running.

## Check: `--verify-no-changes`

```bash
dotnet format Javbuddy.slnx --verify-no-changes --include <changed files>
```

Exits non-zero and lists the files/rules it would change, without writing anything, if the codebase isn't already clean. Run this — not the bare `dotnet format` — when you just want to know whether something is clean (e.g. as a final check before considering a change done); it won't silently rewrite files you haven't reviewed.

## Fix: plain `dotnet format`

```bash
dotnet format Javbuddy.slnx --include <changed files>
```

Applies the fixes in place. Run this when `--verify-no-changes` fails, then re-run `--verify-no-changes` (or just re-run the diff) to confirm it's now clean. Review the resulting diff before committing — `dotnet format` is generally safe (whitespace, using-directive order, expression-bodied-member conversions, etc.) but it's still a mechanical rewrite across the files it touches, worth a real look rather than a blind `git add`.

Drop `--include` only for a broad change (e.g. to `.editorconfig` or `Directory.Build.props`).

## What Gets Checked

Two independent things flow through the same command:
1. **`.editorconfig` style rules** — e.g. `csharp_style_prefer_primary_constructors = true:error`, `dotnet_style_readonly_field = true:warning`, `csharp_style_expression_bodied_lambdas = true:warning`, the using-directive ordering (`dotnet_sort_system_directives_first = true`, ungrouped — `dotnet_separate_import_directive_groups = false`, a deliberate deviation from the common default, verified against this codebase's actual `Services/*` convention rather than left at a tool default).
2. **Built-in .NET analyzers** — enabled via `EnableNETAnalyzers`/`AnalysisLevel=latest` in `Directory.Build.props`, independent of `.editorconfig`'s own rules.

Most rules in `.editorconfig` are `warning` or below; unused usings (`IDE0005`), primary constructors (`csharp_style_prefer_primary_constructors`) and unsealed non-public classes that nothing derives from (`CA1852`) are `error`. `CA1852` also fails a plain `dotnet build`, but the build doesn't check any of the style (`IDE####`) rules, so don't assume a clean build means the formatting is clean: `--verify-no-changes` does, locally and in CI's `format` job (`.github/workflows/ci.yml`), which runs it on the whole solution.

## Before Committing

Run it locally before committing, as `AGENTS.md` requires (see Do's and Don'ts).

## Interpreting a Violation

The `--verify-no-changes` output names the rule id (an `IDE####` or `CA####` code, or `WHITESPACE` or `IMPORTS` for layout and the order of usings) and the file/line — grep `.editorconfig` for the corresponding `csharp_style_*`/`dotnet_style_*` option (or the raw `dotnet_diagnostic.<id>` override, if one exists) if the intent isn't obvious from the message alone, since this project has already tuned several rules away from their stock defaults (see `dotnet_separate_import_directive_groups` above for one documented example). Don't hand-edit to satisfy a rule you don't understand; run the fix command instead and read the resulting diff.
