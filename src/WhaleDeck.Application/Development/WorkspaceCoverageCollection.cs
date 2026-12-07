using System.Buffers.Binary;
using System.Security.Cryptography;

namespace WhaleDeck.Application.Development;

internal sealed record WorkspaceCoverageCollection(
    WorkspaceArtifactCollectionState TestState,
    ArraySegment<byte> Tests,
    WorkspaceArtifactCollectionState CoverageState,
    ArraySegment<byte>[] Coverage)
{
    private const int MaxCoverageFiles = 7;
    private static ReadOnlySpan<byte> Magic => "WDTEST\u0001"u8;

    public static WorkspaceCoverageCollection? Read(byte[] bytes, WorkspaceRunnerArtifact manifest)
    {
        if (bytes.Length != manifest.Size || bytes.Length > WorkspaceTestReports.MaxArtifactBytes ||
            !bytes.AsSpan().StartsWith(Magic) ||
            Convert.ToHexStringLower(SHA256.HashData(bytes)) != manifest.Sha256)
            return null;

        var offset = Magic.Length;
        if (!ReadState(bytes, ref offset, out var testState) || !ReadFrame(bytes, ref offset, out var tests) ||
            (testState == WorkspaceArtifactCollectionState.Present) != (tests.Count > 0) ||
            !ReadState(bytes, ref offset, out var coverageState) || offset >= bytes.Length)
            return null;

        var count = bytes[offset++];
        if (count > (manifest.Format == WorkspaceTestFormat.JUnit ? 1 : MaxCoverageFiles) ||
            (coverageState == WorkspaceArtifactCollectionState.Present) != (count > 0))
            return null;
        var coverage = new ArraySegment<byte>[count];
        for (var index = 0; index < count; index++)
        {
            if (!ReadFrame(bytes, ref offset, out coverage[index]) || coverage[index].Count == 0)
                return null;
        }
        return offset == bytes.Length ? new(testState, tests, coverageState, coverage) : null;
    }

    private static bool ReadState(byte[] bytes, ref int offset, out WorkspaceArtifactCollectionState state)
    {
        if (offset >= bytes.Length)
        {
            state = default;
            return false;
        }
        var code = bytes[offset++];
        // The codes belong to the host's framing, independent of the C# enum.
        state = code switch
        {
            0 => WorkspaceArtifactCollectionState.Present,
            1 => WorkspaceArtifactCollectionState.Missing,
            2 => WorkspaceArtifactCollectionState.Rejected,
            3 => WorkspaceArtifactCollectionState.TooLarge,
            _ => WorkspaceArtifactCollectionState.Unavailable
        };
        return code <= 4;
    }

    private static bool ReadFrame(byte[] bytes, ref int offset, out ArraySegment<byte> frame)
    {
        frame = default;
        if (bytes.Length - offset < sizeof(int)) return false;
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        offset += sizeof(int);
        if (length < 0 || length > bytes.Length - offset) return false;
        frame = new(bytes, offset, length);
        offset += length;
        return true;
    }
}
