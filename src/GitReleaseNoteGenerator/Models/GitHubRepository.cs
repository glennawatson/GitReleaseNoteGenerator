// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Models;

/// <summary>The subset of a GitHub repository payload used to resolve the default comparison head.</summary>
/// <param name="DefaultBranch">The repository's default branch name, or null.</param>
[System.Diagnostics.DebuggerDisplay("GitHubRepository: {ToString(),nq}")]
public sealed record GitHubRepository(string? DefaultBranch);
