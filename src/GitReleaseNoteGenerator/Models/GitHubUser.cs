// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Models;

/// <summary>A GitHub account as attributed by the API to a commit author, committer, or search result.</summary>
/// <param name="Login">The GitHub login, or null when the API could not attribute an account.</param>
[System.Diagnostics.DebuggerDisplay("GitHubUser: {ToString(),nq}")]
public sealed record GitHubUser(string? Login);
