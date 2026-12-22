# Code Analysis and Final Review

## Configure a boundary

In **Code Analysis**, expand **Boundary rules**. Give each rule a unique ID and choose a scope, source, action and target. For example, a namespace rule with ID `UI01` can forbid `App.Ui` from depending on `App.Storage`. That also covers references from `App.Ui.Pages` to `App.Storage.Sql`. Namespace matching is case-sensitive and respects dot boundaries. Project rules use the Roslyn project name, usually the project filename without `.csproj`.

For a given source, **Allow** lists the external targets it may use. Add multiple allow rules to permit multiple targets. **Forbid** takes precedence. Namespace rules include framework and package namespaces, so include those in an allow list when needed. Project rules apply between loaded projects.

Rules live in the external Session directory. Saving or removing a rule runs analysis again. Select **Architecture** to isolate violations. The default view focuses on changed lines. Check **Include violations outside changed lines** to inspect existing dependencies. Select a finding to attach its location and message to the prompt.

## Record evidence for a Lead Issue

**Final Review** uses the Lead Issue selected in **Spec & Tickets** or lets you enter an issue number. It reads Markdown task lists under **Acceptance criteria**, falling back to task lists in the issue body if that heading is absent. When the lead has no tasks, the checklist uses its sub-issues.

For an issue numbered 42 with a task `- [ ] Sign in`, add lines like these to the commit message after running the tests.

```text
Implement login (#42)

Test: #42 passed AuthTests.SignIn | Sign in
Risk: Deploy the user schema before enabling login.
Review: Confirm the session timeout with the security team.
```

Use `passed`, `failed` or `skipped`. Copy the exact task text after the separator. Reordering tasks preserves evidence. Editing the text requires fresh evidence. Give each task in an issue distinct text. The latest result for each named test counts. Every recorded test must pass for a check mark. GitHub checkboxes alone never mark tests as passed.

The review reads up to 100 recent commits on the branch, excluding the default branch when a distinct local base is available. It includes risk and review notes from commits referencing the lead or its sub-issues. It also flags migration paths and SQL files in the diff against that base. Without a distinct base, it uses files from issue-linked commits. Refresh local refs before review.

## Publish

Push the branch to the same GitHub repository and authenticate `gh` first. Inspect the editable Markdown and preview. **Copy PR Body** copies the source. **Create / Update PR** creates a PR using the issue title or replaces the body of the open PR for this branch. It preserves an existing title. Check the draft before submitting, since existing PR text is not merged into it. Refreshing or leaving the Stage discards draft edits.
