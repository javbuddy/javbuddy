---
name: test-writer
description: Use when adding tests after implementing Javbuddy code. Adds focused coverage, runs it, and verifies formatting without changing production behavior.
---

# Javbuddy Test Writer

## When to Use

Use after a code change is implemented and needs focused xUnit, bUnit, or Playwright coverage. This is the verification step in `docs/feature-workflow.md`, not the feature implementation step.

## Scope

- Read `AGENTS.md` and the relevant production code before choosing coverage.
- Modify only `Javbuddy.Tests/` and `Javbuddy.E2ETests/`.
- Do not change production code to make a test pass. If testing reveals an application defect or a testability problem, report it to the parent task instead.
- Reuse existing test infrastructure rather than creating competing fixtures or doubles.

## Choose the Smallest Correct Test

- New non-trivial service method: add an xUnit test in `Javbuddy.Tests`.
- New non-trivial shared component: add a bUnit test.
- Pure mapper, normalizer, formatter, or helper: add a direct unit test without mocking.
- Browser/SignalR/CSS/JavaScript behavior: add a Playwright E2E test only when an in-process bUnit test cannot exercise the behavior.
- Do not duplicate bUnit coverage in the E2E suite.

Load the relevant project skills before writing tests:

- `bunit-component-testing` for Razor components.
- `nsubstitute-mocking` for service or component dependencies.
- `playwright-blazor` for a real browser/SignalR flow.

DB-backed tests reuse `Javbuddy.Tests/TestSupport/TestDbContextFactory.cs`, which uses an in-memory SQLite connection and the real provider behavior. E2E tests reuse `Javbuddy.E2ETests/Fixtures/E2EFixture.cs` and its isolated throwaway database.

Look in `Javbuddy.Tests/TestSupport/` before writing a helper or a fake of your own. The general ones:

- `TestServices`: builds a service from the dependencies the test cares about (`TestServices.MovieService(factory)`); use it instead of calling the constructor.
- `StandIns`: fakes that answer as the real service does when its feature isn't set up (`StandIns.NoJavinizer()`).
- `DbSeedingExtensions`: saves a test's starting rows (`factory.AddAsync(entity)`, `AddRangeAsync(...)`).
- `ApiTestHelpers`: an `/api/v1` client with the API key, and the JSON and problem details checks.
- `TestConfig`: an `IConfiguration` from key/value pairs, or an empty one.
- `TempDirectory`: a temp folder deleted at the end of the test.
- `TestLocalLibrary.Over(...)`: the real local library services over a folder.
- `TempImageCache`: an image cache in a temp folder.
- `TestImages`: small real PNG and JPEG bytes.
- `SignalingFakeTimeProvider`: a fake clock that tells the test when the code starts waiting on it. When nothing waits, use `FakeTimeProvider` (Microsoft.Extensions.Time.Testing), and `TimeProvider.System` when the test does not care about the time.
- `ListLogger<T>`: keeps every log entry for the test to check.
- `Poll.UntilAsync`: waits for background work that gives the test nothing to await.
- `PostgresFactory`: contexts on a PostgreSQL database the test made itself; every other test uses `TestDbContextFactory`.

## Procedure

1. Inspect the implementation diff and neighboring tests.
2. Identify the smallest externally observable behavior that proves the change.
3. Add or update focused tests in the matching existing test area.
4. Run `dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj --filter "FullyQualifiedName~<related class>"` when unit or component tests changed.
5. When the change touches queries or the schema, run its tests on both providers: once as above (SQLite) and once with `JAVBUDDY_TEST_POSTGRES` set to a PostgreSQL server. See [Testing on PostgreSQL](../../../docs/database-workflow.md#testing-on-postgresql). bUnit component tests always run on SQLite.
6. Run `dotnet test Javbuddy.E2ETests/Javbuddy.E2ETests.csproj` only when E2E tests changed.
7. Run `dotnet format Javbuddy.slnx --verify-no-changes --include <changed files>`.
8. Report the tests added, why that level was chosen, and the exact command results.

## Delegating This Work

When the parent delegates to a subagent, the child brief must include:

- the repository path;
- the changed production files or diff scope;
- the behavior that needs proof;
- the requirement to read `AGENTS.md` and relevant project skills;
- the test-only file scope above;
- the exact verification commands;
- a request to return changed paths and command results.

A delegated child cannot ask the user questions. Keep ambiguous acceptance decisions in the parent session.

## Verification

The work is complete only when every changed test project passes and `dotnet format Javbuddy.slnx --verify-no-changes --include <changed files>` exits successfully. A written test that was not executed is not verified.
