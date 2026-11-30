// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

using GitReleaseNoteGenerator.Infrastructure;
using GitReleaseNoteGenerator.Models;

using Microsoft.Extensions.Logging;

using Refit;

namespace GitReleaseNoteGenerator.Services;

/// <summary>
/// Generates release notes by comparing a base ref (typically a tag from the latest release)
/// with a head ref (typically the default branch) using the GitHub Compare API.
/// </summary>
[System.Diagnostics.DebuggerDisplay("ReleaseNoteGenerator: {_api}")]
public sealed partial class ReleaseNoteGenerator
{
    /// <summary>
    /// The maximum number of pages to fetch when collecting historical authors.
    /// Prevents infinite pagination on very large repositories.
    /// </summary>
    private const int MaxPaginationPages = 500;

    /// <summary>The number of commits requested per page (the GitHub maximum).</summary>
    private const int CommitsPageSize = 100;

    /// <summary>The fallback head ref used when neither an explicit head ref nor a repository default branch is available.</summary>
    private const string DefaultHeadRef = "HEAD";

    /// <summary>The authenticated GitHub API client.</summary>
    private readonly IGitHubApi _api;

    /// <summary>The logger for status and diagnostic messages.</summary>
    private readonly ILogger _logger;

    /// <summary>Retries failed API calls.</summary>
    private readonly RetryHandler _retry;

    /// <summary>Resolves commit contributors to canonical GitHub logins to avoid duplicate attribution.</summary>
    private readonly AuthorResolver _authorResolver;

    /// <summary>Initializes a new instance of the <see cref="ReleaseNoteGenerator"/> class.</summary>
    /// <param name="api">An authenticated GitHub API client.</param>
    /// <param name="logger">Logger for status messages.</param>
    public ReleaseNoteGenerator(IGitHubApi api, ILogger logger)
    {
        _api = api;
        _logger = logger;
        _retry = new(logger);
        _authorResolver = new(api, logger);
    }

