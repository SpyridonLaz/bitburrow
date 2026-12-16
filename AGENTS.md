# BitBurrow

Local, one-way backup and file organization for Windows: a Rust + egui desktop over a C# engine. It makes SHA-256-verified copies, sorts files into categories, holds uncertain files for review and keeps a searchable SQLite catalog.

This file is the entry point for **every coding agent** (Codex reads it directly; Claude Code reads `CLAUDE.md`, which points to the same place).

- Project knowledge lives in `.agentic/`. **Start at `.agentic/AGENT.md`**: reading order, hard rules, how to build and test.
- Safety, archive-layout and review rules: `CLAUDE.md` → "Confirmed behavior". Never delete or move a user's originals; Explicit stays isolated; everything runs locally.
- Open questions: `.agentic/decisions.md` → Open.
- Workspace-wide preferences and reusable lessons: `../.agentic/memory.md` and `../.agentic/knowledge/index.md`.

## Workflow (all agents)
Triage → implement → test → skeptic review (workspace rule, `../AGENTS.md`). Findings from the skeptic go to `.agentic/risks.md`. After each change keep `.agentic/todo.md`, `changelog.md` and `decisions.md` current. No Claude/Anthropic or other AI attribution in commits, PRs or code.


## Agent skills

### Issue tracker

Issues live in GitHub Issues on SpyridonLaz/bitburrow (gh CLI). See `docs/agents/issue-tracker.md`.

### Triage labels

Default five labels: needs-triage, needs-info, ready-for-agent, ready-for-human, wontfix. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context, kept in the existing `.agentic/glossary.md` and `.agentic/decisions.md` (no root GLOSSARY.md, no docs/adr/). See `docs/agents/domain.md`.
