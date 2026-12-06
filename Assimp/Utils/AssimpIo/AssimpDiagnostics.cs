#nullable enable
namespace Lib.Utils.AssimpIo;

/// <summary> TEMPORARY diagnostics for the SDF volume export investigation.</summary>
public static class AssimpDiagnostics
{
    public static void Note(string message) => T3.Core.Logging.Log.Info($"[AssimpSdf] {message}");
}
