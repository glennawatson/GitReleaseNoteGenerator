// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Net;

using GitReleaseNoteGenerator.Commands;
using GitReleaseNoteGenerator.Services;
using GitReleaseNoteGenerator.Tests.Fakes;

namespace GitReleaseNoteGenerator.Tests.Commands;

/// <summary>
/// End-to-end tests for <see cref="GenerateCommand"/> that invoke the parsed command and assert
/// on the exit code (and, for the happy path, the written output file). These mutate global state
/// (environment variables, exit code, the client-factory seam) and must not run in parallel.
/// </summary>
[NotInParallel]
public class GenerateCommandTests
{
    /// <summary>The --token option name.</summary>
    private const string TokenArg = "--token";

    /// <summary>The --owner option name.</summary>
    private const string OwnerArg = "--owner";

    /// <summary>The --repo option name.</summary>
    private const string RepoArg = "--repo";

    /// <summary>The token argument value.</summary>
    private const string Token = "ghp_example";

    /// <summary>The owner argument value.</summary>
    private const string Owner = "owner";

    /// <summary>The repository argument value.</summary>
    private const string Repo = "repo";

    /// <summary>The --release-version option name.</summary>
    private const string VersionArg = "--release-version";

    /// <summary>The release version argument value.</summary>
    private const string Version = "v9.9.9";

    /// <summary>The GITHUB_TOKEN environment variable name.</summary>
    private const string TokenEnv = "GITHUB_TOKEN";

    /// <summary>The GITHUB_REPOSITORY environment variable name.</summary>
    private const string RepositoryEnv = "GITHUB_REPOSITORY";

    /// <summary>The GITHUB_OUTPUT environment variable name.</summary>
    private const string OutputEnv = "GITHUB_OUTPUT";

    /// <summary>A repository payload whose default branch is "main".</summary>
    private const string RepoJson = """
        { "id": 1, "name": "repo", "full_name": "owner/repo", "default_branch": "main", "owner": { "login": "owner", "id": 1 } }
        """;

    /// <summary>A single feature commit authored by login "janedev".</summary>
    private const string CommitJson = """
        {
          "sha": "abc1234",
          "commit": {
            "message": "feat: a shiny new feature",
            "author": { "name": "Jane Dev", "email": "jane@example.com", "date": "2020-01-01T00:00:00Z" },
            "committer": { "name": "Jane Dev", "email": "jane@example.com", "date": "2020-01-01T00:00:00Z" }
          },
          "author": { "login": "janedev", "id": 7 },
          "committer": { "login": "janedev", "id": 7 },
          "parents": []
        }
        """;

    /// <summary>Tests that a missing token sets a non-zero exit code.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task InvokeWithMissingTokenExits()
    {
        var exitCode = await RunAsync([], token: null, repository: null, clientFactory: null);

        await Assert.That(exitCode).IsEqualTo(1);
    }

    /// <summary>Tests that a missing repository (token present) sets a non-zero exit code.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task InvokeWithMissingRepositoryExits()
    {
        var exitCode = await RunAsync([TokenArg, Token], token: null, repository: null, clientFactory: null);

        await Assert.That(exitCode).IsEqualTo(1);
    }

    /// <summary>Tests that a missing release version (token and repository present) sets a non-zero exit code.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task InvokeWithMissingVersionExits()
    {
        var exitCode = await RunAsync([TokenArg, Token, OwnerArg, Owner, RepoArg, Repo], token: null, repository: null, clientFactory: null);

        await Assert.That(exitCode).IsEqualTo(1);
    }

    /// <summary>Tests the full happy path: a valid invocation writes release notes to the output file.</summary>
    /// <param name="useStream">Whether to select a release stream and exact tag.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InvokeWithValidArgumentsWritesReleaseNotes(bool useStream)
    {
        var handler = HappyPathHandler();
        var outputFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        string[] streamArguments = useStream ? ["--tag-prefix", "binding-v", "--release-tag", "binding-v9.9.9", "--head-ref", "built-sha"] : [];
        try
        {
            var exitCode = await RunAsync(
                [TokenArg, Token, OwnerArg, Owner, RepoArg, Repo, VersionArg, Version, "--output-file", outputFile, .. streamArguments],
                token: null,
                repository: null,
                clientFactory: token => GitHubClientFactory.Create(token, handler));

            await Assert.That(exitCode).IsEqualTo(0);

            var notes = await File.ReadAllTextAsync(outputFile);
            await Assert.That(notes).Contains("What's Changed");
            await Assert.That(notes).Contains("@janedev");
            await Assert.That(notes).Contains(useStream ? "commits/binding-v9.9.9" : "commits/v9.9.9");
        }
        finally
        {
            if (File.Exists(outputFile))
            {
                File.Delete(outputFile);
            }
        }
    }

