// windows/CollimationBuddy.Core/AtomicFile.cs
// Purpose:
//   Writes a file so a reader (or a crash) never sees half of it: the bytes go to a temporary file
//   in the same folder, which then replaces the target. Used by the key-value store and the history store.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>Atomic file writes (Swift's <c>Data.write(to:options: .atomic)</c>).</summary>
internal static class AtomicFile
{
    /// <summary>Extension of the temporary files; leftovers from a crash are harmless and end in this.</summary>
    internal const string TempExtension = ".tmp";

    /// <summary>Writes bytes to a path, replacing any existing file in one step.</summary>
    /// <param name="path">The target file. Its folder must exist.</param>
    /// <param name="bytes">The content; may be empty.</param>
    /// <exception cref="IOException">When the file cannot be written or replaced.</exception>
    /// <exception cref="UnauthorizedAccessException">When the folder or file is not writable.</exception>
    internal static void WriteAllBytes(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + TempExtension;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true); // before the move, or a power cut can leave the target empty
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
