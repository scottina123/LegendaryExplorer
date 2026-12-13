# Copilot Instructions

## Project Guidelines
- Keep implementation progress messages concise and avoid rambling; proceed directly with requested code changes.
- Follow the agent rules in `AGENTS.md` at the repository root. In particular, never let the Xceed WPF Toolkit back in: when merging from upstream, convert any Xceed UI to the fork's WPF controls. And log every change you make in `PENDING_CHANGELOG.md` at the repository root, as `AGENTS.md` describes: keep only currently changed or staged work from `git status --short`, prune stale already-committed entries, and end each entry with a `Files:` line of exact repo-relative paths so the Development tab only includes entries matching the ticked files.