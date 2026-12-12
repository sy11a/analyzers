using System.Text.Json;

namespace Sy11a.Gate.BuildLogger;

// Writes the record file atomically (plan 0001 M7, T71). Moved out of
// Sy11aBuildLogger for its class-coupling budget (#288); no state.
internal static class EvidenceRecordWriter
{
    internal static void WriteAtomic(BuildEvidence evidence, string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        string tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, evidence, BuildEvidence.SerializerOptions);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception)
        {
            try { File.Delete(tempPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            throw;
        }
    }
}
