// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

namespace BinaryPaper.Recovery;

/// <summary>
/// The validation stages of the recovery pipeline, in order. See SPEC.md section 11.
/// </summary>
/// <remarks>
/// The stage matters as much as the category. It is what tells a user whether their pages are
/// damaged, their password is wrong, or the backup was never valid — three very different next
/// actions. Reporting a failure at the wrong stage is a conformance defect even when the input is
/// correctly rejected.
/// </remarks>
public enum RecoveryStage
{
    Frame,
    Session,
    Profile,
    RecoveryDecode,
    Preamble,
    Authentication,
    Compression,
    Package,
    Output
}

/// <summary>
/// The stable failure categories. These identifiers are part of the recovery contract: conformance
/// vectors name them and scripts read them, so they are never renamed.
/// </summary>
public enum RecoveryErrorCategory
{
    FrameMalformed,
    FrameUnsupportedVersion,
    FrameUnsupportedAlgorithm,
    FrameInvalidField,
    FrameDigestMismatch,
    SessionIdentityConflict,
    SessionDuplicateConflict,
    SessionMultipleCapsules,
    ProfileOutOfRange,
    ResourcePolicyRefused,
    RecoveryInsufficientFrames,
    RecoveryIncomplete,
    PreambleMalformed,
    PreambleInvalidAlgorithm,
    PreambleInvalidParameter,
    PreambleBodyOutOfBounds,
    AuthFailed,
    AuthDigestMismatch,
    CompressionMalformed,
    PackageMalformed,
    PackageInvalidEntry,
    PackageManifestInvalid,
    OutputUnsafeDestination,
    IoFailed,

    // Appended rather than placed beside the other package categories so that the numeric value
    // of every earlier member is unchanged for callers that stored or compared it.

    /// <summary>
    /// The manifest has valid <c>BPMF</c> magic but a version above the highest this reader
    /// implements. The backup is newer than the reader, not damaged; it always carries
    /// <see cref="RecoveryException.RequiresNewerReader"/>.
    /// </summary>
    PackageUnsupportedManifestVersion
}

/// <summary>
/// A recovery failure: what went wrong, where, and in terms stable enough for a script to branch
/// on.
/// </summary>
public sealed class RecoveryException : Exception
{
    public RecoveryException(RecoveryErrorCategory category, RecoveryStage stage, string message)
        : this(category, stage, message, requiresNewerReader: false)
    {
    }

    public RecoveryException(RecoveryErrorCategory category, RecoveryStage stage, string message, bool requiresNewerReader)
        : base(message)
    {
        Category = category;
        Stage = stage;
        RequiresNewerReader = requiresNewerReader;
    }

    public RecoveryErrorCategory Category { get; }

    /// <summary>
    /// True when the input declares a version or an algorithm identifier newer than this reader
    /// implements: a frame wire version above 1.0, an unregistered <c>erasure_alg</c>, an
    /// unregistered preamble algorithm identifier, or a payload manifest version above the highest
    /// this reader implements (2).
    /// </summary>
    /// <remarks>
    /// <para>This is a qualifier, not a category: the stable category and exit code are
    /// unchanged. It lets an application tell a person "this backup needs a newer recovery tool"
    /// instead of implying their pages are damaged, which would send them looking for a problem
    /// that is not there. Known identifiers in an illegal combination, and versions older than
    /// the supported one, are plain malformation and leave this false.</para>
    /// </remarks>
    public bool RequiresNewerReader { get; }

    public RecoveryStage Stage { get; }

    /// <summary>The stable wire name, e.g. <c>frame.digest-mismatch</c>.</summary>
    public string CategoryName => RecoveryErrors.Name(Category);

    /// <summary>The stable stage name, e.g. <c>authentication</c>.</summary>
    public string StageName => RecoveryErrors.Name(Stage);
}

