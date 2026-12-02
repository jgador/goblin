# PostgreSQL

Goblin uses PostgreSQL with certificate authentication and database-first EF Core. SQL
owns the schema; EF generates the C# mappings.

- [WSL k3s](#wsl-k3s) for the local database installed by `make k3s-start`.
- [Azure VM](#azure-vm) for the database installed on Azure and reached over SSH.

## WSL k3s

### WSL and Windows pgAdmin

After completing the [WSL k3s installer](../deploy/k3s/README.md), open a **root shell
inside WSL** and run these commands from the repository root. The `--local` flag
selects the database installed in WSL. The Linux profile lives in the Git-ignored
`.artifacts/db-client/goblin/postgres/wsl-artifacts/` directory.

```bash
cargo build --locked -p goblinctl
apt install -y postgresql-client openssl iproute2
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db connect wsl-artifacts --local --port-forward 55432
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db export wsl-artifacts --client windows --role app
```

WSL reaches PostgreSQL at `localhost:5432`. Windows pgAdmin uses `localhost:55432`
through WSL localhost forwarding. Follow the [pgAdmin import steps](#windows-pgadmin)
with the printed `pgAdmin.json` path under
`%LOCALAPPDATA%\Goblin\postgres\wsl-artifacts\app\`.

#### Reconnect or refresh

After restarting WSL or renewing certificates, run this from the repository root in a
root WSL shell and reconnect the saved pgAdmin server. Use the same config directory and
profile name as during setup.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db export wsl-artifacts --client windows --role app
```

`export` refreshes certificates at the same paths and starts forwarding.

#### Export after recreating k3s

An export that reports a changed cluster, database volume, or CA stops before writing
files to Windows. If you expected the original database, restore that installation.
After [intentionally recreating k3s](../deploy/k3s/README.md#stop-resume-or-start-clean),
choose a profile name that is unused in WSL and Windows, such as `wsl-artifacts-new`.
Run these commands from the repository root in a root WSL shell.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db connect wsl-artifacts-new --local --port-forward 55432
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db export wsl-artifacts-new --client windows --role app
```

Import the printed `wsl-artifacts-new\app\pgAdmin.json` path and use the new profile name
in future exports.

#### WSL forwarding port in use

Connect reports the listener when it can identify it. To stop that listener and take
over its port, rerun your connect command with `--force`. Keep the same config
directory, profile name, and explicit port.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db connect wsl-artifacts --local --port-forward 55432 --force
```

For a problem with the installation's `localhost:5432` endpoint, see
[WSL k3s diagnostics](../deploy/k3s/README.md#progress-and-logs).

### Daily development

Use `make dev-start`, `make database-migrate`, `make database-scaffold`, or
`make database-test`. [Makefile.dev](../Makefile.dev) refreshes the profile and selects
the least-privileged role needed. Direct development receives the app connection through
`ConnectionStrings__Goblin`. Use the same `XDG_CONFIG_HOME` as during setup and set
`DB_PROFILE` to the profile name. The Make targets default to the name `wsl` when
`DB_PROFILE` is unset.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" make dev-start DB_PROFILE=wsl-artifacts
```

Run other commands with the same config directory and profile. Use `--role admin` or
`--role both` only when needed.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db run wsl-artifacts -- COMMAND
```

`make dev-start ARGS=--without-database` disables PostgreSQL and Work APIs.

### Verify against a local database

Run the database tests from the repository root in WSL with your local profile.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" make database-test DB_PROFILE=wsl-artifacts
```

The tests create and drop uniquely named databases. Without the test connections,
database tests skip and ordinary tests need no server. `GOBLIN_TEST_POSTGRES_APP` opts
in to durable Work HTTP and browser journeys. PostgreSQL schema integration suites also
need `GOBLIN_TEST_POSTGRES_ADMIN`.
[The environment catalog](../config/environment.mts) defines both connections. The
profile runner uses `--role app` by default. `--usage tests` exposes test connections
for the selected roles. Add `--role both` for schema suites. `make database-test`
selects both roles. Report database-dependent skips separately from passing fixture
tests.

Select the .NET PostgreSQL tests with `--filter 'Category=PostgreSQL'`. The durability,
persistence, and OAuth fixtures share the configured PostgreSQL server and create and
drop their own databases. The client-certificate tests connect directly to the configured
application database and also have `Requires=PostgreSQLClientCertificate`.

Use these commands to run HTTP and browser journeys against a migrated, disposable
WSL database.

```bash
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db run wsl-artifacts --usage tests -- make node-test
XDG_CONFIG_HOME="$PWD/.artifacts/db-client" \
  ./target/debug/goblinctl db run wsl-artifacts --usage tests -- make browser-test ARGS=tests/e2e/work.spec.ts
```

These journeys write Work records to the selected database.

#### Run .NET tests in Docker

From the repository root in WSL with Docker running, use `make database-test-docker`.
The [launcher](../scripts/test-postgres-docker.sh) starts one password-authenticated
PostgreSQL container for the tagged .NET tests and removes it when the command exits.
Use the local profile workflow above for the client-certificate tests.

For repeated test runs, start `make database-test-shell` and run tests from the
`(goblin-postgres)` prompt. The shell provides both PostgreSQL test connections.

```bash
dotnet test backend/tests/Goblin.Application.Tests --filter 'Category=PostgreSQL'
```

Type `exit` to remove the container. Each checkout can run one Docker test session at
a time. The next launch removes an abandoned container owned by that checkout.

#### Manual regression after development recreation

After recreating the development database, applying the baseline, and deploying the
changed build, check readiness and repeat these journeys with neutral test data. Keep
Work PVCs.

- **Work.** Create an item, rename its title, and reload the page. In PostgreSQL,
  check the updated `work_item.title` and original `work_item.description`.
- **Slack.** Connect or relink the installation, link an external identity, submit
  a message in a linked thread, and confirm Work and replies appear once. Reply
  `status?` while the turn is running and compare the thread reply with the saved
  Work state and progress. Send a correction and confirm the delivery receipt and
  the result from the same attempt and turn.
- **GitHub.** Connect the account, add an accessible test repository as a project,
  and run Work from its board. Review the local checkpoint, open a draft PR, and
  confirm GitHub reports the recorded commit.
- **ChatGPT.** Connect the ChatGPT/Codex account, select a model, submit Work,
  answer an attention request, and confirm completion and history. Restart
  Goblin during queued Work and confirm recovery. Reconcile uncertain execution
  before retrying failed Work.

## Azure VM

The [manual Azure installer](../deploy/azure/README.md) provisions PostgreSQL on the
VM and exposes it there on `localhost:5432`. Goblin runs in k3s and connects to the
PostgreSQL Service with a client certificate mounted from a Kubernetes Secret.
For database repair, run the [installation commands](#installation-and-certificates)
on the Azure VM.

### Connect from WSL over SSH

For Windows pgAdmin access to the VM, [configure SSH authentication and verify the
VM's host key](../deploy/azure/reference.md#use-the-saved-key-or-add-ssh-access-later).
The SSH user needs passwordless `sudo` for `k3s kubectl`. Install `postgresql-client`,
`openssl`, `openssh-client`, and `iproute2` in WSL. From the repository root, run the
following as the WSL user who can SSH to the VM without a prompt. Substitute your SSH
destination.

```bash
cargo build --locked -p goblinctl
./target/debug/goblinctl db connect azure-dev --ssh developer@your-azure-vm --port-forward 55433
./target/debug/goblinctl db export azure-dev --client windows --role app
```

The `azure-dev` profile lives on the WSL client under `~/.config/goblin/postgres/azure-dev/`
by default. If you set `XDG_CONFIG_HOME`, use the same value for connect and export.
Windows pgAdmin uses `localhost:55433` through the SSH tunnel in WSL to reach the VM's
`localhost:5432`. Follow the [pgAdmin import steps](#windows-pgadmin) with the printed
`pgAdmin.json` path under `%LOCALAPPDATA%\Goblin\postgres\azure-dev\app\`.

#### Reconnect or refresh the Azure tunnel

After restarting WSL or renewing certificates, run this from the repository root as
the same WSL user, with the same `XDG_CONFIG_HOME` setting and profile name.

```bash
./target/debug/goblinctl db export azure-dev --client windows --role app
```

This reopens the SSH tunnel and refreshes the Windows files. Reconnect the saved
pgAdmin server.

## Windows pgAdmin

Keep WSL running while connected. The export prints absolute paths to `pgAdmin.json`
and `connection.json` after verifying the database identity and TLS login.

1. Open **Tools → Import/Export Servers → Import** and select the full path printed
   after **pgAdmin import**.
2. Keep **Remove all the existing servers?** set to **No** and finish the import.
3. Under **Goblin**, open the entry named for the exported profile and role, such as
   **Goblin - wsl-artifacts (app)** or **Goblin - azure-dev (app)**.

Import once per profile and role. If you change the forwarding port, export again and
update the saved server's port.

- **Windows port is in use.** Free it in Windows or connect with a different
  `--port-forward` value, export again, and update the port in pgAdmin.
- **Windows export failed.** Rebuild with `cargo build --locked -p goblinctl` and run the
  export command for [WSL k3s](#reconnect-or-refresh) or
  [Azure](#reconnect-or-refresh-the-azure-tunnel). Check that WSL can launch Windows
  PowerShell and that your Windows account can write to the export folder.
- **Password prompt.** Leave it blank, select **Save Password**, and connect.
  Exports include an empty `pgpass.conf` to avoid this prompt.
- **Windows access violation.** Set **Properties → Parameters → GSS encmode →
  disable** (add it with **+** if absent). This works around a
  [pgAdmin Windows bug](https://github.com/pgadmin-org/pgadmin4/issues/10445).
  New exports include this setting. Edit existing saved servers.
- **Missing root certificate.** Use the exported absolute certificate paths and
  keep SSL mode **verify-full**.

For another client, open Windows PowerShell and substitute the full `connection.json`
path printed by your export.

```powershell
Get-Content -LiteralPath '<printed connection.json path>' |
    ConvertFrom-Json |
    Format-List host, port, database, username, sslmode, gssencmode, sslrootcert, sslcert, sslkey
```

Copy those values into the client's connection and SSL fields. `sslrootcert` is the
CA, `sslcert` the client certificate, and `sslkey` its private key. Leave the password
blank.

## Profile management and storage

Use `goblinctl db --help` for commands. Connect and refresh preserve the saved port.
To change it, use `connect --port-forward PORT`. Choose a port from 1024 to 65535 other
than the reserved database port 5432. Connect checks for WSL port conflicts, and export
checks for Windows port conflicts. Disconnect stops the profile's forwarder and
preserves its settings and credentials.

Source certificates come from Kubernetes Secrets, where the CA signing key stays.
Linux profiles live under `$XDG_CONFIG_HOME/goblin/postgres/<profile>/` with private
directory and file modes. When `XDG_CONFIG_HOME` is unset or empty, the base directory
is `~/.config`. Windows exports are under
`%LOCALAPPDATA%\Goblin\postgres\<profile>\`, one directory per role with private ACLs.
Export only the role needed. Profiles pass connection settings to children, not
appsettings files.

A profile refuses a changed source, cluster, database volume, or CA identity. Restore
the original installation or use a new profile name. To reuse the name after a
deliberate recreation, remove the old Linux profile and Windows export. Before moving
or removing a profile directory, run `db disconnect` with the original
`XDG_CONFIG_HOME` and profile name.

## Installation and certificates

The installer sets up PostgreSQL, applies migrations, and creates host access; it
exports no client credentials. After k3s and cert-manager are ready, you can run these
commands for repair from a root shell on the database's WSL instance or Azure VM:

| Command | Purpose |
| --- | --- |
| `goblinctl db setup` | Configure certificates and PostgreSQL in the selected Kubernetes context, then check TLS |
| `goblinctl db host` | Configure the installation's loopback endpoint on 5432 |
| `goblinctl db migrate IMAGE` | Run the schema migration Job with the given Goblin image |

Setup uses `kubectl`, falling back to `k3s kubectl`, and keeps the database volume, CA,
and certificate identities. Host access needs port 5432 to be free or already owned by
Goblin; find out which service owns the port before stopping it.

Resources, certificate identities, storage, and network policy are defined in
[deploy/postgres](../deploy/postgres/). Read current names and sizes there.

Every network connection needs TLS and a trusted client certificate whose common name
matches the role. Initialization clears the bootstrap password; clients use no password.
Inside the container, Unix socket administration is allowed only for the `postgres` OS
user.

`goblin_admin` owns the schema. `goblin_app` can read and write application tables but
cannot create or drop them; default privileges cover future tables and sequences that
the administrator creates. Network policy allows Goblin and same-namespace pods labeled
`goblin-database-access: "true"`; there is no public database listener.

Back up the CA, the initialization Secret, and database recovery material. Setup refuses
to replace a missing CA while issued TLS Secrets exist, or a missing initialization
Secret while the PVC exists; restore the missing Secrets. Deleting the namespace or PVC,
or losing the VM, can delete the database.

### Deployed application configuration

[appsettings.json](../backend/src/Goblin.Web/appsettings.json) owns the deployed
connection and certificate paths. Kubernetes mounts only the application identity,
read-only. Database passwords and TLS keys stay out of the image. Administrator and CA
credentials never reach [repository sandboxes](execution-hosting.md). Rebuild and
redeploy when packaged connection settings change.

Durable Work needs the migrated schema, including Wolverine tables. The installer runs
`goblinctl db migrate IMAGE` with only the admin certificate and stops on failure before
deploying Goblin. When Work is enabled, `/readyz` checks the database.

### Certificate renewal

cert-manager renews leaf certificates and rotates their keys according to the
[certificate manifests](../deploy/postgres/). PostgreSQL reloads its TLS files, and new
Npgsql connections read the current client files. No rebuild or connection-string change
is needed. Linux profiles refresh on connect and on development commands. On Windows,
refresh the export for [WSL k3s](#reconnect-or-refresh) or
[Azure](#reconnect-or-refresh-the-azure-tunnel).

Monitor readiness and expiry. The CA keeps its key during leaf renewal. Its issuer does
not provide trust rollover or revocation, so plan overlapping trust before you replace
the CA, and restrict access to Secrets and issuance.

## Schema and EF Core

Goblin tables use singular, unquoted `snake_case` names in the `public` schema and
`PascalCase` C# names with mapping attributes. They use `id bigint` keys and bigint
foreign keys. Identity sequences allocate local IDs; GitHub repository IDs keep their
GitHub values. HTTP exposes bigint IDs as decimal strings. Entity types are singular and
collections plural: `WorkItem` maps to `work_item`, and `WorkItems` is a DbSet. The Work
history sequence `work_event_id_seq` has no table.

Each GitHub project uses a `github_repository` row. `project_base_branch` stores an
optional override, and the indexed `work_item.repository_id` assigns Work to that
project. For owner publication from result review, `repository_operation.checkpoint_id`
ties the recorded push or draft PR to the saved checkpoint.

The [SQL baseline](../backend/database/migrations/0001_initial.sql) lists every table.
Wolverine tables keep their library names (`wolverine_` prefix) and key types, and the
baseline DDL must match Wolverine's own SQL because startup uses `AutoCreate.None`.
`ChatGptOAuthDbContext` maps OpenIddict's native long-key entities to the singular
`openiddict_application`, `openiddict_authorization`, `openiddict_scope`, and
`openiddict_token` tables with unquoted `snake_case` columns. See
[ChatGPT authentication](chatgpt-integration.md). The `schema_migration` journal is
administrator-only. Wolverine, OpenIddict, and the journal are excluded from product
scaffolding.

### Handwritten SQL

Prefer EF Core LINQ for queries it can express clearly. Keep PostgreSQL-specific SQL
in the store or helper that owns the operation. Examples include transaction advisory
locks, sequence allocation, and selecting the latest setup observation per group with
`DISTINCT ON`.

Bind variable values with parameterizing EF APIs such as `FromSqlInterpolated` or
`SqlQuery<T>`, or pass explicit parameters to a fixed SQL template. Use a constant
statement or fixed template with APIs such as `ExecuteSqlRawAsync`. If an identifier
must vary, select it from a fixed set of trusted identifiers in code. The EF Core
`EF1002` build diagnostic rejects direct interpolation into raw SQL APIs.

### Apply the SQL schema

Use `make database-migrate` from [daily development](#daily-development).
[Goblin.Database](../backend/tools/Goblin.Database/) applies
[SQL files](../backend/database/migrations/) in ordinal filename order, once each. Each
file and its journal entry commit in one transaction; failures roll back. An advisory
lock allows one runner at a time, and SHA-256 checksums reject edits to applied files.
New files must sort after the last applied file.

**Before production:** keep all schema changes in `0001_initial.sql` and recreate
disposable development databases when it changes; the checksum check rejects a database
that has an older baseline. Use isolated test databases for verification. Do not add
rename migrations or compatibility views, and do not bypass the journal. Schema changes
never allow deleting Work PVCs or unrelated installation data. After recreating the
database, review the new volume and CA identities, remove the stale client profiles, and
reconnect. **After production:** keep applied files unchanged and add higher-numbered
migrations.

When keeping a WSL installation running, use a separate disposable database for schema
verification and scaffolding. A second k3s installation needs an independent network
namespace. Check it before running the installer, since WSL distributions on the same
host can share one namespace and the cluster's ports. A local VM provides a separate
network stack.

Use LF line endings and plain SQL without `psql` commands or explicit `BEGIN` /`COMMIT`.
Operations that cannot run in a transaction, such as `CREATE INDEX CONCURRENTLY`, need a
separate administrator procedure. Review destructive SQL and back up before applying it.
Web startup never runs migrations; EF migrations and `EnsureCreated` are not used.

### Reverse engineer the database

Use `make database-scaffold` from [daily development](#daily-development).
[scaffold-database.sh](../backend/scripts/scaffold-database.sh) owns the table list and
EF flags. It restores the pinned local tool and regenerates
[Generated/](../backend/src/Goblin.Persistence/Generated/) with repository formatting,
UTF-8 without BOM, and LF endings.

`Name=ConnectionStrings:Goblin` reads the app connection from the environment;
`--no-onconfiguring` keeps it out of generated code. Do not set `--use-database-names`
(`work_item` must become `WorkItem`), and do not add `--schema public`, which would
include every table.

Keep custom behavior in partial classes **outside** `Generated/`, for example custom
relationship configuration. EF design tools stay in developer tooling; the published
migration runner has no EF dependency.

To change the schema:

1. Edit the baseline (or, after production, add a migration) following
   [the migration rules](#apply-the-sql-schema). New tables need primary keys.
2. Update the scaffolding selection and affected persistence tests/custom mappings.
   Apply SQL to a fresh disposable database with `make database-migrate`, then run
   `make database-scaffold`. Select the profile as in [daily development](#daily-development).
3. Remove generated entities for dropped or renamed tables, then run
   `dotnet build backend/Goblin.slnx` and the [database tests](#verify-against-a-local-database).
4. Review SQL, table list, and generated C# together. A second scaffold against
   the same database must produce no further diff.

### Workspace storage boundary

PostgreSQL stores Work conversations, lifecycle history, Git commit metadata, and
inspection records. Workspace files stay on the Work PVC; `workspace_checkpoint` holds
no file content or archive. Never store workspace archives in PostgreSQL. See
[workspace lifecycle](workspace-lifecycle.md).
