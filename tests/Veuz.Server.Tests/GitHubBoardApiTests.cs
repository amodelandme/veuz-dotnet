using System.ComponentModel;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class GitHubBoardApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("github-board");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Live_work_preserves_closed_edges_and_inspects_the_ticket_and_local_checkouts()
    {
        _repo.WriteFile("README.md", "Test");
        _repo.CommitAll("Initial");
        TempGitRepo.RunGit(_repo.RootPath, "switch", "-c", "feature/1010");
        var linked = Path.Combine(_repo.OutsideDirectory, "linked checkout");
        TempGitRepo.RunGit(_repo.RootPath, "worktree", "add", "-b", "feature/101-schema", linked);
        var fakeCli = new FakeCliProcessRunner(responder: invocation =>
            new FakeCliResponse([GetGraphQlQuery(invocation).Contains("subIssuesSummary")
                ? LeadDiscoveryJson : LeadBoardJson]));
        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();
        var board = await client.GetFromJsonAsync<JsonElement>("/api/github/board?liveWork=true",
            TestContext.Current.CancellationToken);

        var ticket = Assert.Single(board.GetProperty("columns").GetProperty("ready").EnumerateArray());
        Assert.Equal(99, Assert.Single(ticket.GetProperty("dependencyNumbers").EnumerateArray()).GetInt32());
        Assert.Equal("POST /tokens", ticket.GetProperty("publicSeam").GetString());
        var items = ticket.GetProperty("criteria").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal("Schema record defined", items[0].GetProperty("text").GetString());
        Assert.True(items[0].GetProperty("completed").GetBoolean());
        Assert.False(items[1].GetProperty("completed").GetBoolean());

        var activeTicket = Assert.Single(board.GetProperty("columns").GetProperty("inProgress").EnumerateArray());
        Assert.Equal("Configure RS256 token generation and verification.\n\nExpose POST /tokens.",
            activeTicket.GetProperty("publicSeam").GetString());
        var criterion = Assert.Single(activeTicket.GetProperty("criteria").EnumerateArray());
        Assert.Equal("Token signs cleanly", criterion.GetProperty("text").GetString());

        var worktrees = board.GetProperty("worktrees").EnumerateArray().ToArray();
        var active = Assert.Single(worktrees, w => w.GetProperty("active").GetBoolean());
        Assert.Equal("feature/1010", active.GetProperty("branch").GetString());
        Assert.Equal(1010, active.GetProperty("issueNumber").GetInt32());
        var match = Assert.Single(worktrees, w => w.GetProperty("issueNumber").GetInt32() == 101);
        Assert.Equal("feature/101-schema", match.GetProperty("branch").GetString());
        Assert.Equal(Path.GetFullPath(linked), Path.GetFullPath(match.GetProperty("path").GetString()!));
        Assert.Empty(_repo.GetStatusPorcelain());
    }

    [Fact]
    public async Task Board_fetches_lead_issue_sub_issues_and_blocking_dependencies_via_gh_and_categorizes_4_columns()
    {
        var fakeCli = new FakeCliProcessRunner(responder: invocation =>
        {
            Assert.Equal("gh", invocation.Executable);
            Assert.Equal(_repo.RootPath, invocation.WorkingDirectory);

            var query = GetGraphQlQuery(invocation);
            if (query.Contains("subIssuesSummary", StringComparison.Ordinal))
            {
                return new FakeCliResponse([LeadDiscoveryJson]);
            }

            if (query.Contains("subIssues(", StringComparison.Ordinal))
            {
                Assert.Contains("number=100", invocation.Arguments);
                return new FakeCliResponse([LeadBoardJson]);
            }

            throw new InvalidOperationException($"Unexpected gh invocation: {string.Join(' ', invocation.Arguments)}");
        });

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("acme/auth-service", body.GetProperty("repository").GetString());

        // Lead Issue banner data
        var lead = body.GetProperty("leadIssue");
        Assert.Equal(100, lead.GetProperty("number").GetInt32());
        Assert.Equal("Token-Based Authentication Service", lead.GetProperty("title").GetString());
        Assert.Equal(5, lead.GetProperty("totalSubIssues").GetInt32());
        Assert.Equal(1, lead.GetProperty("completedSubIssues").GetInt32());
        Assert.Contains("Implement asymmetric RS256 token verification", lead.GetProperty("excerpt").GetString());
        Assert.Equal(["to-spec", "ready-for-agent"], lead.GetProperty("labels").EnumerateArray().Select(l => l.GetString()!).ToArray());

        var leadCriteria = lead.GetProperty("acceptanceCriteria");
        Assert.Equal(3, leadCriteria.GetProperty("total").GetInt32());
        Assert.Equal(1, leadCriteria.GetProperty("completed").GetInt32());

        // Columns: Ready (Frontier), Blocked, In Progress, Done
        var columns = body.GetProperty("columns");

        // #101 is open with only a CLOSED blocker (#99) and a pre-assigned assignee -> stays Ready (Frontier)!
        var ready = columns.GetProperty("ready").EnumerateArray().ToArray();
        var readyTicket = Assert.Single(ready);
        Assert.Equal(101, readyTicket.GetProperty("number").GetInt32());
        Assert.Equal("Define Auth Schema", readyTicket.GetProperty("title").GetString());
        Assert.Equal("ready", readyTicket.GetProperty("column").GetString());
        Assert.Equal(["agent-bot"], readyTicket.GetProperty("assignees").EnumerateArray().Select(a => a.GetString()!).ToArray());
        Assert.Empty(readyTicket.GetProperty("openBlockers").EnumerateArray());
        Assert.Equal(2, readyTicket.GetProperty("acceptanceCriteria").GetProperty("total").GetInt32());
        Assert.Equal(1, readyTicket.GetProperty("acceptanceCriteria").GetProperty("completed").GetInt32());

        // #103 (blocked by #101 open + #99 closed) and #105 (blocked by #103 and #101 open) -> Blocked!
        var blocked = columns.GetProperty("blocked").EnumerateArray().ToArray();
        Assert.Equal(2, blocked.Length);

        var ticket103 = Assert.Single(blocked, t => t.GetProperty("number").GetInt32() == 103);
        Assert.Equal("blocked", ticket103.GetProperty("column").GetString());
        var blockers103 = ticket103.GetProperty("openBlockers").EnumerateArray().Select(b => b.GetProperty("number").GetInt32()).ToArray();
        Assert.Equal([101], blockers103);

        var ticket105 = Assert.Single(blocked, t => t.GetProperty("number").GetInt32() == 105);
        var blockers105 = ticket105.GetProperty("openBlockers").EnumerateArray().Select(b => b.GetProperty("number").GetInt32()).ToArray();
        Assert.Equal([101, 103], blockers105);

        // #102 is open, unblocked, and labeled in-progress -> In Progress!
        var inProgress = columns.GetProperty("inProgress").EnumerateArray().ToArray();
        var activeTicket = Assert.Single(inProgress);
        Assert.Equal(102, activeTicket.GetProperty("number").GetInt32());
        Assert.Equal("in-progress", activeTicket.GetProperty("column").GetString());
        Assert.Equal(["octocat"], activeTicket.GetProperty("assignees").EnumerateArray().Select(a => a.GetString()!).ToArray());

        // #99 is CLOSED even though it had a stale open blocker -> Done with empty openBlockers!
        var done = columns.GetProperty("done").EnumerateArray().ToArray();
        var doneTicket = Assert.Single(done);
        Assert.Equal(99, doneTicket.GetProperty("number").GetInt32());
        Assert.Equal("done", doneTicket.GetProperty("column").GetString());
        Assert.Empty(doneTicket.GetProperty("openBlockers").EnumerateArray());

        // Verify gh ran cleanly via structured arguments (no shell flags) and kept Target Repo clean.
        Assert.Equal(2, fakeCli.Invocations.Count);
        Assert.All(fakeCli.Invocations, inv =>
        {
            Assert.Equal("gh", inv.Executable);
            Assert.Equal("api", inv.Arguments[0]);
            Assert.Equal("graphql", inv.Arguments[1]);
            Assert.Equal("1", inv.EnvironmentVariables["GH_PROMPT_DISABLED"]);
        });
        Assert.Empty(_repo.GetStatusPorcelain().Trim());
    }

    [Fact]
    public async Task Board_supports_explicit_leadIssue_and_aggregated_acceptance_criteria()
    {
        var fakeCli = new FakeCliProcessRunner(responder: invocation =>
        {
            var query = GetGraphQlQuery(invocation);
            if (query.Contains("subIssuesSummary", StringComparison.Ordinal))
            {
                return new FakeCliResponse([LeadDiscoveryJson]);
            }

            Assert.Contains("number=200", invocation.Arguments);
            return new FakeCliResponse([ExplicitLeadWithInProgressLabelJson]);
        });

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/github/board?leadIssue=200", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        var lead = body.GetProperty("leadIssue");
        Assert.Equal(200, lead.GetProperty("number").GetInt32());
        // Lead body has no checkboxes, so counts aggregate from sub-issues (3 total, 1 completed).
        Assert.Equal(3, lead.GetProperty("acceptanceCriteria").GetProperty("total").GetInt32());
        Assert.Equal(1, lead.GetProperty("acceptanceCriteria").GetProperty("completed").GetInt32());

        var inProgress = body.GetProperty("columns").GetProperty("inProgress").EnumerateArray().ToArray();
        var active = Assert.Single(inProgress);
        Assert.Equal(201, active.GetProperty("number").GetInt32());

        var candidates = body.GetProperty("leadCandidates").EnumerateArray().Select(c => c.GetProperty("number").GetInt32()).ToArray();
        Assert.Contains(200, candidates);
        Assert.Contains(100, candidates);
    }

    [Fact]
    public async Task Board_paginates_lead_discovery_and_sub_issues_when_hasNextPage_is_true()
    {
        var fakeCli = new FakeCliProcessRunner(responder: invocation =>
        {
            var query = GetGraphQlQuery(invocation);
            if (query.Contains("subIssuesSummary", StringComparison.Ordinal))
            {
                return invocation.Arguments.Contains("cursor=DISCOVERY_CURSOR_1")
                    ? new FakeCliResponse([LeadDiscoveryJson])
                    : new FakeCliResponse([LeadDiscoveryPage1WithoutLeadJson]);
            }

            if (invocation.Arguments.Contains("cursor=CURSOR_PAGE_1"))
            {
                return new FakeCliResponse([LeadBoardPage2Json]);
            }

            return new FakeCliResponse([LeadBoardPage1Json]);
        });

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        // 2 discovery pages + 2 sub-issue pages
        Assert.Equal(4, fakeCli.Invocations.Count);
        Assert.Equal(100, body.GetProperty("leadIssue").GetProperty("number").GetInt32());
        var readyNumbers = body.GetProperty("columns").GetProperty("ready").EnumerateArray().Select(t => t.GetProperty("number").GetInt32()).ToArray();
        Assert.Equal([101, 102], readyNumbers);
    }

    [Fact]
    public async Task Board_returns_empty_state_when_repo_has_no_lead_issue_with_sub_issues()
    {
        var fakeCli = new FakeCliProcessRunner(responder: _ => new FakeCliResponse([NoLeadIssuesJson]));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.Equal("acme/empty-repo", body.GetProperty("repository").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("leadIssue").ValueKind);
        Assert.Empty(body.GetProperty("leadCandidates").EnumerateArray());
        Assert.Single(fakeCli.Invocations);
    }

    [Fact]
    public async Task Board_rejects_non_positive_leadIssue_without_invoking_gh()
    {
        var fakeCli = new FakeCliProcessRunner();

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/github/board?leadIssue=0", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(fakeCli.Invocations);
    }

    [Fact]
    public async Task Board_returns_404_when_requested_leadIssue_does_not_exist()
    {
        var fakeCli = new FakeCliProcessRunner(responder: invocation =>
        {
            var query = GetGraphQlQuery(invocation);
            return query.Contains("subIssuesSummary", StringComparison.Ordinal)
                ? new FakeCliResponse([LeadDiscoveryJson])
                : new FakeCliResponse([MissingIssueJson]);
        });

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/github/board?leadIssue=999", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Contains("999", problem.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Board_maps_unauthenticated_no_remote_and_missing_gh_errors_to_problem_details()
    {
        // 1. Unauthenticated gh
        await using (var unauthFactory = CreateFactory(new FakeCliProcessRunner(
            responder: _ => new FakeCliResponse([], Stderr: "To get started with GitHub CLI, please run: gh auth login", ExitCode: 4))))
        {
            using var client = unauthFactory.CreateClient();
            using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Contains("not authenticated", problem.GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        // 2. Repo without GitHub remote
        await using (var noRemoteFactory = CreateFactory(new FakeCliProcessRunner(
            responder: _ => new FakeCliResponse([], Stderr: "none of the git remotes configured for this repository point to a known GitHub host", ExitCode: 1))))
        {
            using var client = noRemoteFactory.CreateClient();
            using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Contains("GitHub repository", problem.GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        // 3. gh binary missing from PATH
        await using (var missingGhFactory = CreateFactory(new FakeCliProcessRunner(
            responder: _ => new FakeCliResponse([], StartException: new Win32Exception("No such file or directory")))))
        {
            using var client = missingGhFactory.CreateClient();
            using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Contains("not available", problem.GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Board_returns_404_when_no_Target_Repo_is_open()
    {
        var nonGitDir = Path.Combine(Path.GetTempPath(), "veuz-no-repo-board", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(nonGitDir);
        try
        {
            var fakeCli = new FakeCliProcessRunner();
            await using var factory = new VeuzServerFactory(nonGitDir, configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
            using var client = factory.CreateClient();

            using var response = await client.GetAsync("/api/github/board", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Empty(fakeCli.Invocations);
        }
        finally
        {
            Directory.Delete(nonGitDir, recursive: true);
        }
    }

    private VeuzServerFactory CreateFactory(ICliProcessRunner fakeCli) =>
        new(_repo.RootPath, configureServices: services =>
        {
            services.RemoveAll<ICliProcessRunner>();
            services.AddSingleton(fakeCli);
        });

    private static string GetGraphQlQuery(CliProcessInvocation invocation)
    {
        for (var i = 0; i < invocation.Arguments.Count; i++)
        {
            if (invocation.Arguments[i].StartsWith("query=", StringComparison.Ordinal))
            {
                return invocation.Arguments[i];
            }
        }

        return string.Empty;
    }

    private const string LeadDiscoveryPage1WithoutLeadJson = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issues": {
                "pageInfo": { "hasNextPage": true, "endCursor": "DISCOVERY_CURSOR_1" },
                "nodes": [
                  {
                    "number": 500,
                    "title": "Recent standalone issue",
                    "state": "OPEN",
                    "url": "https://github.com/acme/auth-service/issues/500",
                    "subIssuesSummary": { "total": 0, "completed": 0 }
                  }
                ]
              }
            }
          }
        }
        """;

    private const string LeadDiscoveryJson = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issues": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "number": 100,
                    "title": "Token-Based Authentication Service",
                    "state": "OPEN",
                    "url": "https://github.com/acme/auth-service/issues/100",
                    "subIssuesSummary": { "total": 5, "completed": 1 }
                  },
                  {
                    "number": 101,
                    "title": "Define Auth Schema",
                    "state": "OPEN",
                    "url": "https://github.com/acme/auth-service/issues/101",
                    "subIssuesSummary": { "total": 0, "completed": 0 }
                  }
                ]
              }
            }
          }
        }
        """;

    private const string LeadBoardJson = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issue": {
                "number": 100,
                "title": "Token-Based Authentication Service",
                "state": "OPEN",
                "url": "https://github.com/acme/auth-service/issues/100",
                "body": "## Overview\n\nImplement asymmetric RS256 token verification, Redis caching, and role permissions.\n\n## Acceptance criteria\n- [x] ADR-004 approved\n- [ ] RS256 verification passing\n- [ ] Integration tests green",
                "labels": {
                  "nodes": [
                    { "name": "to-spec" },
                    { "name": "ready-for-agent" }
                  ]
                },
                "subIssues": {
                  "totalCount": 5,
                  "pageInfo": { "hasNextPage": false, "endCursor": null },
                  "nodes": [
                    {
                      "number": 99,
                      "title": "Bootstrap Auth Project",
                      "state": "CLOSED",
                      "url": "https://github.com/acme/auth-service/issues/99",
                      "body": "Initial scaffold.\n- [x] Solution builds",
                      "labels": { "nodes": [{ "name": "tracer-bullet" }] },
                      "assignees": { "nodes": [] },
                      "blockedBy": {
                        "nodes": [
                          { "number": 88, "title": "Stale open dependency", "state": "OPEN", "url": "https://github.com/acme/auth-service/issues/88" }
                        ]
                      }
                    },
                    {
                      "number": 101,
                      "title": "Define Auth Schema",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/101",
                      "body": "## Parent\n\nToken-Based Authentication Service (#100)\n\n## What to build\n\nDefine token payload, user schema, and database migration boundary.\n\n## Public Seam / Boundary\nPOST /tokens\n\n## Acceptance criteria\n- [x] Schema record defined\n- [ ] Migration tests green",
                      "labels": { "nodes": [{ "name": "tracer-bullet" }, { "name": "ready-for-agent" }] },
                      "assignees": { "nodes": [{ "login": "agent-bot" }] },
                      "blockedBy": {
                        "nodes": [
                          { "number": 103, "title": "External", "state": "CLOSED", "url": "https://github.com/acme/other/issues/103" },
                          { "number": 99, "title": "Bootstrap Auth Project", "state": "CLOSED", "url": "https://github.com/acme/auth-service/issues/99" }
                        ]
                      }
                    },
                    {
                      "number": 102,
                      "title": "JWT Core Setup",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/102",
                      "body": "## What to build\nConfigure RS256 token generation and verification.\n\nExpose POST /tokens.\n## Acceptance Criteria\n- [ ] Token signs cleanly\n## Implementation notes\n- [ ] Local reminder",
                      "labels": { "nodes": [{ "name": "tracer-bullet" }, { "name": "in-progress" }] },
                      "assignees": { "nodes": [{ "login": "octocat" }] },
                      "blockedBy": { "nodes": [] }
                    },
                    {
                      "number": 103,
                      "title": "DB Migration",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/103",
                      "body": "Create migration scripts for auth_tokens.",
                      "labels": { "nodes": [] },
                      "assignees": { "nodes": [] },
                      "blockedBy": {
                        "nodes": [
                          { "number": 101, "title": "Define Auth Schema", "state": "OPEN", "url": "https://github.com/acme/auth-service/issues/101" },
                          { "number": 99, "title": "Bootstrap Auth Project", "state": "CLOSED", "url": "https://github.com/acme/auth-service/issues/99" }
                        ]
                      }
                    },
                    {
                      "number": 105,
                      "title": "Posting Service",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/105",
                      "body": "Integrate posting queue boundary with decoded token payload.",
                      "labels": { "nodes": [] },
                      "assignees": { "nodes": [] },
                      "blockedBy": {
                        "nodes": [
                          { "number": 103, "title": "DB Migration", "state": "OPEN", "url": "https://github.com/acme/auth-service/issues/103" },
                          { "number": 101, "title": "Define Auth Schema", "state": "OPEN", "url": "https://github.com/acme/auth-service/issues/101" }
                        ]
                      }
                    }
                  ]
                }
              }
            }
          }
        }
        """;

    private const string ExplicitLeadWithInProgressLabelJson = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issue": {
                "number": 200,
                "title": "Observability Rollout",
                "state": "OPEN",
                "url": "https://github.com/acme/auth-service/issues/200",
                "body": "Add structured OpenTelemetry traces across all HTTP endpoints.",
                "labels": { "nodes": [] },
                "subIssues": {
                  "totalCount": 2,
                  "pageInfo": { "hasNextPage": false, "endCursor": null },
                  "nodes": [
                    {
                      "number": 201,
                      "title": "Instrument API pipeline",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/201",
                      "body": "Wire tracing middleware.\n- [x] Middleware added\n- [ ] Traces verified",
                      "labels": { "nodes": [{ "name": "in-progress" }] },
                      "assignees": { "nodes": [] },
                      "blockedBy": { "nodes": [] }
                    },
                    {
                      "number": 202,
                      "title": "Export metrics",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/202",
                      "body": "Export OTLP metrics.\n- [ ] Dashboard wired",
                      "labels": { "nodes": [] },
                      "assignees": { "nodes": [] },
                      "blockedBy": { "nodes": [] }
                    }
                  ]
                }
              }
            }
          }
        }
        """;

    private const string LeadBoardPage1Json = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issue": {
                "number": 100,
                "title": "Token-Based Authentication Service",
                "state": "OPEN",
                "url": "https://github.com/acme/auth-service/issues/100",
                "body": "Epic body.",
                "labels": { "nodes": [] },
                "subIssues": {
                  "totalCount": 2,
                  "pageInfo": { "hasNextPage": true, "endCursor": "CURSOR_PAGE_1" },
                  "nodes": [
                    {
                      "number": 101,
                      "title": "First page ticket",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/101",
                      "body": "Page 1 body.",
                      "labels": { "nodes": [] },
                      "assignees": { "nodes": [] },
                      "blockedBy": { "nodes": [] }
                    }
                  ]
                }
              }
            }
          }
        }
        """;

    private const string LeadBoardPage2Json = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issue": {
                "number": 100,
                "title": "Token-Based Authentication Service",
                "state": "OPEN",
                "url": "https://github.com/acme/auth-service/issues/100",
                "body": "Epic body.",
                "labels": { "nodes": [] },
                "subIssues": {
                  "totalCount": 2,
                  "pageInfo": { "hasNextPage": false, "endCursor": null },
                  "nodes": [
                    {
                      "number": 102,
                      "title": "Second page ticket",
                      "state": "OPEN",
                      "url": "https://github.com/acme/auth-service/issues/102",
                      "body": "Page 2 body.",
                      "labels": { "nodes": [] },
                      "assignees": { "nodes": [] },
                      "blockedBy": { "nodes": [] }
                    }
                  ]
                }
              }
            }
          }
        }
        """;

    private const string NoLeadIssuesJson = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/empty-repo",
              "issues": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "number": 5,
                    "title": "Standalone bug",
                    "state": "OPEN",
                    "url": "https://github.com/acme/empty-repo/issues/5",
                    "subIssuesSummary": { "total": 0, "completed": 0 }
                  }
                ]
              }
            }
          }
        }
        """;

    private const string MissingIssueJson = """
        {
          "data": {
            "repository": {
              "nameWithOwner": "acme/auth-service",
              "issue": null
            }
          },
          "errors": [
            {
              "type": "NOT_FOUND",
              "message": "Could not resolve to an Issue with the number of 999."
            }
          ]
        }
        """;
}
