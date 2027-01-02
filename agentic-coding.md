# Coding with AI agents

*What works for us, with any model or tool. You can hand this page to your agent: "Read agentic-coding.md and help me set up my project."*

## The loop

1. **Set up a repo, commit often, push.** Tracked history is insurance.
2. **Have the agent question you** until you both mean the same thing.
3. **Ask for a design proposal**: an HTML page with mockups and incremental steps. Fix what's wrong before building.
4. **Give each step an automated test** with an unambiguous result. See it fail first.
5. **Implement one step at a time.**
6. **Ask a fresh session to break the critical paths.** Still failing after three rounds? Change the approach.
7. **Test it yourself and read bug reports.** Each confirmed bug becomes a test.

Small task? Skip 2, 3 and 6.

**Start a new session for each task.** Keep what every session must know in a short `AGENTS.md`.

**Give freedom by what can be undone.** Commits are free; publishing and deleting need your yes.

For Dawn of War IV, the [test bench](test-bench) lets an agent test in the real game, and [Making a mod](https://github.com/NewbornAI/dow-stc/blob/HEAD/MAKING-MODS.md) goes from nothing to a working mod.

## Useful skills

Skills are instructions your agent loads when needed. Install few, and read them first.

| Skill | Use it to |
|---|---|
| [grilling](https://github.com/mattpocock/skills/tree/main/skills/productivity/grilling) | Get questioned about a plan before building it |
| [improve-codebase-architecture](https://github.com/mattpocock/skills/tree/main/skills/engineering/improve-codebase-architecture) | Find what to restructure once a project has grown. Also install `codebase-design`, `grilling` and `domain-modeling` |
| `/doctor` | Check your setup. Built into Claude Code, nothing to install |

To choose from the first collection: `npx skills@latest add mattpocock/skills`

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

1. Look at what exists: repository, remote, `AGENTS.md`, tests, skills. Propose only what's missing, and wait for approval.
2. Ask what you may do without asking, with a recommended answer for each:
   - commit, and push to a working branch (yes)
   - install tools and skills (ask)
   - start the game, and change files in its folder (ask)
   - merge, publish, delete, or spend money (ask)
3. Show the answers, then save them in `.agents/local.md` in the user's project. Add that file to `.gitignore`, and a line to `AGENTS.md`: "Read `.agents/local.md` when present."
4. Offer to set the tool's own permissions to match. The file is only a reminder; permissions are what block an action.
