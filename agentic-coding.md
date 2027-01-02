> **This page has moved.** The current version is in dow-STC: [agentic-coding.md](https://github.com/NewbornAI/dow-stc/blob/HEAD/agentic-coding.md). This copy is no longer updated.

# Coding with AI agents

*What works for us, with any model or tool. You can hand this page to your agent: "Read agentic-coding.md and help me set up my project."*

## The loop

1. **Set up a repo, commit often, push.** Tracked history is insurance.
2. **Have the agent question you** until you both mean the same thing.
3. **Ask for a design proposal**: an HTML page with mockups and incremental steps. Fix what's wrong before building.
4. **Give each step an automated test** with an unambiguous result. See it fail first.
5. **Implement one step at a time.**
6. **Ask a fresh subagent to break the critical paths.** It hasn't seen the work, so it doesn't take it for granted. Still failing after three rounds? Change the approach.
7. **Test it yourself and read bug reports.** Each confirmed bug becomes a test.

Small task? Skip 2, 3 and 6.

**Start a new session for each task, and write down what the next one needs.** Agents forget when a session ends or its history gets compacted.

- `AGENTS.md`: what every session must know. Keep it short.
- `STATUS.md`: what's done, what's next, what's blocked. Update it with each commit.
- Stopping halfway? Ask for a handoff note: the goal, what was tried, what was decided and why, and the next step.

**Give freedom by what can be undone.** Commits are free; publishing and deleting need your yes.

For Dawn of War IV, the [test bench](test-bench) lets an agent test in the real game, and [Making a mod](https://github.com/NewbornAI/dow-stc/blob/HEAD/MAKING-MODS.md) goes from nothing to a working mod.

## Useful skills

Skills are instructions your agent loads when needed. Install few, and read them first.

| Skill | Use it to |
|---|---|
| [grilling](https://github.com/mattpocock/skills/tree/main/skills/productivity/grilling) | Get questioned about a plan before building it |
| [improve-codebase-architecture](https://github.com/mattpocock/skills/tree/main/skills/engineering/improve-codebase-architecture) | Find what to restructure once a project has grown. Also install `codebase-design`, `grilling` and `domain-modeling` |
| `/doctor` in Claude Code | Check your installation, instructions and skills. Built in |
| `codex doctor` in a terminal | Check your Codex installation, login and connection. Built in |

`codex doctor` doesn't review your instructions. Ask Codex: "Check my `AGENTS.md` and skills for dead links, contradictions and things you don't need. Propose changes, don't apply them."

To choose from the first collection: `npx skills@latest add mattpocock/skills`

## Security

**Your agent can read, change and send whatever your user account can.** It can also be tricked: a web page, an issue or a downloaded mod may contain instructions that it follows by mistake.

- **Keep passwords and keys out of the project and the chat.** `.gitignore` stops Git from publishing a file; it doesn't stop the agent from reading it.
- **Let a script use the key.** The script reads it from a file outside the project and never prints it; the agent only runs the script. A key shown once stays in the session's log.
- **Turn on the sandbox and block your secret files**, as shown below.
- **Read a command before you approve it.** Take extra care with downloads, deletions, and anything outside the project.
- **Check skills, MCP servers and mods before you install them.** They can run code with your account's rights.
- **Scan before you publish**: [`gitleaks git .`](https://github.com/gitleaks/gitleaks) searches the whole history for keys.
- **Leaked a key? Revoke it first**, then clean up. Deleting the commit isn't enough.

| | Sandbox | Block secret files | Never on your own PC |
|---|---|---|---|
| Claude Code | Off by default. Run `/sandbox`. On Windows it needs WSL2 ([docs](https://code.claude.com/docs/en/sandboxing)) | In `~/.claude/settings.json`: `"permissions": {"deny": ["Read(//**/.env)", "Read(~/.ssh/**)"]}` ([docs](https://code.claude.com/docs/en/permissions)) | `--dangerously-skip-permissions` |
| Codex | Keep the `Auto` preset: it writes only in the project, with no network, and asks for more ([docs](https://learn.chatgpt.com/docs/agent-approvals-security)) | A permission profile with `"deny"` rules, in beta ([docs](https://learn.chatgpt.com/docs/permissions)) | `--yolo` |

These limit accidents, not a determined attacker: a script can still get around Claude Code's `Read` rules. For code you don't trust, use a virtual machine.

## Privacy

**Your agent sends your prompts and the files it reads to its provider.** Two more things are often on by default on personal plans: usage statistics, and training on your conversations.

| | Turn off usage statistics | Turn off training |
|---|---|---|
| Claude Code | Set `DISABLE_TELEMETRY=1` and `DISABLE_ERROR_REPORTING=1` ([docs](https://code.claude.com/docs/en/data-usage)) | [Claude privacy settings](https://claude.ai/settings/data-privacy-controls) |
| Codex | In `~/.codex/config.toml`, set `enabled = false` under `[analytics]` ([docs](https://developers.openai.com/codex/config-advanced)) | ChatGPT: Settings > Data controls > "Improve the model for everyone" ([docs](https://help.openai.com/en/articles/7730893-data-controls-in-chatgpt)) |

Both tables were checked on 2027-01-02. Settings move, so check the docs.

## Where to run it

- **In a terminal**: the command-line versions of Claude Code and Codex need no editor or desktop app.
- **In [VS Code](https://code.visualstudio.com)**, with the official Claude Code or Codex extension. Set `telemetry.telemetryLevel` to `off` to stop the editor's own telemetry.
- **In [VSCodium](https://vscodium.com)**, the same editor with Microsoft's telemetry disabled, and the official [Claude Code](https://open-vsx.org/extension/Anthropic/claude-code) or [Codex](https://open-vsx.org/extension/openai/chatgpt) extension. Wait for a release newer than 1.143.17232: that one has a [known security hole](https://github.com/VSCodium/vscodium/issues/3129) (checked on 2027-01-02).

None of these changes what the agent itself sends: the settings above still apply.

## GitHub

Install [Git](https://git-scm.com) and the [GitHub CLI](https://cli.github.com), then run `gh auth login`. Your agent can do the rest.

To propose a change to these notes:

```bash
gh repo fork NewbornAI/DoW-study --clone
cd DoW-study
git switch -c my-change origin/dev
# edit and commit
git push -u origin my-change
gh pr create --repo NewbornAI/DoW-study --base dev
```

One topic per pull request. Say what changed, how you checked it and on which game version. Rather not use git? [Open an issue](https://github.com/NewbornAI/DoW-study/issues).

## For agents: first setup

When the user asks for help setting up their project:

1. Look at what exists: repository, remote, `AGENTS.md`, `STATUS.md`, tests, skills. Propose only what's missing, and wait for approval.
2. Ask what you may do without asking, with a recommended answer for each:
   - commit, and push to a working branch (yes)
   - install tools and skills (ask)
   - start the game, and change files in its folder (ask)
   - merge, publish, delete, or spend money (ask)
3. Show the answers, then save them in `.agents/local.md` in the user's project. Add that file to `.gitignore`, and a line to `AGENTS.md`: "Read `.agents/local.md` when present."
4. Offer to set the tool's own permissions to match, and its sandbox and blocked files as in [Security](#security). The file is only a reminder; permissions are what block an action.
