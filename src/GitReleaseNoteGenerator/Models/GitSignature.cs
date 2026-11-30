// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Models;

/// <summary>The git-level author or committer signature recorded in a commit's metadata.</summary>
/// <param name="Name">The display name from the git signature, or null.</param>
/// <param name="Email">The email address from the git signature, or null.</param>
[System.Diagnostics.DebuggerDisplay("GitSignature: {ToString(),nq}")]
public sealed record GitSignature(string? Name, string? Email);
