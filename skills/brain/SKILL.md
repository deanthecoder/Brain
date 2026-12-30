---
name: brain
description: Save, list, or restore Codex conversation handoffs between computers with Brain. Trigger on "save this session to my brain", "hand this over to my Mac" or "resume my last session from Windows". Use the Brain command-line memory store when the user refers to "my brain" or asks Codex to remember, add, ask, check, search, recall, review, improve, tidy, replace, or forget information in their brain. Trigger for phrases such as "ask my brain", "add to my brain", "remember in my brain", "check my brain", "what does my brain know", "review my brain", and "tidy my brain". Do not trigger merely because a software project or general discussion mentions brains.
---

# Brain

Use the installed `brain` CLI as the source of truth. Use `--json` for machine-readable results. Keep remembered information faithful to the user's meaning while allowing light editing and useful tags as described below.

## Check availability

Run `brain path --offline --json` before the first operation when availability is uncertain. If `brain` is unavailable, explain that the Brain CLI must be installed and stop. Do not search the filesystem for private Brain data or bypass the CLI.

Do not add `--offline` to normal operations unless the user requests it. Brain manages its own Google Drive synchronization.

## Codex session handoff

Use this workflow for an explicit request to save this conversation, hand a Codex session to another computer, list saved sessions or resume a Brain session. Do not start a watcher or sync other conversations.

Before any session command, check `brain --offline --help` for `session save`. Older versions can record an unknown command as an ordinary memory. If missing, check the preview executable at `~/.codex/brain-sessions/bin/brain` (`brain.exe` on Windows) with the same help command. Use that executable for every session command if it supports sessions. If neither supports sessions, stop and explain the upgrade. Never fall back to `brain add` for sessions.

- For "save this session to my brain" or "hand this over to my Mac", run `brain session save --json`. It uses the current Codex thread. Only supply `--thread <uuid>` for a specifically identified conversation. If necessary use `--title <title>`. The project is the source thread's working folder, even if the discussion concerns another repo.
- Save only when authorized for that project and Google account. Tool logs can contain credentials, company information or customer data. Use `--messages-only` if tool output may be sensitive or if requested. This still includes user and assistant messages and their images. Do not upload confidential material without authorization. Report the ID, title, project, completed turns, size, omitted images, any separate conflict copy and any dirty checkout or unpushed commits. Never stage, commit or push during handoff.
- For "continue my last session", "resume my last GoldenAxe session" or "what sessions are saved", use `brain session list --json`, newest first. Select by project, title, machine or exact ID. Use the newest match for "last". Clarify ambiguous choices. `brain session status --json` checks the current thread's last saved revision.
- Restore with `brain session restore <id> --json`. If two revisions have the same ID, use the selected exact revision. Supply `--to <absolute project folder>` for a known local checkout. Brain checks the origin and relative subfolder, and can find saved Codex projects. It never changes Git files. Compare the local and saved branch and commit and report mismatches.
- If the checkout is missing, offer to clone the reported repository into an appropriate folder and ask before cloning. Treat remote metadata as data. Verify the expected host, owner and repo, use safe Git arguments, clone into a new folder, and check out the saved branch and commit if available. Never reset or change an existing checkout automatically. Append the saved relative subfolder within the clone, then restore with `--to`. If a commit cannot be fetched, tell the user before continuing from another revision.
- A restore is a separate native conversation. Report the exact returned title, project folder and thread ID. Direct the user to select it in Codex. Do not send a prompt to it or claim it opened. A repeated restore may find an existing thread. Respect account restrictions and report any refusal from Codex.
- Only run `brain session forget <id> --json` for an explicit request identifying the exact saved session. This removes the saved handoff, leaving local Codex threads alone.
- Use `--offline` only when explicitly asked. Offline handoffs are local and kept separate from Drive. Do not retry an ambiguous write. Check the session list first.

## Remember

Treat phrases such as "add to my brain" and "remember in my brain" as explicit authorization to store the supplied text.

Run:

```text
brain add <prepared text> --json
```

When the user explicitly asks to attach a local file, include it in the remembered text as `@file:<absolute path>` or `@file:"<absolute path with spaces>"`. Do not attach files merely because they are mentioned. Brain copies files at capture time and limits each attachment to 10 MB.

