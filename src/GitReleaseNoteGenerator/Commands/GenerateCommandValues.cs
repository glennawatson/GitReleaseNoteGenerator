// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Commands;

/// <summary>Contains raw command values before validation and inferred value resolution.</summary>
/// <param name="Token">The GitHub token.</param>
/// <param name="Owner">The repository owner.</param>
/// <param name="Repo">The repository name.</param>
/// <param name="BaseRef">The base comparison ref.</param>
/// <param name="HeadRef">The head comparison ref.</param>
/// <param name="Version">The release version.</param>
/// <param name="OutputFile">The file to write release notes to.</param>
/// <param name="GitHubOutput">A value indicating whether to write to GitHub Actions output.</param>
/// <param name="OutputName">The GitHub Actions output name.</param>
/// <param name="TagPrefix">The release stream's tag prefix, or null for the repository default.</param>
/// <param name="ReleaseTag">The exact new release tag for changelog links, or null to infer it.</param>
internal sealed record GenerateCommandValues(
    string? Token,
    string? Owner,
    string? Repo,
    string? BaseRef,
    string? HeadRef,
    string? Version,
    FileInfo? OutputFile,
    bool GitHubOutput,
    string OutputName,
    string? TagPrefix = null,
    string? ReleaseTag = null);
