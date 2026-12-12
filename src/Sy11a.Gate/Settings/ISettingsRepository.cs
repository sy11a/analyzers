namespace Sy11a.Gate.Settings;

// The view of the repository the settings loader reads through. The loader
// never touches the disk: it asks the view for the settings file and for
// the paths the file names. A gate that has the git index hands the loader
// a view of the tracked files, so an untracked or ignored file of the
// working tree cannot change what the gate reads (case 0009 R-005).
public interface ISettingsRepository
{
    // The text of the settings file at the repository root, as the gate sees
    // it, or null when the repository has no such file. The view throws when
    // the file cannot be read or when the path of the file is not a file at
    // all; the loader turns such a failure into one error of the file.
    string? ReadSettingsFile();

    // True when the repository holds the path: a file, or a directory. The
    // path is relative to the repository root and its segments are separated
    // by '/'. The names are compared case-sensitively on every system, so
    // the same repository gives the same answer on Linux and on Windows: a
    // view over the git index holds only what the index tracks, and a
    // directory of the index holds tracked files.
    bool Exists(string repositoryPath);
}
