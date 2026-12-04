# AI-assisted development

These examples describe Codex work whose outcome can be traced to code and verification reports. The repository includes `CLAUDE.md` as instructions for future work with Claude Code. The records below attribute work to Codex.

| Task | Work and verification |
|---|---|
| Stage 5. Make acceptance repeatable | Codex converted the browser walkthrough into three checked-in Playwright tests and ran them against two clean Compose databases. The scenarios exercise the role boundary, recovery after failed extraction, original bytes and both export downloads. |
| Stage 5. Verify failure and audit details | Codex strengthened integration assertions for stale extraction results after manual edits, required duplicate comments and before/after audit values. The backend suite passed against PostgreSQL. |
| Stage 5. Address dependency findings | npm audit identified two existing moderate findings in Vitest and its mocker. Codex updated the pinned version, repeated the locked install and tests, and verified that npm audit reported zero findings. |
| Stage 6. Package the demonstration | Codex created a synthetic corpus with separate reference values, added an API-based scoring script, and recorded the operator and approver workflow using the existing browser and Compose setup. The evaluation distinguishes deterministic demo behavior from live model performance and leaves human study results open. |

[Acceptance commands and results](implementation.md). [AI evaluation method](evaluation.md).
