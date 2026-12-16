# Domain Docs

How the engineering skills should consume this repo's domain documentation when exploring the codebase.

This repo is **single-context**, but it does not use the default `GLOSSARY.md` + `docs/adr/` layout. Its domain docs already live in the project's `.agentic/` folder. Read and write those files; **never create a root `GLOSSARY.md`, a `GLOSSARY-MAP.md` or a `docs/adr/` folder.**

## Before exploring, read these

- **`.agentic/glossary.md`**: the domain words (in place of `GLOSSARY.md`).
- **`.agentic/decisions.md`**: standing, superseded and open decisions (in place of `docs/adr/`). Read the rows that touch the area you're about to work in.

If either file is missing, **proceed silently**. Don't flag its absence.

## File structure

```
/
├── .agentic/
│   ├── glossary.md      ← the glossary (one table)
│   └── decisions.md     ← the decision log (Open / Standing / Superseded tables)
└── src/, desktop/, ...
```

## Glossary format (`.agentic/glossary.md`)

One table, no headings per term, no separate files:

```markdown
| Term | Meaning |
|---|---|
| Source | A folder the user collects files from. Never modified. |
```

- A new term is one row. Match the existing style: a short, plain-language meaning, one or two sentences.
- Keep it a glossary: what the word means in this domain, not how it is implemented. A file or path name is fine when it *is* the thing (e.g. `.burrowignore`); specs and design decisions are not.
- Update an existing row instead of adding a near-duplicate. Synonyms go in the same row (e.g. `Review / Review queue`).

## Decision format (`.agentic/decisions.md`, in place of ADRs)

Decisions are table rows, not numbered ADR files. Put each in the right section:

- **Standing** (decided): `| Date | Decision | Why |`, date as `YYYY-MM-DD`.
- **Superseded** (replaced): `| Was | Replaced by |`. Move the old decision here when a new one replaces it; keep the replacement under Standing.
- **Open** (needs the user): `| Question | Options |`, recommendation in brackets.

The file's own rule applies: **never re-propose a rejected or superseded idea without new information.**

Record a decision only when it is hard to reverse, would surprise a future reader without its reason, and came from a real trade-off. Otherwise skip it.

## Use the glossary's vocabulary

When your output names a domain concept (in an issue title, a refactor proposal, a hypothesis, a test name), use the term as defined in `.agentic/glossary.md`. Don't drift to synonyms the glossary avoids.

If the concept you need isn't in the glossary yet, that's a signal: either you're inventing language the project doesn't use (reconsider) or there's a real gap (note it for `/domain-modeling`, which adds the row).

## Flag decision conflicts

If your output contradicts a Standing decision, surface it explicitly rather than silently overriding. Cite the row by date and a short paraphrase:

> _Contradicts decision 2026-12-13 (egui desktop replaces the WPF UI), but worth reopening because…_
