using Orbit.P005.Recorder;

namespace Orbit.P005.Studio;

/// <summary>
/// Studio session store inheriting all composite (SpeakerId, UtteranceId) isolation,
/// staging, WAV verification, and atomic-promotion invariants from <see cref="RecordingSessionStore"/>.
/// </summary>
public sealed class SessionStore : RecordingSessionStore
{
    public SessionStore(
        string experimentDir,
        string outputRoot,
        string? speakerId = "owner",
        string? explicitCorpusPath = null,
        bool enforceOutsideWorkspace = true)
        : base(experimentDir, outputRoot, speakerId, explicitCorpusPath, enforceOutsideWorkspace)
    {
    }
}
