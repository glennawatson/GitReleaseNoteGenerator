// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using GitReleaseNoteGenerator.Infrastructure;

namespace GitReleaseNoteGenerator.Tests.Infrastructure;

/// <summary>Tests for <see cref="GitHubActionEnvironment"/>. These mutate process environment variables and must not run in parallel.</summary>
[NotInParallel]
public class GitHubActionEnvironmentTests
{
    /// <summary>The GITHUB_REPOSITORY environment variable name.</summary>
    private const string RepositoryEnv = "GITHUB_REPOSITORY";

    /// <summary>A sample "owner/repo" slug.</summary>
    private const string RepoSlug = "octocat/Hello-World";

    /// <summary>Tests that the token is read from GITHUB_TOKEN.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task TokenWhenSetReturnsValue()
    {
        var token = WithEnv("GITHUB_TOKEN", "ghp_example", static () => GitHubActionEnvironment.Token);

        await Assert.That(token).IsEqualTo("ghp_example");
    }

    /// <summary>Tests that the owner is parsed from the "owner/repo" slug.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task RepositoryOwnerWithOwnerSlashRepoReturnsOwner()
    {
        var owner = WithEnv(RepositoryEnv, RepoSlug, static () => GitHubActionEnvironment.RepositoryOwner);

        await Assert.That(owner).IsEqualTo("octocat");
    }

    /// <summary>Tests that the repository name is parsed from the "owner/repo" slug.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task RepositoryNameWithOwnerSlashRepoReturnsName()
    {
        var name = WithEnv(RepositoryEnv, RepoSlug, static () => GitHubActionEnvironment.RepositoryName);

        await Assert.That(name).IsEqualTo("Hello-World");
    }

    /// <summary>Tests that an unset GITHUB_REPOSITORY yields a null owner.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task RepositoryOwnerWhenUnsetReturnsNull()
    {
        var owner = WithEnv(RepositoryEnv, null, static () => GitHubActionEnvironment.RepositoryOwner);

        await Assert.That(owner).IsNull();
    }

    /// <summary>Tests that a slug without a slash yields a null repository name.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task RepositoryNameWithoutSlashReturnsNull()
    {
        var name = WithEnv(RepositoryEnv, "noslash", static () => GitHubActionEnvironment.RepositoryName);

        await Assert.That(name).IsNull();
    }

    /// <summary>Tests that the output file path is read from GITHUB_OUTPUT.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task OutputFileWhenSetReturnsValue()
    {
        const string outputPath = "github_output_path";
        var outputFile = WithEnv("GITHUB_OUTPUT", outputPath, static () => GitHubActionEnvironment.OutputFile);

        await Assert.That(outputFile).IsEqualTo(outputPath);
    }

    /// <summary>Sets an environment variable for the duration of <paramref name="read"/>, then restores it.</summary>
    /// <param name="name">The environment variable name.</param>
    /// <param name="value">The temporary value (null to unset).</param>
    /// <param name="read">The accessor to evaluate while the variable is set.</param>
    /// <returns>The value returned by <paramref name="read"/>.</returns>
    private static string? WithEnv(string name, string? value, Func<string?> read)
    {
        var original = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, value);
            return read();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, original);
        }
    }
}