public static class RecoveryErrors
{
    public static string Name(RecoveryErrorCategory category) => category switch
    {
        RecoveryErrorCategory.FrameMalformed => "frame.malformed",
        RecoveryErrorCategory.FrameUnsupportedVersion => "frame.unsupported-version",
        RecoveryErrorCategory.FrameUnsupportedAlgorithm => "frame.unsupported-algorithm",
        RecoveryErrorCategory.FrameInvalidField => "frame.invalid-field",
        RecoveryErrorCategory.FrameDigestMismatch => "frame.digest-mismatch",
        RecoveryErrorCategory.SessionIdentityConflict => "session.identity-conflict",
        RecoveryErrorCategory.SessionDuplicateConflict => "session.duplicate-conflict",
        RecoveryErrorCategory.SessionMultipleCapsules => "session.multiple-capsules",
        RecoveryErrorCategory.ProfileOutOfRange => "profile.out-of-range",
        RecoveryErrorCategory.ResourcePolicyRefused => "resource.policy-refused",
        RecoveryErrorCategory.RecoveryInsufficientFrames => "recovery.insufficient-frames",
        RecoveryErrorCategory.RecoveryIncomplete => "recovery.incomplete",
        RecoveryErrorCategory.PreambleMalformed => "preamble.malformed",
        RecoveryErrorCategory.PreambleInvalidAlgorithm => "preamble.invalid-algorithm",
        RecoveryErrorCategory.PreambleInvalidParameter => "preamble.invalid-parameter",
        RecoveryErrorCategory.PreambleBodyOutOfBounds => "preamble.body-out-of-bounds",
        RecoveryErrorCategory.AuthFailed => "auth.failed",
        RecoveryErrorCategory.AuthDigestMismatch => "auth.digest-mismatch",
        RecoveryErrorCategory.CompressionMalformed => "compression.malformed",
        RecoveryErrorCategory.PackageMalformed => "package.malformed",
        RecoveryErrorCategory.PackageInvalidEntry => "package.invalid-entry",
        RecoveryErrorCategory.PackageManifestInvalid => "package.manifest-invalid",
        RecoveryErrorCategory.PackageUnsupportedManifestVersion => "package.unsupported-manifest-version",
        RecoveryErrorCategory.OutputUnsafeDestination => "output.unsafe-destination",
        RecoveryErrorCategory.IoFailed => "io.failed",
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    public static string Name(RecoveryStage stage) => stage switch
    {
        RecoveryStage.Frame => "frame",
        RecoveryStage.Session => "session",
        RecoveryStage.Profile => "profile",
        RecoveryStage.RecoveryDecode => "recovery",
        RecoveryStage.Preamble => "preamble",
        RecoveryStage.Authentication => "authentication",
        RecoveryStage.Compression => "compression",
        RecoveryStage.Package => "package",
        RecoveryStage.Output => "output",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    /// <summary>
    /// Maps a failure to its process exit code. The families are stable so scripts can branch on
    /// them; the human-readable message may improve freely.
    /// </summary>
    public static int ExitCode(RecoveryErrorCategory category) => category switch
    {
        RecoveryErrorCategory.FrameMalformed => 20,
        RecoveryErrorCategory.FrameUnsupportedVersion => 20,
        RecoveryErrorCategory.FrameUnsupportedAlgorithm => 20,
        RecoveryErrorCategory.FrameInvalidField => 20,
        RecoveryErrorCategory.FrameDigestMismatch => 20,
        RecoveryErrorCategory.PreambleMalformed => 20,
        RecoveryErrorCategory.PreambleInvalidAlgorithm => 20,
        RecoveryErrorCategory.PreambleInvalidParameter => 20,
        RecoveryErrorCategory.PreambleBodyOutOfBounds => 20,
        RecoveryErrorCategory.ProfileOutOfRange => 20,

        RecoveryErrorCategory.SessionIdentityConflict => 21,
        RecoveryErrorCategory.SessionDuplicateConflict => 21,
        RecoveryErrorCategory.SessionMultipleCapsules => 21,

        RecoveryErrorCategory.RecoveryInsufficientFrames => 22,
        RecoveryErrorCategory.RecoveryIncomplete => 22,

        RecoveryErrorCategory.ResourcePolicyRefused => 30,

        RecoveryErrorCategory.AuthFailed => 40,
        RecoveryErrorCategory.AuthDigestMismatch => 41,

        RecoveryErrorCategory.CompressionMalformed => 50,
        RecoveryErrorCategory.PackageMalformed => 50,
        RecoveryErrorCategory.PackageInvalidEntry => 50,
        RecoveryErrorCategory.PackageManifestInvalid => 50,

        // Shares the package family code with package.manifest-invalid until a public recovery
        // contract release assigns it its own. Scripts that branch on 50 keep working; the
        // category name and the update guidance tell the two apart.
        RecoveryErrorCategory.PackageUnsupportedManifestVersion => 50,

        RecoveryErrorCategory.OutputUnsafeDestination => 51,
        RecoveryErrorCategory.IoFailed => 60,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };
}

/// <summary>Stable process exit codes. See the CLI reference in the repository README.</summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int UsageError = 2;
    public const int NoFrames = 10;
    public const int InputDecodeError = 11;
}
