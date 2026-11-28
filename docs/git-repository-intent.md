# Git repository intent and authorization

Goblin supports GitHub repositories only, and Goblin owns and enforces repository
authority. Users enable a repository in Settings or by explicit approval in a Work
conversation. An enabled repository permits checkout and local work. Each run gets a fresh,
immutable grant recording its effective scope and authorization source. An agent cannot approve its own request or enable a
repository. Failed Work still requires an explicit retry, and uncertain execution
requires reconciliation.

## Conversation flow

Start Work with a GitHub URL, `owner/repository`, or a short repository name. In request
text, a short name must match exactly one repository known to Goblin, including disabled
ones; several matches ask the user for the full name. The repository form also accepts a
full name or GitHub URL that Goblin does not know yet. A name without an owner in a
structured selection or `PrepareRepository` text is resolved against the repositories
the connected GitHub account can access.

Goblin reads repository metadata through the connected GitHub account before it saves
the preview. This does not fetch a checkout or enable access. The base branch defaults
to the repository's default branch, and Goblin creates the Work branch
`goblin/work-<work-id>`. Retries and revisions reuse this branch with a fresh attempt
grant. The Git commit name defaults to the connected GitHub login
and the email to `<account-id>+<login>@users.noreply.github.com`, so no private email
scope is needed. The Work UI lets the user set the base branch, Git actions, and commit
identity under **Branch, delivery, and commit identity**.

The Run, Follow-up, and Retry controls show the effective repository, base branch,
Work branch, and Git actions. The saved preview also shows the GitHub account and
commit author. Choose **Review Git scope** to prepare the exact scope for approval. **Enable repository
& run** records both repository enablement and the run grant. **Approve & run** confirms
an enabled repository's preview. **Decline** saves the decision without dispatching.
A push or PR proposal fails with `repository_unavailable` when the connected GitHub
account cannot push.

Choose a base branch and delivery using the structured Git settings. The default is
**Keep changes local**. A local-only follow-up or retry reuses the repository, branches,
commit author, and local-only permissions. Push and draft PR requests always show a
saved preview and require explicit approval before dispatch. Draft PR permission also
authorizes publishing the Work branch. Prompts, context, answers, and runtime output
never change the scope. Clarify any intended Git actions in the Git settings. Once
Goblin has created the workspace, use separate Work to change its repository or base.

Adding context invalidates a pending approval. Approval names the exact saved request;
the confirmation cannot substitute another repository or other actions. Goblin checks
account changes and repository disablement again at confirmation and at execution. Once
Work has a repository, answers that name a different repository are rejected; use
separate Work for another repository.

## Application commands and persistence

The [HTTP contracts](../backend/src/Goblin.Web/Http/Contracts/WorkContracts.cs) define
command payloads. A structured repository selection overrides text extraction and opens a scope preview. Approval accepts a saved ID, not
a replacement repository or delivery. Client inputs cannot supply a grant or the acting
identity. Command IDs and expected versions protect against duplicate submissions and
stale browser actions.

The pending approval and its outcome live in the Work snapshot (`work_item.state`).
Command receipts keep the returned previews, and attempts keep their immutable grants.
`github_repository.enabled` is the durable repository setting. The enablement write and
dispatch intent share the Work transaction. GitHub discovery runs before that
transaction; the connection identity is checked again inside it. Enabling or disabling a
repository fails with `github_connection_in_use` while a GitHub-backed attempt is
queued, starting, running, uncertain, being canceled, pending cleanup, or keeps a
retained workspace.

[Slack](slack-integration.md) users with a linked owner identity can name an enabled
repository in their first request or a reply in the same thread. Slack uses the stored
enabled-repository list without calling GitHub inside the transaction. The identity
check, grant, message receipt, Work state, and dispatch intent commit together. Plain
`yes`, runtime output, and ambiguous names do not authorize setup. Slack can start local-only work on an enabled repository. It cannot enable a
repository, grant remote writes, or retry failed Work. Claim and broker checks still enforce the account
generation, repository enablement, and actual GitHub access. Workers receive neither
workspace management credentials nor database access.

## Commit attribution

For Work that started in Slack, the attempt records `requestedBy` as
`slack:<workspace>/<user>`, also when the repository is chosen in a later reply. Goblin
checkpoint commits include a `Requested-by` trailer, and the runtime is told to add it
to its own commits. The attempt keeps the reference even if an agent leaves out the
trailer. Goblin does not add Slack names, emails, or `Co-authored-by` trailers.

## Execution and checkpoints

Grants have independent push and draft-PR permissions. A PR requires both. Requests
cannot select or supply a policy. Fetch and local checkpoint verification are always
allowed within the approved repository. The broker checks the Work branch and operation;
the GitHub adapter checks publication permission again.

The worker pushes only when approved and opens a draft PR when requested on a result
turn. Without push permission it submits a `checkpoint` operation: the broker checks the
Git bundle and records a receipt without calling GitHub. PostgreSQL stores checkpoint
metadata and the Work's starting commit. The controller saves a standard Git review patch
from those commits on its private volume. Files, including unpublished commits and ignored outputs, stay on
the Work PVC. A new attempt uses that checkout, so its previous commit does not need to
exist on GitHub.

## Repository setup memory

Goblin remembers verified preparation across Work items without adding repository files.
Repository instructions take precedence. Remembered commands are suggestions; Codex must
inspect the current checkout and tools, and never replay them automatically.

Memory is scoped to the connected GitHub account and repository. The broker checks the
current attempt and grant; only the controller accesses PostgreSQL. Recall requires
matching environment identity and input hashes, including repository instructions and
tool manifests. Matching hashes indicate relevance, not that tools remain installed or
commands still work. Mutable image tags are not digests.

A runtime proposal alone is insufficient. The worker verifies checks inside the isolated
sandbox, rejects changed or escaping inputs, and saves observations only after a
verified Git checkpoint. The controller rechecks provenance and saves the batch
atomically. Check failures require attention under the normal policy.

Observations retain commands, verification evidence, and checkpoint provenance, without
raw process output, credentials, or private URLs. They are excluded from public progress
and results. PostgreSQL holds observations, never workspace archives. Tools outside the
[persistent mounts](workspace-lifecycle.md#one-workspace-per-work) do not survive pod
replacement; memory provides no shared filesystem cache. The
[setup-memory policy tests](../backend/tests/Goblin.Application.Tests/GitRepositorySetupMemoryPolicyTests.cs)
cover validation and recall boundaries.

Recall and verification are bounded. The
[store](../backend/src/Goblin.Application/GitRepositories/GitRepositorySetupStore.cs)
limits recall candidates;
[workspace verification](../backend/src/Goblin.Execution/GitRepositorySetupWorkspace.cs)
owns selection size and batch deadlines, and the
[command runner](../backend/src/Goblin.Execution/GitRepositorySetupCommandRunner.cs)
owns per-check limits. Treat reaching a bound as incomplete evidence, never permission
to replay unchecked setup.