    /// <summary>Generates release notes for the specified repository.</summary>
    /// <param name="owner">Repository owner.</param>
    /// <param name="repoName">Repository name.</param>
    /// <param name="version">The version string for the release.</param>
    /// <param name="baseRef">Optional base ref (tag) to compare from. If null, uses the latest release tag.</param>
    /// <param name="headRef">Optional head ref (branch) to compare to. If null, uses the default branch.</param>
    /// <returns>The generated release notes in Markdown format.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<string> GenerateAsync(
        string owner,
        string repoName,
        string version,
        string? baseRef,
        string? headRef) =>
        GenerateAsync(owner, repoName, version, baseRef, headRef, new(), CancellationToken.None);

    /// <summary>Generates release notes with an optional tag prefix and exact release tag.</summary>
    /// <param name="owner">Repository owner.</param>
    /// <param name="repoName">Repository name.</param>
    /// <param name="version">The version string for the release.</param>
    /// <param name="baseRef">An explicit base ref that overrides stream selection.</param>
    /// <param name="headRef">The built commit or comparison head, or null for the default branch.</param>
    /// <param name="stream">The stream prefix and optional exact new release tag.</param>
    /// <param name="cancellationToken">A token that cancels release discovery.</param>
    /// <returns>The generated release notes in Markdown format.</returns>
    public async Task<string> GenerateAsync(
        string owner,
        string repoName,
        string version,
        string? baseRef,
        string? headRef,
        ReleaseStreamOptions stream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        LogGenerating(owner, repoName, version);

        var repo = await _retry.ExecuteAsync(
            static async (state, _) => await state.Api
                .GetRepositoryAsync(state.Owner, state.RepoName)
                .ConfigureAwait(false),
            (Api: _api, Owner: owner, RepoName: repoName),
            cancellationToken).ConfigureAwait(false);

        var releaseTag = stream.ResolveReleaseTag(version, null);
        var resolvedBaseRef = await ResolveBaseRefAsync(owner, repoName, baseRef, stream.TagPrefix, releaseTag, cancellationToken).ConfigureAwait(false);
        var resolvedHeadRef = headRef ?? repo.DefaultBranch ?? DefaultHeadRef;

        LogComparing(resolvedBaseRef ?? "(all history)", resolvedHeadRef);

        var commits = await GetCommitsAsync(owner, repoName, resolvedBaseRef, resolvedHeadRef).ConfigureAwait(false);

        LogCommitCount(commits.Count);

        var authorsAfterRelease = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);
        var resolvedAuthorsByCommit =
            new Dictionary<string, IReadOnlyCollection<ContributorIdentity>>(StringComparer.Ordinal);
        foreach (var commit in commits)
        {
            var resolved = await _authorResolver.GetResolvedAuthorsAsync(commit).ConfigureAwait(false);
            authorsAfterRelease.UnionWith(resolved);
            resolvedAuthorsByCommit[commit.Sha ?? string.Empty] = resolved;
        }

        var authorsBeforeRelease = await GetAllAuthorsReachableFromRefAsync(owner, repoName, resolvedBaseRef)
            .ConfigureAwait(false);

        var newAuthors = new SortedSet<ContributorIdentity>(ContributorIdentity.ValueComparer);
        foreach (var author in authorsAfterRelease)
        {
            if (!authorsBeforeRelease.Contains(author.Value))
            {
                _ = newAuthors.Add(author);
            }
        }

        var groupedCommits = CommitCategorizer.GroupByCategory(commits);

        var headTag = stream.ResolveReleaseTag(version, resolvedBaseRef);

        var fullChangelogUrl = !string.IsNullOrEmpty(resolvedBaseRef)
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"https://github.com/{owner}/{repoName}/compare/{resolvedBaseRef}...{headTag}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"https://github.com/{owner}/{repoName}/commits/{headTag}");

        return FormatReleaseNotes(
            owner,
            repoName,
            fullChangelogUrl,
            authorsAfterRelease,
            newAuthors,
            groupedCommits,
            resolvedAuthorsByCommit);
    }

    /// <summary>
    /// Aligns the release version with the base ref's tag-prefix convention so the generated
    /// changelog link points at a tag that actually exists. Version tools (nbgv, MinVer, and the
    /// like) typically emit a bare semantic version such as "10.0.0", while a repository's tags —
    /// including the previous release used as the base ref — often carry a "v" prefix ("v10.0.0").
    /// When the base ref is "v"-prefixed and the version is not, the same prefix is applied so the
    /// compare view resolves (for example, ".../compare/v9.0.0...v10.0.0" rather than
    /// ".../compare/v9.0.0...10.0.0"). When no base ref is available the version is returned as-is,
    /// since there is no existing tag from which to infer the convention.
    /// </summary>
    /// <param name="version">The release version supplied on the command line.</param>
    /// <param name="baseRef">The resolved base ref (previous release tag), or null.</param>
    /// <returns>The version aligned to the base ref's tag prefix.</returns>
    internal static string AlignVersionWithBaseRefPrefix(string version, string? baseRef) =>
        string.IsNullOrEmpty(version)
        || string.IsNullOrEmpty(baseRef)
        || !HasVersionPrefix(baseRef)
        || HasVersionPrefix(version) ? version : string.Concat(baseRef.AsSpan(0, 1), version);

    /// <summary>Formats the release notes markdown from the provided inputs.</summary>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="fullChangelogUrl">The URL to the GitHub compare view.</param>
    /// <param name="allAuthors">All contributors since the base ref.</param>
    /// <param name="newAuthors">Contributors since the base ref who did not appear earlier.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <returns>Markdown-formatted release notes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string FormatReleaseNotes(
        string ownerLogin,
        string repoName,
        string fullChangelogUrl,
        IEnumerable<ContributorIdentity> allAuthors,
        IEnumerable<ContributorIdentity> newAuthors,
        Dictionary<string, List<GitHubCommit>> groupedCommits) =>
        FormatReleaseNotes(
            ownerLogin,
            repoName,
            fullChangelogUrl,
            allAuthors,
            newAuthors,
            groupedCommits,
            null);

    /// <summary>Formats the release notes markdown from the provided inputs.</summary>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="fullChangelogUrl">The URL to the GitHub compare view.</param>
    /// <param name="allAuthors">All contributors since the base ref.</param>
    /// <param name="newAuthors">Contributors since the base ref who did not appear earlier.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <param name="resolvedAuthorsByCommit">
    /// Pre-resolved canonical authors keyed by commit SHA. When a commit is absent (or this map
    /// is null), the authors are resolved locally without an API call.
    /// </param>
    /// <returns>Markdown-formatted release notes.</returns>
    internal static string FormatReleaseNotes(
        string ownerLogin,
        string repoName,
        string fullChangelogUrl,
        IEnumerable<ContributorIdentity> allAuthors,
        IEnumerable<ContributorIdentity> newAuthors,
        Dictionary<string, List<GitHubCommit>> groupedCommits,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        var sb = new StringBuilder()
            .AppendLine("## \U0001f5de\ufe0f What's Changed")
            .AppendLine();

        AppendChangedSections(sb, ownerLogin, repoName, groupedCommits, resolvedAuthorsByCommit);
        AppendFullChangelog(sb, fullChangelogUrl);
        AppendContributions(sb, allAuthors, newAuthors);

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Determines whether a tag or version begins with a "v"/"V" prefix immediately followed by a
    /// digit (for example, "v10.0.0"), distinguishing a version prefix from a branch or ref that
    /// merely happens to start with the letter "v".
    /// </summary>
    /// <param name="value">The tag or version to inspect.</param>
    /// <returns>True when the value carries a version prefix; otherwise, false.</returns>
    private static bool HasVersionPrefix(string value) =>
        value.Length >= 2 && value[0] is 'v' or 'V' && char.IsAsciiDigit(value[1]);

    /// <summary>Appends the grouped commit sections to the release notes.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA.</param>
    private static void AppendChangedSections(
        StringBuilder sb,
        string ownerLogin,
        string repoName,
        Dictionary<string, List<GitHubCommit>> groupedCommits,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        AppendKnownSections(sb, ownerLogin, repoName, groupedCommits, resolvedAuthorsByCommit);
        AppendOtherSection(sb, ownerLogin, repoName, groupedCommits, resolvedAuthorsByCommit);
        AppendCustomSections(sb, ownerLogin, repoName, groupedCommits, resolvedAuthorsByCommit);
    }

    /// <summary>Appends the full changelog URL to the release notes.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="fullChangelogUrl">The URL to the GitHub compare view.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFullChangelog(StringBuilder sb, string fullChangelogUrl) =>
        sb.Append("\U0001f517 **Full Changelog**: ")
            .AppendLine(fullChangelogUrl)
            .AppendLine();

    /// <summary>Appends contributor attribution to the release notes.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="allAuthors">All contributors since the base ref.</param>
    /// <param name="newAuthors">Contributors since the base ref who did not appear earlier.</param>
    private static void AppendContributions(
        StringBuilder sb,
        IEnumerable<ContributorIdentity> allAuthors,
        IEnumerable<ContributorIdentity> newAuthors)
    {
        var allAuthorsList = new List<ContributorIdentity>(allAuthors);
        var newAuthorsList = new List<ContributorIdentity>(newAuthors);

        var botContributors = new List<ContributorIdentity>();
        foreach (var author in allAuthorsList)
        {
            if (AuthorExtractor.IsBot(author.Value))
            {
                botContributors.Add(author);
            }
        }

        _ = sb.AppendLine("### \U0001f64c Contributions");

        var botSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bot in botContributors)
        {
            _ = botSet.Add(bot.Value);
        }

        var nonBotNewAuthors = FilterOut(newAuthorsList, botSet);
        if (nonBotNewAuthors.Count > 0)
        {
            _ = sb.Append("\U0001f331 New contributors since the last release: ");
            AppendMentions(sb, ", ", nonBotNewAuthors);
            _ = sb.AppendLine();
        }

        var nonBotContributors = FilterOut(allAuthorsList, botSet);
        if (nonBotContributors.Count > 0)
        {
            _ = sb.Append("\U0001f496 Thanks to all the contributors: ");
            AppendMentions(sb, ", ", nonBotContributors);
            _ = sb.AppendLine();
        }

        if (botContributors.Count == 0)
        {
            return;
        }

        _ = sb.AppendLine()
            .Append("\U0001f916 Automated services that contributed: ");
        AppendMentions(sb, ", ", botContributors);
        _ = sb.AppendLine();
    }

    /// <summary>Returns the authors from <paramref name="authors"/> that are not present in <paramref name="excluded"/>.</summary>
    /// <param name="authors">The candidate authors, already de-duplicated.</param>
    /// <param name="excluded">The set of authors to omit (case-insensitive).</param>
    /// <returns>The retained authors, in their original order.</returns>
    private static List<ContributorIdentity> FilterOut(
        List<ContributorIdentity> authors,
        HashSet<string> excluded)
    {
        var retained = new List<ContributorIdentity>();
        foreach (var author in authors)
        {
            if (!excluded.Contains(author.Value))
            {
                retained.Add(author);
            }
        }

        return retained;
    }

    /// <summary>Appends each author's attribution, separated by <paramref name="separator"/>.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="separator">The separator placed between attributions.</param>
    /// <param name="names">The author identifiers to attribute.</param>
    private static void AppendMentions(
        StringBuilder sb,
        string separator,
        IEnumerable<ContributorIdentity> names)
    {
        var first = true;
        foreach (var name in names)
        {
            if (!first)
            {
                _ = sb.Append(separator);
            }

            AuthorMention.Append(sb, name);
            first = false;
        }
    }

    /// <summary>Appends release note sections for known categories in their configured order.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA.</param>
    private static void AppendKnownSections(
        StringBuilder sb,
        string ownerLogin,
        string repoName,
        Dictionary<string, List<GitHubCommit>> groupedCommits,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        foreach (var (categoryName, _) in CommitCategorizer.CategoryMap.Groups)
        {
            AppendSectionWhenPresent(sb, ownerLogin, repoName, groupedCommits, categoryName, resolvedAuthorsByCommit);
        }
    }

    /// <summary>Appends the fallback "Other Changes" release note section when present.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendOtherSection(
        StringBuilder sb,
        string ownerLogin,
        string repoName,
        Dictionary<string, List<GitHubCommit>> groupedCommits,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit) =>
        AppendSectionWhenPresent(
            sb,
            ownerLogin,
            repoName,
            groupedCommits,
            CommitCategorizer.CategoryMap.OtherCategory.Category,
            resolvedAuthorsByCommit);

    /// <summary>Appends release note sections that are not part of the configured category map.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA.</param>
    private static void AppendCustomSections(
        StringBuilder sb,
        string ownerLogin,
        string repoName,
        Dictionary<string, List<GitHubCommit>> groupedCommits,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        foreach (var (category, commits) in groupedCommits)
        {
            if (!IsCustomCategory(category))
            {
                continue;
            }

            AppendSection(sb, category, commits, ownerLogin, repoName, resolvedAuthorsByCommit);
        }
    }

    /// <summary>Determines whether a category is outside the configured category map and fallback category.</summary>
    /// <param name="category">The category to inspect.</param>
    /// <returns>True when the category is custom; otherwise, false.</returns>
    private static bool IsCustomCategory(string category) =>
        !IsKnownCategory(category)
        && !string.Equals(
            category,
            CommitCategorizer.CategoryMap.OtherCategory.Category,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Determines whether a category is part of the configured category map.</summary>
    /// <param name="category">The category to inspect.</param>
    /// <returns>True when the category is configured; otherwise, false.</returns>
    private static bool IsKnownCategory(string category)
    {
        foreach (var entry in CommitCategorizer.CategoryMap.Groups)
        {
            if (string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Appends a release note section when it has commits.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="groupedCommits">Commits grouped by category.</param>
    /// <param name="category">The category to append.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA.</param>
    private static void AppendSectionWhenPresent(
        StringBuilder sb,
        string ownerLogin,
        string repoName,
        Dictionary<string, List<GitHubCommit>> groupedCommits,
        string category,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        if (!groupedCommits.TryGetValue(category, out var commits) || commits.Count == 0)
        {
            return;
        }

        AppendSection(sb, category, commits, ownerLogin, repoName, resolvedAuthorsByCommit);
    }

    /// <summary>Appends a release note section and trailing blank line.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="category">The category name for the section heading.</param>
    /// <param name="commits">The commits belonging to this category.</param>
    /// <param name="ownerLogin">Repository owner login for commit links.</param>
    /// <param name="repoName">Repository name for commit links.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA.</param>
    private static void AppendSection(
        StringBuilder sb,
        string category,
        IEnumerable<GitHubCommit> commits,
        string ownerLogin,
        string repoName,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        FormatSection(sb, category, commits, ownerLogin, repoName, resolvedAuthorsByCommit);
        _ = sb.AppendLine();
    }

    /// <summary>Appends a category section with its commits to the string builder.</summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="category">The category name for the section heading.</param>
    /// <param name="commits">The commits belonging to this category.</param>
    /// <param name="ownerLogin">The repository owner login for commit links.</param>
    /// <param name="repoName">The repository name for commit links.</param>
    /// <param name="resolvedAuthorsByCommit">Pre-resolved canonical authors keyed by commit SHA, or null.</param>
    private static void FormatSection(
        StringBuilder sb,
        string category,
        IEnumerable<GitHubCommit> commits,
        string ownerLogin,
        string repoName,
        IReadOnlyDictionary<string, IReadOnlyCollection<ContributorIdentity>>? resolvedAuthorsByCommit)
    {
        var emoji = CommitCategorizer.GetEmoji(category);
        _ = sb.Append("### ")
            .Append(emoji)
            .Append(' ')
            .AppendLine(category);

        foreach (var commit in commits)
        {
            var message = commit.Commit.Message ?? string.Empty;
            var firstLine = message.Split(["\r\n", "\n"], StringSplitOptions.None)[0];

            var sha = commit.Sha ?? "unknown";
            var authors = resolvedAuthorsByCommit is not null
                && commit.Sha is not null
                && resolvedAuthorsByCommit.TryGetValue(commit.Sha, out var resolved)
                ? resolved
                : AuthorExtractor.GetCommitAuthors(commit);

            _ = sb.Append(" * ")
                .Append(ownerLogin)
                .Append('/')
                .Append(repoName)
                .Append('@')
                .Append(sha)
                .Append(' ')
                .Append(firstLine)
                .Append(' ');
            AppendMentions(sb, " ", authors);
            _ = sb.AppendLine();
        }
    }

    /// <summary>
    /// Logs the start of release note generation.
    /// </summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repo">The repository name.</param>
    /// <param name="version">The target version.</param>
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Generating release notes for {Owner}/{Repo} version {Version}")]
    private partial void LogGenerating(string owner, string repo, string version);

    /// <summary>
    /// Logs the base and head refs being compared.
    /// </summary>
    /// <param name="baseRef">The base ref (tag or branch).</param>
    /// <param name="headRef">The head ref (branch).</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Comparing {BaseRef} -> {HeadRef}")]
    private partial void LogComparing(string baseRef, string headRef);

    /// <summary>
    /// Logs the number of commits found since the last release.
    /// </summary>
    /// <param name="count">The number of commits.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Found {Count} commits since last release")]
    private partial void LogCommitCount(int count);

    /// <summary>
    /// Logs the tag name of the latest release.
    /// </summary>
    /// <param name="tagName">The release tag name.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Latest release: {TagName}")]
    private partial void LogLatestRelease(string? tagName);

    /// <summary>
    /// Logs that no existing releases were found for the repository.
    /// </summary>
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "No existing releases found - using entire commit history")]
    private partial void LogNoExistingReleases();

    /// <summary>
    /// Logs that the maximum pagination limit was reached while fetching historical authors.
    /// </summary>
    /// <param name="maxPages">The maximum page limit that was reached.</param>
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reached max pagination limit ({MaxPages}) when fetching historical authors")]
    private partial void LogMaxPaginationReached(int maxPages);

    /// <summary>Resolves the base ref by using the provided value or falling back to the latest release tag.</summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repoName">The repository name.</param>
    /// <param name="baseRef">The explicit base ref, or null to auto-detect.</param>
    /// <param name="tagPrefix">The release stream prefix, or null for the repository default.</param>
    /// <param name="releaseTag">The new release tag to exclude from discovery.</param>
    /// <param name="cancellationToken">A token that cancels release discovery.</param>
    /// <returns>The resolved base ref, or null if no releases exist.</returns>
    private async Task<string?> ResolveBaseRefAsync(
        string owner,
        string repoName,
        string? baseRef,
        string? tagPrefix,
        string releaseTag,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(baseRef))
        {
            return baseRef;
        }

        if (!string.IsNullOrEmpty(tagPrefix))
        {
            return await ResolveStreamBaseRefAsync(owner, repoName, tagPrefix, releaseTag, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var latestRelease = await _retry.ExecuteAsync(
                static async (state, _) => await state.Api
                    .GetLatestReleaseAsync(state.Owner, state.RepoName)
                    .ConfigureAwait(false),
                (Api: _api, Owner: owner, RepoName: repoName),
                cancellationToken).ConfigureAwait(false);

            LogLatestRelease(latestRelease?.TagName);
            return latestRelease?.TagName;
        }
        catch (ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            LogNoExistingReleases();
            return null;
        }
    }

    /// <summary>Finds the most recently published stable release in the selected stream.</summary>
    /// <param name="owner">Repository owner.</param>
    /// <param name="repoName">Repository name.</param>
    /// <param name="tagPrefix">The exact, case-sensitive tag prefix.</param>
    /// <param name="releaseTag">The new release tag to exclude.</param>
    /// <param name="cancellationToken">A token that cancels release discovery.</param>
    /// <returns>The matching tag, or null for the stream's first release.</returns>
    private async Task<string?> ResolveStreamBaseRefAsync(
        string owner,
        string repoName,
        string tagPrefix,
        string releaseTag,
        CancellationToken cancellationToken)
    {
        var releases = PagedEnumerable.Create(
            1,
            (page, token) => _retry.ExecuteAsync(
                static async (state, requestToken) => await state.Api
                    .GetReleasesAsync(state.Owner, state.RepoName, CommitsPageSize, state.Page, requestToken)
                    .ConfigureAwait(false),
                (Api: _api, Owner: owner, RepoName: repoName, Page: page),
                token).AsTask(),
            static page => page,
            static (page, number) => page.Count < CommitsPageSize
                ? PageContinuation<int>.End
                : PageContinuation.To(number + 1));

        GitHubRelease? latest = null;
        DateTimeOffset latestPublication = default;
        await foreach (var release in releases.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (release is not { Draft: false, Prerelease: false, PublishedAt: { } publishedAt, TagName: not null }
                || !release.TagName.StartsWith(tagPrefix, StringComparison.Ordinal)
                || StringComparer.Ordinal.Equals(release.TagName, releaseTag)
                || (latest is not null && publishedAt <= latestPublication))
            {
                continue;
            }

            latest = release;
            latestPublication = publishedAt;
        }

        if (latest is null)
        {
            LogNoExistingReleases();
        }
        else
        {
            LogLatestRelease(latest.TagName);
        }

        return latest?.TagName;
    }

    /// <summary>Fetches commits between the base ref and head ref using the Compare or GetAll API.</summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repoName">The repository name.</param>
    /// <param name="baseRef">The base ref to compare from, or null to get all commits.</param>
    /// <param name="headRef">The head ref to compare to.</param>
    /// <returns>The collection of commits between the two refs.</returns>
    private async Task<IReadOnlyCollection<GitHubCommit>> GetCommitsAsync(
        string owner,
        string repoName,
        string? baseRef,
        string headRef)
    {
        if (string.IsNullOrEmpty(baseRef))
        {
            return await GetAllCommitsAsync(owner, repoName, headRef).ConfigureAwait(false);
        }

        var basehead = $"{baseRef}...{headRef}";
        var comparison = PagedEnumerable.Create(
            1,
            (page, cancellationToken) => _retry.ExecuteAsync(
                static async (state, token) => await state.Api
                    .CompareAsync(state.Owner, state.RepoName, state.BaseHead, CommitsPageSize, state.Page, token)
                    .ConfigureAwait(false),
                (Api: _api, Owner: owner, RepoName: repoName, BaseHead: basehead, Page: page),
                cancellationToken).AsTask(),
            static page => page.Commits,
            static (page, number) => page.Commits is { Count: > 0 } && number * CommitsPageSize < page.TotalCommits
                ? PageContinuation.To(number + 1)
                : PageContinuation<int>.End);

        return await CollectCommitsAsync(comparison.WithMaxPages(MaxPaginationPages)).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetches every commit reachable from a head ref by paginating the commits API. Used when no
    /// base ref exists (the repository has no releases yet) so the entire history forms the notes.
    /// </summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repoName">The repository name.</param>
    /// <param name="headRef">The head ref to list commits from.</param>
    /// <returns>All commits reachable from the head ref, up to the pagination cap.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Task<List<GitHubCommit>> GetAllCommitsAsync(string owner, string repoName, string headRef) =>
        CollectCommitsAsync(EnumerateCommits(owner, repoName, headRef));

    /// <summary>Drains a paged commit sequence into a list, logging when it was cut off by the page cap.</summary>
    /// <typeparam name="TPage">The page type the sequence fetches.</typeparam>
    /// <param name="commits">The paged commit sequence.</param>
    /// <returns>The commits in the order the API returned them.</returns>
    private async Task<List<GitHubCommit>> CollectCommitsAsync<TPage>(PagedEnumerable<TPage, GitHubCommit> commits)
    {
        var all = new List<GitHubCommit>();
        await foreach (var commit in commits.ConfigureAwait(false))
        {
            all.Add(commit);
        }

        LogIfPaginationCapReached(all.Count);
        return all;
    }

    /// <summary>
    /// Creates a lazy sequence of the commits reachable from a ref, one request per page, each wrapped in the shared
    /// retry pipeline so a transient failure retries that page rather than the whole walk.
    /// </summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repoName">The repository name.</param>
    /// <param name="sha">The ref SHA or name to list from, or null for the default branch.</param>
    /// <returns>A sequence that requests nothing until it is enumerated, capped at <see cref="MaxPaginationPages"/> pages.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private PagedEnumerable<IReadOnlyList<GitHubCommit>, GitHubCommit> EnumerateCommits(
        string owner,
        string repoName,
        string? sha) =>
        PagedEnumerable.Create(
            1,
            (page, cancellationToken) => _retry.ExecuteAsync(
                static async (state, token) => await state.Api
                    .GetCommitsAsync(state.Owner, state.RepoName, state.Sha, CommitsPageSize, state.Page, token)
                    .ConfigureAwait(false),
                (Api: _api, Owner: owner, RepoName: repoName, Sha: sha, Page: page),
                cancellationToken).AsTask(),
            static page => page,
            static (page, number) => page.Count < CommitsPageSize
                ? PageContinuation<int>.End
                : PageContinuation.To(number + 1))
        .WithMaxPages(MaxPaginationPages);

    /// <summary>Logs a warning when a commit walk returned as many commits as the page cap allows.</summary>
    /// <param name="commitCount">The number of commits the walk returned.</param>
    private void LogIfPaginationCapReached(int commitCount)
    {
        if (commitCount < MaxPaginationPages * CommitsPageSize)
        {
            return;
        }

        LogMaxPaginationReached(MaxPaginationPages);
    }

    /// <summary>Fetches all authors reachable from a given ref by paginating through the commit history.</summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repoName">The repository name.</param>
    /// <param name="refShaOrName">The ref SHA or name to start from, or null for the default branch.</param>
    /// <returns>A set of all normalized author identifiers found in the history.</returns>
    private async Task<HashSet<string>> GetAllAuthorsReachableFromRefAsync(
        string owner,
        string repoName,
        string? refShaOrName)
    {
        var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commitCount = 0;

        // Resolve cache-only: the (small) set of commits since the last release has already
        // been resolved with the search API, priming the email->login cache. Walking the full
        // history — potentially tens of thousands of commits — must not issue a search request
        // per historical contributor, or the strict search rate limit is quickly exhausted.
        await foreach (var commit in EnumerateCommits(owner, repoName, refShaOrName).ConfigureAwait(false))
        {
            commitCount++;
            var resolved = await _authorResolver
                .GetResolvedAuthorsAsync(commit, allowSearch: false)
                .ConfigureAwait(false);
            foreach (var author in resolved)
            {
                _ = authors.Add(author.Value);
            }
        }

        LogIfPaginationCapReached(commitCount);
        return authors;
    }
}
