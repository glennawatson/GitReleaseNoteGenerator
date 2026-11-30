// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Models;

/// <summary>
/// The git-level detail of a commit: its message and author/committer signatures. This is the
/// "commit" object nested inside a GitHub commit response.
/// </summary>
/// <param name="Message">The full commit message, or null.</param>
/// <param name="Author">The git author signature, or null.</param>
/// <param name="Committer">The git committer signature, or null.</param>
[System.Diagnostics.DebuggerDisplay("GitCommitDetail: {ToString(),nq}")]
public sealed record GitCommitDetail(string? Message, GitSignature? Author, GitSignature? Committer);
