// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Models;

/// <summary>The result of the GitHub "search users" API, carrying the matched accounts.</summary>
/// <param name="Items">The matched GitHub accounts, most relevant first, or null.</param>
[System.Diagnostics.DebuggerDisplay("GitHubUserSearchResult: {ToString(),nq}")]
public sealed record GitHubUserSearchResult(IReadOnlyList<GitHubUser>? Items);
