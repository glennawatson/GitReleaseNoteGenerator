// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using GitReleaseNoteGenerator.Models;
using GitReleaseNoteGenerator.Services;

namespace GitReleaseNoteGenerator.Tests.Services;

/// <summary>Tests for the format release notes.</summary>
public class ReleaseNoteFormatterTests
{
    /// <summary>The repository owner login used in the formatter calls.</summary>
    private const string Owner = "owner";

    /// <summary>The repository name used in the formatter calls.</summary>
    private const string Repo = "repo";

    /// <summary>The full changelog URL used in the formatter calls.</summary>
    private const string ChangelogUrl = "https://github.com/owner/repo/compare/v1.0...v2.0";

    /// <summary>Tests that the output contains the What's Changed header.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesContainsWhatsChangedHeader()
    {
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase);
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains("What's Changed");
    }

    /// <summary>Tests that the output contains the full changelog link.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesContainsFullChangelogLink()
    {
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase);
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains($"**Full Changelog**: {ChangelogUrl}");
    }

    /// <summary>Tests that grouped commits appear under the correct category heading.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesWithCommitsShowsCategoryHeadings()
    {
        var commit = CreateCommit("feat: new thing", "abc123");
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase) { { "Features", [commit] } };

        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer) { ContributorIdentity.ForLogin("testuser") };
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains("Features");
        await Assert.That(result).Contains("owner/repo@abc123");
    }

    /// <summary>Tests that new contributors are listed separately.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesWithNewAuthorsShowsNewContributors()
    {
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase);
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer) { ContributorIdentity.ForLogin("newuser") };
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer) { ContributorIdentity.ForLogin("newuser") };

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains("New contributors since the last release");
        await Assert.That(result).Contains("@newuser");
    }

    /// <summary>
    /// Tests that bot contributors are listed separately, with their brackets escaped and no
    /// @mention. A raw "@dependabot[bot]" is mangled by Markdown into an "@dependabot" mention —
    /// which resolves to an unrelated human account — followed by a stray link.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesWithBotAuthorsShowsBotSection()
    {
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase);
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer) { ContributorIdentity.ForLogin("octocat"), ContributorIdentity.ForLogin("dependabot[bot]") };
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains("Automated services that contributed");
        await Assert.That(result).Contains(@"dependabot\[bot\]");
        await Assert.That(result).DoesNotContain("@dependabot");
        await Assert.That(result).Contains("Thanks to all the contributors");
        await Assert.That(result).Contains("@octocat");
    }

    /// <summary>
    /// Tests that a contributor whose identifier is a display name rather than a GitHub login is
    /// attributed as plain text, since an @mention built from it could never resolve to an account.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesWithUnresolvedDisplayNameDoesNotMentionIt()
    {
        const string DisplayName = "Tést Üser dé Éxample";
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase);
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer) { ContributorIdentity.ForDisplayName(DisplayName), ContributorIdentity.ForLogin("octocat") };
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains(DisplayName);
        await Assert.That(result).DoesNotContain($"@{DisplayName}");
        await Assert.That(result).Contains("@octocat");
    }

    /// <summary>Tests that the Contributions section is always present.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesAlwaysContainsContributionsSection()
    {
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase);
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains("Contributions");
    }

    /// <summary>Tests that a category outside the known map is rendered as its own custom section.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task FormatReleaseNotesWithUnknownCategoryRendersCustomSection()
    {
        var commit = CreateCommit("custom: thing", "def456");
        var grouped = new Dictionary<string, List<GitHubCommit>>(StringComparer.OrdinalIgnoreCase) { { "Custom Category", [commit] } };
        var allAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);
        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);

        var result = ReleaseNoteGenerator.FormatReleaseNotes(
            Owner,
            Repo,
            ChangelogUrl,
            allAuthors,
            newAuthors,
            grouped);

        await Assert.That(result).Contains("Custom Category");
        await Assert.That(result).Contains("owner/repo@def456");
    }

    /// <summary>Creates a test <see cref="GitHubCommit"/> with the specified message and SHA.</summary>
    /// <param name="message">The commit message.</param>
    /// <param name="sha">The commit SHA hash.</param>
    /// <returns>A configured <see cref="GitHubCommit"/> for testing.</returns>
    private static GitHubCommit CreateCommit(string message, string sha) =>
        new(sha, new GitCommitDetail(message, Author: null, Committer: null), Author: null, Committer: null);
}
