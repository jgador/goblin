# Git repository intent and authorization

Goblin supports GitHub repositories and enforces repository authority. Connect GitHub
and choose **Add project** to enable checkout and local work for one repository. Each
project run gets a fresh, immutable local-only grant. Each item gets its own Work branch
and workspace. A project defaults to the repository's default branch. Project settings
can override it for new items, and an existing item keeps the branch recorded on its
attempts.

## Publish from a project result

Open the current result's saved diff, then choose **Open draft PR** or **Push branch**
at the bottom of **Changes**.
The command identifies the saved checkpoint and records the requested GitHub operation.
Goblin reads the exact commit from the suspended Work's retained workspace and uses the
repository broker to publish. A draft PR uses a confirmed push of the same commit.
If a response is lost, choose **Check publication outcome**. An unavailable GitHub
lookup keeps publication pending. For a first push, once the original operation has
stopped and GitHub confirms the branch is absent, choose **Push branch** again to
publish the saved local checkpoint. Git rejects the push if a different commit has
appeared on that branch in the meantime. A confirmed push stays recorded if opening
the PR fails.

## Choose a project for existing Work

Work from outside a project can ask for repository access. Select the project and choose
**Run in project**. A project stays assigned to its Work, including when a follow-up or
explicit retry reuses the same branch and workspace.
GitHub sign-in provides the default commit name and no-reply email. The Work branch
is `goblin/work-<work-id>`. Add another project to start Work in a different repository.

## Authorization and persistence

Add a project in Goblin to grant checkout access for that repository. Project Work
records an immutable local-only attempt grant, bound to the GitHub account and
connection generation. The broker rechecks access before checkout and before an owner
publication. Text, agent output, and Slack messages carry no publishing authority.

The [HTTP contracts](../backend/src/Goblin.Web/Http/Contracts/WorkContracts.cs) carry
project, Work, attempt, and checkpoint IDs. Command receipts and dispatch intent commit
atomically with Work. A stale Work version or checkpoint needs a fresh review.
During unresolved publication, the Work workspace and GitHub connection stay reserved.

[Slack](slack-integration.md) can resolve an enabled project from an unambiguous
repository name in an authorized message. The attempt records the requester's opaque
Slack reference, which Codex can add as a `Requested-by` commit trailer. Slack users
choose existing projects. Set up repository access and publish in Goblin.

## Checkpoints

The worker submits a local Git checkpoint. PostgreSQL records its provenance and the
starting commit, and the controller saves a review patch on its private volume.
Unpublished files and commits remain on the Work PVC. Follow-ups and explicit retries
reuse that checkout. See [workspace storage](workspace-lifecycle.md) for retention and
the files available during review.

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
