# Changelog

All notable changes to this project are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.4.0] — 2026-07-07

### Security

- The ReadOnly statement whitelist now unwraps and validates parenthesized
  query heads (`(SELECT ...)`, alone or combined via `UNION` / `INTERSECT` /
  `EXCEPT`, with trailing `ORDER BY` / `LIMIT` / `OFFSET` / `FETCH` clauses).
  Previously a statement starting with `(` carried no readable verb and was
  waved through unvalidated. Statements whose shape cannot be read are now
  rejected instead of assumed harmless.
- Whitelist recursion depth is bounded (64 nested query heads), so an
  adversarial run of nested parentheses is rejected cleanly instead of
  crashing the process with an uncatchable `StackOverflowException`.
- Bumped the transitive native `SQLitePCLRaw.lib.e_sqlite3` to 3.53.3 —
  the 2.1.11 that `Microsoft.EntityFrameworkCore.Sqlite` brings in has a
  known high-severity vulnerability (GHSA-2m69-gcr7-jv3q).

### Changed

- The executor's wrapper transaction now uses the provider-default isolation
  level instead of `ReadUncommitted` in ReadOnly mode, eliminating dirty
  reads on SQL Server (uncommitted data the LLM would present as fact).
  SQLite ReadOnly uses a deferred `BEGIN`, which is compatible with
  `PRAGMA query_only`.
- The schema description is now cached for the application lifetime (on the
  options singleton, keyed by `DbContext` type) instead of per request scope
  — the EF model walk and the connection open for server info run once.
- README now states explicitly that include/exclude is schema hiding, not
  access control: the executor does not block SQL referencing excluded
  tables or columns, so genuinely sensitive data must be protected with
  database permissions.

### Fixed

- `AgentQLChatOptions.MaxOutputTokens` was documented but never applied; it
  now flows into chat requests whenever the per-request options leave it
  unset.
- The Anthropic provider honors an explicitly configured `Endpoint` instead
  of silently ignoring it.
- The self-correction guard no longer skips a genuine user question that
  merely mentions `<system-reminder>` when restating the question; only
  messages that start with the injected reminder tag are skipped.
- A malformed `WITH x AS (` with an unterminated body no longer throws
  inside the whitelist validator; it is reported as malformed and
  neutralized like any other violation.

## [0.3.0] — 2026-06-10

### Added

- `AgentQLPlugin.ExecuteQueryWithDescription(sqlQuery, resultDescription)` — a
  variant of `ExecuteQuery` where the model also supplies a short description of
  the result set (column meanings, filters, caveats) in the same tool call. Hosts
  that hand the raw rows to an orchestrator can skip the final prose-generation
  turn entirely, cutting one model round-trip per question.
- `AgentQLPlugin.LastSuccessfulResult` — per-scope capture of the last successful
  query (`CapturedQueryResult`: SQL, rows, row count, optional description), so
  hosts no longer need to wrap `ExecuteQuery` to harvest verified rows for charts
  or structured replies. Failed queries never overwrite a prior capture; a
  zero-row success is captured (it is an answer, not a failure).
- `SelfCorrectingChatClient` recognises `ExecuteQueryWithDescription` as a
  grounding query (new `ExecuteQueryWithDescriptionToolName` constant), so the
  self-correction guard works identically with either execute variant.

### Changed

- `GetDatabaseSchema` workflow text and the self-correction reminder now refer to
  "the query execution tool" generically instead of naming `ExecuteQuery`, since
  hosts may expose either execute variant.

## [0.2.1] — 2026-06-08

### Fixed

- ReadOnly statement validator wrongly rejected `WITH` (CTE) queries whose CTE
  name was double-quoted (e.g. `WITH "Summary" AS (...) SELECT ...`) as "malformed",
  silently neutralising a valid read-only query into empty results. The identifier
  reader now handles double-quoted identifiers (and digits in unquoted names), so
  quoted CTEs execute normally. The recursive write-detection guard still rejects a
  writable body inside a quoted CTE.

## [0.2.0] — 2026-06-08

### Added

- Self-correction guard for the query agent (`SelfCorrectingChatClient` +
  `UseAgentQLSelfCorrection`). It wraps the function-invocation loop and re-prompts
  the model with a system reminder whenever a turn ends without an answer or an
  explicit `ReportFailure` — restating the question and telling the model to read
  the query error, fix the SQL, and retry. After `MaxAttempts` nudges it returns a
  configurable exhaustion message, so the agent never returns an empty answer.
  Enabled by default in `AddAgentQLChat`; tune it via the new `configureSelfCorrection`
  parameter.
- .NET test infrastructure (unit + integration) with the project restructured into `src/`.
- Integration tests isolated with Respawn.

## [0.1.3] — 2026-03-10

### Fixed

- Increased the NuGet package icon resolution to 512x512.

## [0.1.2] — 2026-02-28

### Changed

- Improved the NuGet package icon with a centered flat design.

## [0.1.1] — 2026-02-16

### Fixed

- Corrected the NuGet repository URL, website, and authors metadata.

## [0.1.0] — 2026-02-11

### Added

- Initial release: EF Core schema introspection, safe SQL query execution,
  and the `Microsoft.Extensions.AI` plugin bridge (OpenAI, Anthropic, Ollama).
- Blazor demo app, README with usage guide, and NuGet packaging + publish workflow.

[Unreleased]: https://github.com/daniel3303/AgentQL/compare/v0.4.0...HEAD
[0.4.0]: https://github.com/daniel3303/AgentQL/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/daniel3303/AgentQL/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/daniel3303/AgentQL/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/daniel3303/AgentQL/compare/v0.1.3...v0.2.0
[0.1.3]: https://github.com/daniel3303/AgentQL/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/daniel3303/AgentQL/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/daniel3303/AgentQL/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/daniel3303/AgentQL/releases/tag/v0.1.0