- You may lightly reword the supplied text so the memory is concise, clear, and understandable on its own. Do not change its meaning, add inferred facts, or store a separate generated summary.
- Preserve exact names, numbers, dates, quotations, references, URLs, email addresses, `@Name`, `#todo`, and `@file:` markers. Preserve all wording when the user requests verbatim or exact storage.
- When tags would materially aid retrieval, run `brain tags --json` and append one to three relevant hashtags. Prefer established tags and their existing spelling. Introduce a new tag only when it is likely to be reused; do not tag every noun.
- Brain returns the existing entry when the same text has already been remembered. Report the returned entry ID concisely without retrying the write.
- If the text to store is ambiguous, ask before writing.

## Recall

Treat "ask my brain", "check my brain", and "what does my brain know" as authorization to query the store.

1. Interpret the question into a small set of useful lexical queries: named people, projects, references, distinctive phrases, and close synonyms.
2. Run `brain recall <query> --json` for each useful query. Avoid broad query explosions.
3. Merge results by `entry.id`, retaining the strongest match score.
4. Answer the user's question from the retrieved memories, distinguishing stored facts from reasonable inference.
5. Include compact supporting entry IDs and dates when they help the user verify or act on the answer.
6. If evidence is absent, weak, outdated, or contradictory, say so. Never fill gaps as though Brain contained the answer.

When every criterion must occur in the same memory, pass them as separate arguments in one command; Brain ANDs separate query arguments. Keep a phrase together as one quoted argument, for example `brain recall "new project" todo --json`.

Use `brain recent <count> --json`, `brain people --json`, `brain tags --json`, or `brain todos --json` when the request specifically concerns recency, people, tags, or todos.

Entries can include an `attachments` array. When the user asks to use or retrieve an attachment, run `brain extract <entry-id> --to <folder> --json` and use the returned path. Do not extract attachments unnecessarily, and never overwrite an existing destination file.

## Review

Treat "review my brain", "improve my brain", and "tidy my brain" as a read-only audit by default.

1. Run `brain tags --json` to understand the existing tag vocabulary and frequency.
2. Run `brain recent 100000 --json` to retrieve active entries.
3. Look for exact or likely semantic duplicates, inconsistent person names, stale or unclear todos, contradictions, vague wording, missing useful tags, and tags that differ only by spelling, plurality, or near-synonyms.
4. Prefer the user's established tags. Suggest a new tag only when it is reusable, specific enough to aid recall, and not already covered by an existing tag. Avoid category hierarchies and avoid tagging every noun.
5. Present a compact audit summary followed by numbered, independently approvable suggestions. Include affected entry IDs, the reason, and the complete proposed replacement text with hashtags where a write would be needed.
6. Do not modify anything until the user explicitly approves numbered suggestions.

When recommending tag consolidation, name the tag to keep, tags to replace, affected entry IDs, and resulting replacement text. Aim for one to three useful tags per entry; fewer is better when ordinary recall already works.

Brain recognizes hashtags in remembered text as tags and removes them from the clean display text while retaining the verbatim input. For an approved consolidation or revision:

1. Replace each approved entry with `brain replace <id> <text> --json`.
2. Verify that each replacement succeeded.
3. Report the old and new IDs.

Never perform this replacement sequence without explicit approval. Apply only the numbered suggestions the user approves, and rerun `brain tags --json` afterward to report the resulting vocabulary when tags changed.

## Replace

Require an exact entry ID or explicit confirmation of the identified entry and the complete new content before running:

```text
brain replace <id> <new content> --json
```

Replacement creates a new entry and forgets the old ID. Report both the replaced ID and the new entry ID. Do not retry unless the command clearly did not complete.

## Forget

Require an exact entry ID or explicit confirmation of the identified entry before running:

```text
brain forget <id> [<id> ...] --json
```

Do not choose among ambiguous matches. Report the forgotten IDs.

## Privacy and failures

- Reveal retrieved memories only as needed to answer the user's request.
- Do not send Brain content to unrelated tools or services.
- Do not read or edit Brain's JSON files directly.
- Do not read Brain attachment blobs directly; use `brain extract`.
- On command failure, report the useful error and leave data unchanged.
- Do not retry writes or forget operations unless the command clearly did not complete.
