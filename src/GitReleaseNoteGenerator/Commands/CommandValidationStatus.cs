// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace GitReleaseNoteGenerator.Commands;

/// <summary>The outcome of validating the required command values.</summary>
internal enum CommandValidationStatus
{
    /// <summary>All required values are present.</summary>
    Valid = 0,

    /// <summary>The GitHub token is missing.</summary>
    TokenMissing = 1,

    /// <summary>The repository owner and/or name are missing.</summary>
    RepositoryMissing = 2,

    /// <summary>The release version is missing.</summary>
    VersionMissing = 3,
}