    /// <summary>Tests that the happy path also writes to the GITHUB_OUTPUT file when requested.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task InvokeWithGitHubOutputWritesToOutputFile()
    {
        var handler = HappyPathHandler();
        var githubOutput = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var originalGithubOutput = Environment.GetEnvironmentVariable(OutputEnv);
        try
        {
            await File.WriteAllTextAsync(githubOutput, string.Empty);
            Environment.SetEnvironmentVariable(OutputEnv, githubOutput);

            var exitCode = await RunAsync(
                [TokenArg, Token, OwnerArg, Owner, RepoArg, Repo, VersionArg, Version, "--github-output"],
                token: null,
                repository: null,
                clientFactory: token => GitHubClientFactory.Create(token, handler));

            await Assert.That(exitCode).IsEqualTo(0);

            var written = await File.ReadAllTextAsync(githubOutput);
            await Assert.That(written).Contains("changelog<<");
        }
        finally
        {
            Environment.SetEnvironmentVariable(OutputEnv, originalGithubOutput);
            if (File.Exists(githubOutput))
            {
                File.Delete(githubOutput);
            }
        }
    }

    /// <summary>Tests that an API failure is caught and surfaced as a non-zero exit code.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task InvokeWhenApiFailsExits()
    {
        var handler = new FakeHttpMessageHandler(static _ => (HttpStatusCode.Unauthorized, """{ "message": "Bad credentials" }"""));

        var exitCode = await RunAsync(
            [TokenArg, Token, OwnerArg, Owner, RepoArg, Repo, VersionArg, Version],
            token: null,
            repository: null,
            clientFactory: token => GitHubClientFactory.Create(token, handler));

        await Assert.That(exitCode).IsEqualTo(1);
    }

    /// <summary>Builds a fake handler that serves the no-release (all-history) happy path with one commit.</summary>
    /// <returns>The configured fake handler.</returns>
    private static FakeHttpMessageHandler HappyPathHandler() =>
        new(static req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == $"/repos/{Owner}/{Repo}")
            {
                return (HttpStatusCode.OK, RepoJson);
            }

            if (path.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return (HttpStatusCode.NotFound, """{ "message": "Not Found" }""");
            }

            if (path.EndsWith("/commits", StringComparison.Ordinal))
            {
                return IsBeyondFirstPage(req.RequestUri!.Query)
                    ? (HttpStatusCode.OK, "[]")
                    : (HttpStatusCode.OK, $"[{CommitJson}]");
            }

            return (HttpStatusCode.OK, "[]");
        });

    /// <summary>Determines whether a request query targets a page beyond the first.</summary>
    /// <param name="query">The request query string (including the leading '?').</param>
    /// <returns>True if a "page" parameter greater than 1 is requested; otherwise, false.</returns>
    private static bool IsBeyondFirstPage(string query)
    {
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            if (part.StartsWith("page=", StringComparison.Ordinal))
            {
                return part["page=".Length..] != "1";
            }
        }

        return false;
    }

    /// <summary>
    /// Invokes the command with the given arguments while isolating global state (environment
    /// variables, exit code, and the client-factory seam), restoring it afterwards.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="token">The value for the GITHUB_TOKEN environment variable (null to unset).</param>
    /// <param name="repository">The value for the GITHUB_REPOSITORY environment variable (null to unset).</param>
    /// <param name="clientFactory">An optional client-factory override.</param>
    /// <returns>The resulting process exit code.</returns>
    private static async Task<int> RunAsync(
        string[] args,
        string? token,
        string? repository,
        Func<string, IGitHubApi>? clientFactory)
    {
        var originalToken = Environment.GetEnvironmentVariable(TokenEnv);
        var originalRepository = Environment.GetEnvironmentVariable(RepositoryEnv);
        var originalFactory = GenerateCommand.ClientFactory;
        var originalExitCode = Environment.ExitCode;
        try
        {
            Environment.SetEnvironmentVariable(TokenEnv, token);
            Environment.SetEnvironmentVariable(RepositoryEnv, repository);
            Environment.ExitCode = 0;

            if (clientFactory is not null)
            {
                GenerateCommand.ClientFactory = clientFactory;
            }

            await GenerateCommand.Create().Parse(args).InvokeAsync();

            return Environment.ExitCode;
        }
        finally
        {
            Environment.SetEnvironmentVariable(TokenEnv, originalToken);
            Environment.SetEnvironmentVariable(RepositoryEnv, originalRepository);
            GenerateCommand.ClientFactory = originalFactory;
            Environment.ExitCode = originalExitCode;
        }
    }
}
